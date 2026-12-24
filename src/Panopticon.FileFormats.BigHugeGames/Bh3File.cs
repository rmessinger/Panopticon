using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Panopticon.FileFormats.BigHugeGames;

/// <summary>
/// One rigid skin weight binding: a bone node from the preorder walk of the
/// chunk 6 tree. Names are display labels only and can repeat; identity is
/// the preorder <see cref="Index"/>, never the name.
/// </summary>
public sealed class Bh3Bone
{
    private readonly List<int> _childIndices;

    internal Bh3Bone(
        int index,
        int parentIndex,
        string name,
        Quaternion localRotation,
        Vector3 localTranslation,
        float duplicateRotationX,
        int vertexStart,
        int vertexCount,
        List<int> childIndices)
    {
        Index = index;
        ParentIndex = parentIndex;
        Name = name;
        LocalRotation = localRotation;
        LocalTranslation = localTranslation;
        DuplicateRotationX = duplicateRotationX;
        VertexStart = vertexStart;
        VertexCount = vertexCount;
        _childIndices = childIndices;
    }

    /// <summary>Preorder position in the bone tree; the binding key.</summary>
    public int Index { get; }

    /// <summary>Preorder index of the parent bone, or -1 for the root bone.</summary>
    public int ParentIndex { get; }

    public string Name { get; }

    /// <summary>Rotation stored as x, y, z, w. Convention is unverified; exposed as stored.</summary>
    public Quaternion LocalRotation { get; }

    public Vector3 LocalTranslation { get; }

    /// <summary>Trailing f32 that repeats <see cref="Quaternion.X"/> in every measured file.</summary>
    public float DuplicateRotationX { get; }

    /// <summary>First vertex of this bone's rigid range.</summary>
    public int VertexStart { get; }

    /// <summary>Vertex count of this bone's rigid range; 0 for zero-vertex nodes.</summary>
    public int VertexCount { get; }

    public IReadOnlyList<int> ChildIndices => _childIndices;

    internal void AddChild(int index) => _childIndices.Add(index);
}

/// <summary>Geometry of the single mesh pair of a supported BH3 file.</summary>
public sealed class Bh3Mesh
{
    internal Bh3Mesh(
        Vector4[] positions,
        Vector3[] normals,
        Vector2[] textureCoordinates,
        ushort[] indices)
    {
        Positions = positions;
        Normals = normals;
        TextureCoordinates = textureCoordinates;
        Indices = indices;
    }

    /// <summary>Homogeneous vertices as stored; w is 1.0 in every accepted file.</summary>
    public ReadOnlyMemory<Vector4> Positions { get; }

    /// <summary>Per-vertex normals as stored: a tightly packed float3 array followed by a separate 4-byte-per-vertex pad block that the reader skips.</summary>
    public ReadOnlyMemory<Vector3> Normals { get; }

    /// <summary>Per-vertex texture coordinates as stored; V orientation is not applied.</summary>
    public ReadOnlyMemory<Vector2> TextureCoordinates { get; }

    public ReadOnlyMemory<ushort> Indices { get; }

    public int VertexCount => Positions.Length;

    public int IndexCount => Indices.Length;

    public int TriangleCount => Indices.Length / 3;
}

/// <summary>
/// Read access to a Rise of Nations BH3 static mesh: the Big Huge Games chunk
/// container with chunks 0 to 7, single mesh and bone pair. Positions are
/// bone-local as stored; the bind pose is the bone hierarchy itself. The file
/// must cover every byte, all required chunks must be present and bounded,
/// and vertex ranges must partition the vertices exactly.
/// </summary>
public sealed class Bh3File
{
    private const ushort ChunkRoot = 0;
    private const ushort ChunkMesh = 1;
    private const ushort ChunkPositions = 2;
    private const ushort ChunkNormals = 3;
    private const ushort ChunkTextureCoordinates = 4;
    private const ushort ChunkIndices = 5;
    private const ushort ChunkBoneNode = 6;
    private const ushort ChunkBoneData = 7;

    private Bh3File(
        string? filePath,
        BigHugeGamesChunk rootChunk,
        Bh3Mesh mesh,
        List<Bh3Bone> bones,
        List<BigHugeGamesDiagnostic> diagnostics)
    {
        FilePath = filePath;
        RootChunk = rootChunk;
        Mesh = mesh;
        _bones = bones;
        _diagnostics = diagnostics;
    }

    private readonly List<Bh3Bone> _bones;
    private readonly List<BigHugeGamesDiagnostic> _diagnostics;

    public string? FilePath { get; }

    /// <summary>Full chunk tree of the file, including skipped unknown chunks.</summary>
    public BigHugeGamesChunk RootChunk { get; }

    public Bh3Mesh Mesh { get; }

    /// <summary>Bones in preorder order; index 0 is the root bone.</summary>
    public IReadOnlyList<Bh3Bone> Bones => _bones;

    /// <summary>Bounded data skipped during the read, for example unknown chunk ids.</summary>
    public IReadOnlyList<BigHugeGamesDiagnostic> Diagnostics => _diagnostics;

    public static Bh3File Read(byte[] data, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        return Read(data.AsSpan(), filePath);
    }

    public static Bh3File Read(Stream stream, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var data = new byte[stream.Length - stream.Position];
        stream.ReadExactly(data);

        return Read(data.AsSpan(), filePath);
    }

    public static Bh3File Read(ReadOnlySpan<byte> data, string? filePath = null)
    {
        var diagnostics = new List<BigHugeGamesDiagnostic>();
        var root = BigHugeGamesChunk.ReadTree(data, ResolveBh3PayloadLength, filePath, diagnostics);

        if (root.Id != ChunkRoot)
        {
            throw root.Context(filePath).Malformed(
                "root_chunk_invalid",
                $"BH3 root chunk id is {root.Id}, expected {ChunkRoot}.");
        }

        var rootPairs = InterpretedChildren(root);
        for (int i = 0; i < rootPairs.Count; i++)
        {
            var expected = i % 2 == 0 ? ChunkMesh : ChunkBoneNode;
            if (rootPairs[i].Id != expected)
            {
                throw root.Context(filePath).Malformed(
                    "root_children_invalid",
                    $"Root child {i} has id {rootPairs[i].Id}, expected the mesh and bone pair order ({ChunkMesh}, {ChunkBoneNode}); declared ids are {DescribeIds(root.Children)}.");
            }
        }

        if (rootPairs.Count == 0 || (rootPairs.Count & 1) != 0)
        {
            throw root.Context(filePath).Malformed(
                "root_children_invalid",
                $"Root carries no complete mesh and bone pair; declared ids are {DescribeIds(root.Children)}.");
        }

        int pairs = rootPairs.Count / 2;

        if (pairs > 1)
        {
            throw root.Context(filePath).Unsupported(
                "multi_part_root",
                $"Root carries {pairs} mesh and bone pairs; a two-pair BH3 is not imported as a partial single-pair model.");
        }

        var meshChunk = rootPairs[0];
        var boneTreeChunk = rootPairs[1];
        var mesh = ReadMesh(meshChunk, data, filePath);
        var bones = ReadBoneTree(boneTreeChunk, data, filePath, mesh.VertexCount);

        return new Bh3File(filePath, root, mesh, bones, diagnostics);
    }

    /// <summary>Payload byte length before the first child, per chunk id; -1 skips unknown ids.</summary>
    private static int ResolveBh3PayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        switch (context.Id)
        {
            case ChunkRoot:
            case ChunkMesh:
            case ChunkBoneNode:
                return 0;
            case ChunkPositions:
                return CountedPayloadLength(payload, context, 16, "position");
            case ChunkNormals:
                return CountedPayloadLength(payload, context, 16, "normal");
            case ChunkTextureCoordinates:
                return CountedPayloadLength(payload, context, 8, "texture coordinate");
            case ChunkIndices:
                return CountedPayloadLength(payload, context, 2, "index");
            case ChunkBoneData:
                return BoneDataPayloadLength(payload, context);
            default:
                return -1;
        }
    }

    private static int CountedPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context, int stride, string arrayName)
    {
        if (payload.Length < 4)
        {
            throw context.Malformed(
                "count_truncated",
                $"{arrayName} chunk payload of {payload.Length} bytes is too small for the u32 count.");
        }

        ulong count = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        long needed = 4 + (long)count * stride;
        if (needed > payload.Length)
        {
            throw context.Malformed(
                "count_overruns_payload",
                $"{arrayName} count {count} needs {needed} bytes but the chunk payload is {payload.Length} bytes.");
        }

        return (int)needed;
    }

    private static int BoneDataPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        if (payload.Length < 12)
        {
            throw context.Malformed(
                "bone_name_invalid",
                $"Bone record payload of {payload.Length} bytes is too small for the vertex range and name length fields.");
        }

        int nameLength = BinaryPrimitives.ReadInt32LittleEndian(payload[8..]);
        if (nameLength < 1 || nameLength > payload.Length - 12)
        {
            throw context.Malformed(
                "bone_name_invalid",
                $"Bone name length {nameLength} does not fit the {payload.Length}-byte bone record payload.");
        }

        // 12 range and length bytes, name bytes including the NUL, then
        // quaternion (16), translation (12), repeated rotation x (4).
        return 12 + nameLength + 32;
    }

    private static Bh3Mesh ReadMesh(BigHugeGamesChunk meshChunk, ReadOnlySpan<byte> data, string? filePath)
    {
        var geometry = InterpretedChildren(meshChunk);
        if (geometry.Count != 4
            || geometry[0].Id != ChunkPositions
            || geometry[1].Id != ChunkNormals
            || geometry[2].Id != ChunkTextureCoordinates
            || geometry[3].Id != ChunkIndices)
        {
            throw meshChunk.Context(filePath).Malformed(
                "mesh_children_invalid",
                $"Mesh container children are {DescribeIds(meshChunk.Children)}; the Rise of Nations layout requires exactly position ({ChunkPositions}), normal ({ChunkNormals}), texture coordinate ({ChunkTextureCoordinates}), and index ({ChunkIndices}) chunks in order.");
        }

        var positionsChunk = geometry[0];
        var positionsPayload = Payload(data, positionsChunk);
        int vertexCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(positionsPayload));
        if (vertexCount == 0)
        {
            throw positionsChunk.Context(filePath).Malformed(
                "vertex_count_zero",
                "Position chunk declares 0 vertices; the rigid layout has no vertex-free meshes.");
        }

        var positions = new Vector4[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            var vertex = positionsPayload.Slice(4 + i * 16);
            float x = BinaryPrimitives.ReadSingleLittleEndian(vertex);
            float y = BinaryPrimitives.ReadSingleLittleEndian(vertex[4..]);
            float z = BinaryPrimitives.ReadSingleLittleEndian(vertex[8..]);
            float w = BinaryPrimitives.ReadSingleLittleEndian(vertex[12..]);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(w))
            {
                throw positionsChunk.Context(filePath).Malformed(
                    "non_finite_value",
                    $"Position {i} contains a non-finite component.");
            }

            if (w != 1f)
            {
                throw positionsChunk.Context(filePath).Malformed(
                    "position_w_not_one",
                    $"Position {i} has w {w}; the layout stores homogeneous vertices with w 1.0.");
            }

            positions[i] = new Vector4(x, y, z, w);
        }

        var normalsChunk = geometry[1];
        var normalsPayload = Payload(data, normalsChunk);
        int normalCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(normalsPayload));
        if (normalCount != vertexCount)
        {
            throw normalsChunk.Context(filePath).Malformed(
                "normal_count_mismatch",
                $"Normal count {normalCount} differs from the position count {vertexCount}; indices address both arrays with the same value.");
        }

        var normals = new Vector3[normalCount];
        for (int i = 0; i < normalCount; i++)
        {
            // Tightly packed float3 block; the separate 4*n pad block after
            // it carries no established meaning and is skipped without inspection.
            var normal = normalsPayload.Slice(4 + i * 12);
            float x = BinaryPrimitives.ReadSingleLittleEndian(normal);
            float y = BinaryPrimitives.ReadSingleLittleEndian(normal[4..]);
            float z = BinaryPrimitives.ReadSingleLittleEndian(normal[8..]);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                throw normalsChunk.Context(filePath).Malformed(
                    "non_finite_value",
                    $"Normal {i} contains a non-finite component.");
            }

            normals[i] = new Vector3(x, y, z);
        }

        var texCoordsChunk = geometry[2];
        var texCoordsPayload = Payload(data, texCoordsChunk);
        int texCoordCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(texCoordsPayload));
        if (texCoordCount != vertexCount)
        {
            throw texCoordsChunk.Context(filePath).Malformed(
                "uv_count_mismatch",
                $"Texture coordinate count {texCoordCount} differs from the position count {vertexCount}; indices address both arrays with the same value.");
        }

        var texCoords = new Vector2[texCoordCount];
        for (int i = 0; i < texCoordCount; i++)
        {
            var texCoord = texCoordsPayload.Slice(4 + i * 8);
            float u = BinaryPrimitives.ReadSingleLittleEndian(texCoord);
            float v = BinaryPrimitives.ReadSingleLittleEndian(texCoord[4..]);
            if (!float.IsFinite(u) || !float.IsFinite(v))
            {
                throw texCoordsChunk.Context(filePath).Malformed(
                    "non_finite_value",
                    $"Texture coordinate {i} contains a non-finite component.");
            }

            texCoords[i] = new Vector2(u, v);
        }

        var indicesChunk = geometry[3];
        var indicesPayload = Payload(data, indicesChunk);
        int indexCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(indicesPayload));
        if (indexCount == 0)
        {
            throw indicesChunk.Context(filePath).Malformed(
                "index_count_zero",
                "Index chunk declares 0 indices; the mesh has no triangles.");
        }

        if (indexCount % 3 != 0)
        {
            throw indicesChunk.Context(filePath).Malformed(
                "index_count_not_triangle_multiple",
                $"Index count {indexCount} is not a multiple of three; {indexCount % 3} trailing indices form no triangle.");
        }

        var indices = new ushort[indexCount];
        for (int i = 0; i < indexCount; i++)
        {
            ushort value = BinaryPrimitives.ReadUInt16LittleEndian(indicesPayload.Slice(4 + i * 2));
            if (value >= vertexCount)
            {
                throw indicesChunk.Context(filePath).Malformed(
                    "index_out_of_range",
                    $"Index {i} references vertex {value} outside the {vertexCount}-vertex mesh.");
            }

            indices[i] = value;
        }

        return new Bh3Mesh(positions, normals, texCoords, indices);
    }

    private static List<Bh3Bone> ReadBoneTree(BigHugeGamesChunk boneTreeChunk, ReadOnlySpan<byte> data, string? filePath, int vertexCount)
    {
        var bones = new List<Bh3Bone>();
        CollectBones(boneTreeChunk, data, filePath, bones, parentIndex: -1);

        for (int i = 0; i < bones.Count; i++)
        {
            int parent = bones[i].ParentIndex;
            if (parent >= 0)
            {
                bones[parent].AddChild(i);
            }
        }

        long sum = 0;
        var ranges = new (int Start, int Count, int Index)[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            long end = (long)bone.VertexStart + bone.VertexCount;
            if (bone.VertexStart < 0 || bone.VertexCount < 0 || end > vertexCount)
            {
                throw boneTreeChunk.Context(filePath).Malformed(
                    "bone_range_invalid",
                    $"Bone '{bone.Name}' (index {i}) declares vertex range [{bone.VertexStart}, {end}) outside the {vertexCount}-vertex mesh.");
            }

            ranges[i] = (bone.VertexStart, bone.VertexCount, i);
            sum += bone.VertexCount;
        }

        if (sum != vertexCount)
        {
            throw boneTreeChunk.Context(filePath).Malformed(
                "bone_coverage_incomplete",
                $"Bone vertex counts sum to {sum} but the mesh has {vertexCount} vertices.");
        }

        Array.Sort(ranges);
        long cursor = 0;
        foreach (var range in ranges)
        {
            if (range.Count == 0)
            {
                // Zero-vertex bones are hierarchy nodes; an empty range
                // claims no coverage wherever its start points.
                continue;
            }

            if (range.Start < cursor)
            {
                throw boneTreeChunk.Context(filePath).Malformed(
                    "bone_coverage_overlap",
                    $"Vertex range of bone index {range.Index} starts at {range.Start} inside the range ending at {cursor}.");
            }

            if (range.Start > cursor)
            {
                throw boneTreeChunk.Context(filePath).Malformed(
                    "bone_coverage_incomplete",
                    $"Vertices {cursor} to {range.Start} are covered by no bone range.");
            }

            cursor = range.Start + range.Count;
        }

        return bones;
    }

    private static void CollectBones(BigHugeGamesChunk node, ReadOnlySpan<byte> data, string? filePath, List<Bh3Bone> bones, int parentIndex)
    {
        var children = InterpretedChildren(node);
        if (children.Count == 0 || children[0].Id != ChunkBoneData)
        {
            throw node.Context(filePath).Malformed(
                "bone_node_invalid",
                $"Bone node children are {DescribeIds(node.Children)}; each bone node starts with a bone record child ({ChunkBoneData}).");
        }

        var boneDataChunk = children[0];
        var payload = Payload(data, boneDataChunk);
        int vertexStart = BinaryPrimitives.ReadInt32LittleEndian(payload);
        int vertexCount = BinaryPrimitives.ReadInt32LittleEndian(payload[4..]);
        int nameLength = BinaryPrimitives.ReadInt32LittleEndian(payload[8..]);
        if (payload[nameLength + 11] != 0)
        {
            throw boneDataChunk.Context(filePath).Malformed(
                "bone_name_invalid",
                $"Bone name of length {nameLength} is not NUL-terminated.");
        }

        string name = Encoding.ASCII.GetString(payload.Slice(12, nameLength - 1));
        int floats = 12 + nameLength;
        float qx = BinaryPrimitives.ReadSingleLittleEndian(payload[floats..]);
        float qy = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 4)..]);
        float qz = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 8)..]);
        float qw = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 12)..]);
        float tx = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 16)..]);
        float ty = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 20)..]);
        float tz = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 24)..]);
        float duplicateX = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 28)..]);
        if (!float.IsFinite(qx) || !float.IsFinite(qy) || !float.IsFinite(qz) || !float.IsFinite(qw)
            || !float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(tz) || !float.IsFinite(duplicateX))
        {
            throw boneDataChunk.Context(filePath).Malformed(
                "non_finite_value",
                $"Bone '{name}' carries a non-finite rotation or translation component.");
        }

        int index = bones.Count;
        bones.Add(new Bh3Bone(
            index,
            parentIndex,
            name,
            new Quaternion(qx, qy, qz, qw),
            new Vector3(tx, ty, tz),
            duplicateX,
            vertexStart,
            vertexCount,
            new List<int>()));

        for (int i = 1; i < children.Count; i++)
        {
            if (children[i].Id != ChunkBoneNode)
            {
                throw children[i].Context(filePath).Malformed(
                    "bone_node_invalid",
                    $"Bone node child {i} has id {children[i].Id}; only bone record ({ChunkBoneData}) first and child nodes ({ChunkBoneNode}) follow.");
            }

            CollectBones(children[i], data, filePath, bones, index);
        }
    }

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> data, BigHugeGamesChunk chunk)
        => data.Slice(chunk.Offset + BigHugeGamesChunk.HeaderSize, chunk.Size - BigHugeGamesChunk.HeaderSize);

    private static List<BigHugeGamesChunk> InterpretedChildren(BigHugeGamesChunk chunk)
        => chunk.Children.Where(child => !child.Skipped).ToList();

    private static string DescribeIds(IReadOnlyList<BigHugeGamesChunk> chunks)
        => string.Join(", ", chunks.Select(child => child.Skipped ? $"{child.Id} (skipped)" : child.Id.ToString()));
}
