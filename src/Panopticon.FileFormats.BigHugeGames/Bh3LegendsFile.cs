using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Panopticon.FileFormats.BigHugeGames;

/// <summary>
/// One bone node from the preorder walk of a Rise of Legends chunk 6 tree.
/// Names are display labels only and can repeat; identity is the preorder
/// <see cref="Index"/>, never the name. Vertex ranges cover skin entries,
/// the bone-local position array, not the render vertices the indices
/// address.
/// </summary>
public sealed class Bh3LegendsBone
{
    internal Bh3LegendsBone(
        int index,
        int parentIndex,
        string name,
        Quaternion localRotation,
        Vector3 localTranslation,
        float scale,
        uint flags,
        int vertexStart,
        int vertexCount)
    {
        Index = index;
        ParentIndex = parentIndex;
        Name = name;
        LocalRotation = localRotation;
        LocalTranslation = localTranslation;
        Scale = scale;
        Flags = flags;
        VertexStart = vertexStart;
        VertexCount = vertexCount;
    }

    /// <summary>Preorder position in the bone tree; the binding key.</summary>
    public int Index { get; }

    /// <summary>Preorder index of the parent bone, or -1 for the root bone.</summary>
    public int ParentIndex { get; }

    public string Name { get; }

    /// <summary>Rotation stored as x, y, z, w. Convention is unverified; exposed as stored.</summary>
    public Quaternion LocalRotation { get; }

    public Vector3 LocalTranslation { get; }

    /// <summary>Per-bone scale; 1.0 across the measured corpus.</summary>
    public float Scale { get; }

    /// <summary>Raw record flags; bit 0x200 marks an 8-byte record extension.</summary>
    public uint Flags { get; }

    /// <summary>First skin entry of this bone's range.</summary>
    public int VertexStart { get; }

    /// <summary>Skin entry count of this bone's range; 0 for zero-entry nodes.</summary>
    public int VertexCount { get; }
}

/// <summary>
/// Geometry of the single mesh pair of a supported Rise of Legends BH3 file.
/// The position and normal arrays carry one entry per skin entry; indices
/// address the render vertex array the texture coordinates carry.
/// </summary>
public sealed class Bh3LegendsMesh
{
    internal Bh3LegendsMesh(
        Vector3[] positions,
        Vector3[] normals,
        Vector2[] textureCoordinates,
        ushort[] indices,
        uint[] skinVertexReferences,
        float[] skinWeights,
        bool isWeighted)
    {
        Positions = positions;
        Normals = normals;
        TextureCoordinates = textureCoordinates;
        Indices = indices;
        SkinVertexReferences = skinVertexReferences;
        SkinWeights = skinWeights;
        IsWeighted = isWeighted;
    }

    /// <summary>Skin entry positions, bone local, as stored.</summary>
    public ReadOnlyMemory<Vector3> Positions { get; }

    /// <summary>Per-skin-entry normals as stored; stored lengths are not always unit.</summary>
    public ReadOnlyMemory<Vector3> Normals { get; }

    /// <summary>Per-render-vertex texture coordinates as stored; V orientation is not applied.</summary>
    public ReadOnlyMemory<Vector2> TextureCoordinates { get; }

    /// <summary>Triangle indices over render vertices, not skin entries.</summary>
    public ReadOnlyMemory<ushort> Indices { get; }

    /// <summary>Render vertex each skin entry binds to; identity when unskinned.</summary>
    public ReadOnlyMemory<uint> SkinVertexReferences { get; }

    /// <summary>Blend weight of each skin entry; 1.0 per entry when unskinned.</summary>
    public ReadOnlyMemory<float> SkinWeights { get; }

    /// <summary>True when chunks 51 and 50 carry real references and weights.</summary>
    public bool IsWeighted { get; }

    /// <summary>Skin entry count: the length of the position array.</summary>
    public int SkinEntryCount => Positions.Length;

    /// <summary>Render vertex count: the length of the texture coordinate array.</summary>
    public int RenderVertexCount => TextureCoordinates.Length;

    public int TriangleCount => Indices.Length / 3;
}

/// <summary>
/// Read access to a Rise of Legends BH3 static mesh: the Big Huge Games chunk
/// container with the header container (1000), one mesh and bone tree pair
/// (1, 6), and optional bounds trailers (13 over leaves 14 to 18). Positions
/// are skin entries in bone-local space; the bind pose is the bone hierarchy.
/// The file must cover every byte, required chunks must be present and
/// bounded, and bone ranges must partition the skin entries exactly.
/// </summary>
public sealed class Bh3LegendsFile
{
    private const ushort ChunkRoot = 0;
    private const ushort ChunkMesh = 1;
    private const ushort ChunkPositions = 2;
    private const ushort ChunkNormals = 3;
    private const ushort ChunkTextureCoordinates = 4;
    private const ushort ChunkIndices = 5;
    private const ushort ChunkBoneNode = 6;
    private const ushort ChunkBoneRecord = 7;
    private const ushort ChunkTangents = 8;
    private const ushort ChunkSkinWeights = 50;
    private const ushort ChunkSkinReferences = 51;
    private const ushort ChunkBounds = 13;
    private const ushort ChunkBoundsSubtreeFirst = 14;
    private const ushort ChunkBoundsSubtreeLast = 18;
    private const ushort ChunkBoneRecordWithBlock = 111;
    private const ushort ChunkContainer = 1000;
    private const ushort ChunkExporterVersion = 1001;
    private const ushort ChunkExportString = 1002;

    private const uint BoneFlagExtendedTail = 0x200;

    // Range and name-length fields, then quaternion, translation, scale, flags.
    private const int BoneRecordPrefix = 12;
    private const int BoneRecordFixedTail = 36;

    private const float WeightBoundEpsilon = 1e-4f;
    private const float WeightSumEpsilon = 1e-3f;

    private Bh3LegendsFile(
        string? filePath,
        Bh3LegendsMesh mesh,
        List<Bh3LegendsBone> bones,
        List<BigHugeGamesDiagnostic> diagnostics,
        uint exporterVersion)
    {
        FilePath = filePath;
        Mesh = mesh;
        _bones = bones;
        _diagnostics = diagnostics;
        ExporterVersion = exporterVersion;
    }

    private readonly List<Bh3LegendsBone> _bones;
    private readonly List<BigHugeGamesDiagnostic> _diagnostics;

    public string? FilePath { get; }

    public Bh3LegendsMesh Mesh { get; }

    /// <summary>Bones in preorder order; index 0 is the root bone.</summary>
    public IReadOnlyList<Bh3LegendsBone> Bones => _bones;

    /// <summary>Bounded data skipped during the read, for example unknown chunk ids.</summary>
    public IReadOnlyList<BigHugeGamesDiagnostic> Diagnostics => _diagnostics;

    /// <summary>Exporter version from chunk 1001, or 0 when chunk 1000 is absent.</summary>
    public uint ExporterVersion { get; }

    public static Bh3LegendsFile Read(byte[] data, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        return Read(data.AsSpan(), filePath);
    }

    private static Bh3LegendsFile Read(ReadOnlySpan<byte> data, string? filePath)
    {
        var diagnostics = new List<BigHugeGamesDiagnostic>();
        var root = BigHugeGamesChunk.ReadTree(data, ResolvePayloadLength, filePath, diagnostics);

        if (root.Id != ChunkRoot)
        {
            throw root.Context(filePath).Malformed(
                "root_chunk_invalid",
                $"BH3 root chunk id is {root.Id}, expected {ChunkRoot}.");
        }

        var children = InterpretedChildren(root);
        int pairStart = 0;
        uint exporterVersion = 0;
        if (children.Count > 0 && children[0].Id == ChunkContainer)
        {
            exporterVersion = ReadExporterVersion(children[0], data);
            pairStart = 1;
        }

        int pairs = 0;
        int cursor = pairStart;
        while (cursor < children.Count)
        {
            if (children[cursor].Id != ChunkMesh)
            {
                break;
            }

            if (cursor + 1 >= children.Count || children[cursor + 1].Id != ChunkBoneNode)
            {
                throw root.Context(filePath).Malformed(
                    "root_children_invalid",
                    $"Root carries a mesh chunk without a following bone tree; declared ids are {DescribeIds(root.Children)}.");
            }

            pairs++;
            cursor += 2;
        }

        if (pairs == 0)
        {
            throw root.Context(filePath).Malformed(
                "root_children_invalid",
                $"Root carries no complete mesh and bone tree pair; declared ids are {DescribeIds(root.Children)}.");
        }

        if (pairs > 1)
        {
            throw root.Context(filePath).Unsupported(
                "multi_part_root",
                $"Root carries {pairs} mesh and bone tree pairs; a multi-pair BH3 is not imported as a partial single-pair model.");
        }

        var meshChunk = children[pairStart];
        var boneTreeChunk = children[pairStart + 1];
        var mesh = ReadMesh(meshChunk, data, filePath);
        var bones = ReadBoneTree(boneTreeChunk, data, filePath, mesh.SkinEntryCount);

        return new Bh3LegendsFile(filePath, mesh, bones, diagnostics, exporterVersion);
    }

    /// <summary>Payload byte length before the first child, per chunk id; -1 skips unknown ids.</summary>
    private static int ResolvePayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        switch (context.Id)
        {
            case ChunkRoot:
            case ChunkMesh:
            case ChunkBoneNode:
            case ChunkContainer:
                return 0;
            case ChunkPositions:
                return CountedPayloadLength(payload, context, 12, "position");
            case ChunkNormals:
                return CountedPayloadLength(payload, context, 12, "normal");
            case ChunkTangents:
                return CountedPayloadLength(payload, context, 12, "tangent");
            case ChunkTextureCoordinates:
                return CountedPayloadLength(payload, context, 8, "texture coordinate");
            case ChunkIndices:
                return CountedPayloadLength(payload, context, 2, "index");
            case ChunkSkinReferences:
                return CountedPayloadLength(payload, context, 4, "skin reference");
            case ChunkSkinWeights:
                return CountedPayloadLength(payload, context, 4, "skin weight");
            case ChunkBoneRecord:
                return BoneRecordPayloadLength(payload, context, withBlock: false);
            case ChunkBoneRecordWithBlock:
                return BoneRecordPayloadLength(payload, context, withBlock: true);
            case ChunkExporterVersion:
            case ChunkExportString:
                // Known header leaves: consume whatever bounded payload they carry.
                return payload.Length;
            default:
                if (context.Id >= ChunkBounds && context.Id <= ChunkBoundsSubtreeLast)
                {
                    // The bounds subtree mixes containers (13 and 14 holding
                    // children) with leaves (17 carrying records). A body that
                    // parses exactly as a child-header chain is a container
                    // extent; anything else is one bounded leaf payload, so
                    // the whole subtree stays known, bounded, and silent.
                    return IsChildHeaderChain(payload) ? 0 : payload.Length;
                }

                return -1;
        }
    }

    /// <summary>
    /// True when the body parses exactly as a sequence of child headers
    /// (u32 size of at least the 8-byte header each) covering it end to end,
    /// the container signature of the bounds subtree chunks.
    /// </summary>
    private static bool IsChildHeaderChain(ReadOnlySpan<byte> body)
    {
        var position = 0;
        while (position < body.Length)
        {
            if (position + BigHugeGamesChunk.HeaderSize > body.Length)
            {
                return false;
            }

            uint size = BinaryPrimitives.ReadUInt32LittleEndian(body[position..]);
            if (size < BigHugeGamesChunk.HeaderSize || position + size > body.Length)
            {
                return false;
            }

            position += (int)size;
        }

        return true;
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

    private static int BoneRecordPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context, bool withBlock)
    {
        int fixedLength = BoneRecordPrefix + BoneRecordFixedTail + (withBlock ? 4 : 0);
        if (payload.Length < fixedLength)
        {
            throw context.Malformed(
                "bone_record_invalid",
                $"Bone record payload of {payload.Length} bytes is too small for the fixed fields.");
        }

        int nameLength = BinaryPrimitives.ReadInt32LittleEndian(payload[8..]);
        if (nameLength < 1 || nameLength > payload.Length - fixedLength)
        {
            throw context.Malformed(
                "bone_name_invalid",
                $"Bone name length {nameLength} does not fit the {payload.Length}-byte bone record payload.");
        }

        int length = BoneRecordPrefix + nameLength + BoneRecordFixedTail;
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(payload[(length - 4)..]);
        if (withBlock)
        {
            uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(payload[length..]);
            if (blockSize > (uint)(payload.Length - length - 4))
            {
                throw context.Malformed(
                    "bone_block_invalid",
                    $"Bone block size {blockSize} does not fit the {payload.Length}-byte bone record payload.");
            }

            length += 4 + (int)blockSize;
        }

        if ((flags & BoneFlagExtendedTail) != 0)
        {
            if (payload.Length < length + 8)
            {
                throw context.Malformed(
                    "bone_record_invalid",
                    $"Bone record declares the 8-byte 0x200 extension but only {payload.Length - length} bytes remain.");
            }

            length += 8;
        }

        return length;
    }

    private static uint ReadExporterVersion(BigHugeGamesChunk container, ReadOnlySpan<byte> data)
    {
        var versionChunk = InterpretedChildren(container).FirstOrDefault(child => child.Id == ChunkExporterVersion);
        if (versionChunk is null)
        {
            return 0;
        }

        var payload = Payload(data, versionChunk);
        return payload.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(payload) : 0u;
    }

    private static Bh3LegendsMesh ReadMesh(BigHugeGamesChunk meshChunk, ReadOnlySpan<byte> data, string? filePath)
    {
        var parts = new Dictionary<ushort, BigHugeGamesChunk>();
        foreach (var child in InterpretedChildren(meshChunk))
        {
            if (!IsMeshPartId(child.Id) || parts.ContainsKey(child.Id))
            {
                throw child.Context(filePath).Malformed(
                    "mesh_children_invalid",
                    $"Mesh container child id {child.Id} is not a single Rise of Legends mesh part; declared ids are {DescribeIds(meshChunk.Children)}.");
            }

            parts[child.Id] = child;
        }

        foreach (var required in new[] { ChunkPositions, ChunkNormals, ChunkTextureCoordinates, ChunkIndices })
        {
            if (!parts.ContainsKey(required))
            {
                throw meshChunk.Context(filePath).Malformed(
                    "mesh_children_invalid",
                    $"Mesh container is missing required chunk {required}; declared ids are {DescribeIds(meshChunk.Children)}.");
            }
        }

        var positionsChunk = parts[ChunkPositions];
        var positionsPayload = Payload(data, positionsChunk);
        int skinEntryCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(positionsPayload));
        var positions = new Vector3[skinEntryCount];
        for (int i = 0; i < skinEntryCount; i++)
        {
            var vertex = positionsPayload.Slice(4 + i * 12);
            float x = BinaryPrimitives.ReadSingleLittleEndian(vertex);
            float y = BinaryPrimitives.ReadSingleLittleEndian(vertex[4..]);
            float z = BinaryPrimitives.ReadSingleLittleEndian(vertex[8..]);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                throw positionsChunk.Context(filePath).Malformed(
                    "non_finite_value",
                    $"Position {i} contains a non-finite component.");
            }

            positions[i] = new Vector3(x, y, z);
        }

        var normalsChunk = parts[ChunkNormals];
        var normalsPayload = Payload(data, normalsChunk);
        int normalCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(normalsPayload));
        if (normalCount != skinEntryCount)
        {
            throw normalsChunk.Context(filePath).Malformed(
                "normal_count_mismatch",
                $"Normal count {normalCount} differs from the skin entry count {skinEntryCount}.");
        }

        var normals = new Vector3[normalCount];
        for (int i = 0; i < normalCount; i++)
        {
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

        if (parts.TryGetValue(ChunkTangents, out var tangentsChunk))
        {
            var tangentsPayload = Payload(data, tangentsChunk);
            int tangentCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(tangentsPayload));
            if (tangentCount != skinEntryCount)
            {
                throw tangentsChunk.Context(filePath).Malformed(
                    "tangent_count_mismatch",
                    $"Tangent count {tangentCount} differs from the skin entry count {skinEntryCount}.");
            }
        }

        var texCoordsChunk = parts[ChunkTextureCoordinates];
        var texCoordsPayload = Payload(data, texCoordsChunk);
        int renderVertexCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(texCoordsPayload));
        if (renderVertexCount > skinEntryCount)
        {
            throw texCoordsChunk.Context(filePath).Malformed(
                "skin_count_mismatch",
                $"Skin entry count {skinEntryCount} is below the {renderVertexCount} render vertices the indices address.");
        }

        var texCoords = new Vector2[renderVertexCount];
        for (int i = 0; i < renderVertexCount; i++)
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

        var indicesChunk = parts[ChunkIndices];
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
            if (value >= renderVertexCount)
            {
                throw indicesChunk.Context(filePath).Malformed(
                    "index_out_of_range",
                    $"Index {i} references render vertex {value} outside the {renderVertexCount} render vertices.");
            }

            indices[i] = value;
        }

        bool hasReferences = parts.TryGetValue(ChunkSkinReferences, out var referencesChunk);
        bool hasWeights = parts.TryGetValue(ChunkSkinWeights, out var weightsChunk);
        var references = new uint[skinEntryCount];
        var weights = new float[skinEntryCount];

        if (hasReferences && hasWeights)
        {
            ParseSkin(
                data,
                filePath,
                meshChunk,
                referencesChunk!,
                weightsChunk!,
                skinEntryCount,
                renderVertexCount,
                references,
                weights);
        }
        else if (hasReferences || hasWeights)
        {
            var orphan = hasReferences ? referencesChunk : weightsChunk;
            throw orphan!.Context(filePath).Malformed(
                "skin_chunks_unpaired",
                $"Skin chunks appear together or not at all; only the {(hasReferences ? "reference" : "weight")} chunk ({orphan.Id}) is present, declared mesh ids are {DescribeIds(meshChunk.Children)}.");
        }
        else
        {
            if (skinEntryCount != renderVertexCount)
            {
                throw meshChunk.Context(filePath).Malformed(
                    "skin_count_mismatch",
                    $"Unskinned mesh has {skinEntryCount} skin entries but {renderVertexCount} render vertices; without skin chunks the counts must match.");
            }

            for (int i = 0; i < skinEntryCount; i++)
            {
                references[i] = (uint)i;
                weights[i] = 1f;
            }
        }

        return new Bh3LegendsMesh(positions, normals, texCoords, indices, references, weights, hasReferences && hasWeights);
    }

    private static void ParseSkin(
        ReadOnlySpan<byte> data,
        string? filePath,
        BigHugeGamesChunk meshChunk,
        BigHugeGamesChunk referencesChunk,
        BigHugeGamesChunk weightsChunk,
        int skinEntryCount,
        int renderVertexCount,
        uint[] references,
        float[] weights)
    {
        var referencesPayload = Payload(data, referencesChunk);
        int referenceCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(referencesPayload));
        if (referenceCount != skinEntryCount)
        {
            throw referencesChunk.Context(filePath).Malformed(
                "skin_reference_count_mismatch",
                $"Skin reference count {referenceCount} differs from the skin entry count {skinEntryCount}.");
        }

        var referenced = new bool[renderVertexCount];
        for (int i = 0; i < skinEntryCount; i++)
        {
            uint reference = BinaryPrimitives.ReadUInt32LittleEndian(referencesPayload.Slice(4 + i * 4));
            if (reference >= (uint)renderVertexCount)
            {
                throw referencesChunk.Context(filePath).Malformed(
                    "skin_reference_out_of_range",
                    $"Skin entry {i} references render vertex {reference} outside the {renderVertexCount} render vertices.");
            }

            references[i] = reference;
            referenced[reference] = true;
        }

        var weightsPayload = Payload(data, weightsChunk);
        int weightCount = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(weightsPayload));
        if (weightCount != skinEntryCount)
        {
            throw weightsChunk.Context(filePath).Malformed(
                "skin_weight_count_mismatch",
                $"Skin weight count {weightCount} differs from the skin entry count {skinEntryCount}.");
        }

        for (int i = 0; i < skinEntryCount; i++)
        {
            float weight = BinaryPrimitives.ReadSingleLittleEndian(weightsPayload.Slice(4 + i * 4));
            if (!float.IsFinite(weight))
            {
                throw weightsChunk.Context(filePath).Malformed(
                    "non_finite_value",
                    $"Skin weight {i} is not finite.");
            }

            if (weight < 0f || weight > 1f + WeightBoundEpsilon)
            {
                throw weightsChunk.Context(filePath).Malformed(
                    "skin_weight_out_of_range",
                    $"Skin weight {i} is {weight}; weights lie in [0, 1].");
            }

            weights[i] = weight;
        }

        for (int i = 0; i < renderVertexCount; i++)
        {
            if (!referenced[i])
            {
                throw meshChunk.Context(filePath).Malformed(
                    "skin_vertex_unreferenced",
                    $"Render vertex {i} is referenced by no skin entry.");
            }
        }

        var sums = new float[renderVertexCount];
        for (int i = 0; i < skinEntryCount; i++)
        {
            sums[references[i]] += weights[i];
        }

        for (int i = 0; i < renderVertexCount; i++)
        {
            if (MathF.Abs(sums[i] - 1f) > WeightSumEpsilon)
            {
                throw meshChunk.Context(filePath).Malformed(
                    "skin_weight_sum_invalid",
                    $"Render vertex {i} weights sum to {sums[i]}.");
            }
        }
    }

    private static List<Bh3LegendsBone> ReadBoneTree(BigHugeGamesChunk boneTreeChunk, ReadOnlySpan<byte> data, string? filePath, int skinEntryCount)
    {
        var bones = new List<Bh3LegendsBone>();
        CollectBones(boneTreeChunk, data, filePath, bones, parentIndex: -1);

        long sum = 0;
        var ranges = new (int Start, int Count, int Index)[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            long end = (long)bone.VertexStart + bone.VertexCount;
            if (bone.VertexStart < 0 || bone.VertexCount < 0 || end > skinEntryCount)
            {
                throw boneTreeChunk.Context(filePath).Malformed(
                    "bone_range_invalid",
                    $"Bone '{bone.Name}' (index {i}) declares skin entry range [{bone.VertexStart}, {end}) outside the {skinEntryCount} skin entries.");
            }

            ranges[i] = (bone.VertexStart, bone.VertexCount, i);
            sum += bone.VertexCount;
        }

        if (sum != skinEntryCount)
        {
            throw boneTreeChunk.Context(filePath).Malformed(
                "bone_coverage_incomplete",
                $"Bone skin entry counts sum to {sum} but the mesh has {skinEntryCount} skin entries.");
        }

        Array.Sort(ranges);
        long cursor = 0;
        foreach (var range in ranges)
        {
            if (range.Count == 0)
            {
                // Zero-entry bones are hierarchy nodes; an empty range
                // claims no coverage wherever its start points.
                continue;
            }

            if (range.Start < cursor)
            {
                throw boneTreeChunk.Context(filePath).Malformed(
                    "bone_coverage_overlap",
                    $"Skin entry range of bone index {range.Index} starts at {range.Start} inside the range ending at {cursor}.");
            }

            if (range.Start > cursor)
            {
                throw boneTreeChunk.Context(filePath).Malformed(
                    "bone_coverage_incomplete",
                    $"Skin entries {cursor} to {range.Start} are covered by no bone range.");
            }

            cursor = range.Start + range.Count;
        }

        return bones;
    }

    private static void CollectBones(BigHugeGamesChunk node, ReadOnlySpan<byte> data, string? filePath, List<Bh3LegendsBone> bones, int parentIndex)
    {
        var children = InterpretedChildren(node);
        if (children.Count == 0 || (children[0].Id != ChunkBoneRecord && children[0].Id != ChunkBoneRecordWithBlock))
        {
            throw node.Context(filePath).Malformed(
                "bone_node_invalid",
                $"Bone node children are {DescribeIds(node.Children)}; each bone node starts with a bone record child ({ChunkBoneRecord} or {ChunkBoneRecordWithBlock}).");
        }

        var recordChunk = children[0];
        var payload = Payload(data, recordChunk);
        int vertexStart = BinaryPrimitives.ReadInt32LittleEndian(payload);
        int vertexCount = BinaryPrimitives.ReadInt32LittleEndian(payload[4..]);
        int nameLength = BinaryPrimitives.ReadInt32LittleEndian(payload[8..]);

        // The name field is an exact byte count that carries a trailing NUL
        // in most files and none in others (BIP01 skeletons), so the count is
        // decoded as stored and a trailing NUL is stripped for display.
        string name = Encoding.ASCII.GetString(payload.Slice(12, nameLength)).TrimEnd('\0');
        int floats = 12 + nameLength;
        float qx = BinaryPrimitives.ReadSingleLittleEndian(payload[floats..]);
        float qy = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 4)..]);
        float qz = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 8)..]);
        float qw = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 12)..]);
        float tx = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 16)..]);
        float ty = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 20)..]);
        float tz = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 24)..]);
        float scale = BinaryPrimitives.ReadSingleLittleEndian(payload[(floats + 28)..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(payload[(floats + 32)..]);
        if (!float.IsFinite(qx) || !float.IsFinite(qy) || !float.IsFinite(qz) || !float.IsFinite(qw)
            || !float.IsFinite(tx) || !float.IsFinite(ty) || !float.IsFinite(tz) || !float.IsFinite(scale))
        {
            throw recordChunk.Context(filePath).Malformed(
                "non_finite_value",
                $"Bone '{name}' carries a non-finite rotation, translation, or scale component.");
        }

        if (scale <= 0f)
        {
            throw recordChunk.Context(filePath).Malformed(
                "scale_non_positive",
                $"Bone '{name}' carries scale {scale}; bone scales are positive.");
        }

        int index = bones.Count;
        bones.Add(new Bh3LegendsBone(
            index,
            parentIndex,
            name,
            new Quaternion(qx, qy, qz, qw),
            new Vector3(tx, ty, tz),
            scale,
            flags,
            vertexStart,
            vertexCount));

        for (int i = 1; i < children.Count; i++)
        {
            if (children[i].Id != ChunkBoneNode)
            {
                throw children[i].Context(filePath).Malformed(
                    "bone_node_invalid",
                    $"Bone node child {i} has id {children[i].Id}; only the bone record first and child bone nodes ({ChunkBoneNode}) follow.");
            }

            CollectBones(children[i], data, filePath, bones, index);
        }
    }

    private static bool IsMeshPartId(ushort id)
    {
        switch (id)
        {
            case ChunkPositions:
            case ChunkNormals:
            case ChunkTangents:
            case ChunkTextureCoordinates:
            case ChunkIndices:
            case ChunkSkinReferences:
            case ChunkSkinWeights:
                return true;
            default:
                return false;
        }
    }

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> data, BigHugeGamesChunk chunk)
        => data.Slice(chunk.Offset + BigHugeGamesChunk.HeaderSize, chunk.Size - BigHugeGamesChunk.HeaderSize);

    private static List<BigHugeGamesChunk> InterpretedChildren(BigHugeGamesChunk chunk)
        => chunk.Children.Where(child => !child.Skipped).ToList();

    private static string DescribeIds(IReadOnlyList<BigHugeGamesChunk> chunks)
        => string.Join(", ", chunks.Select(child => child.Skipped ? $"{child.Id} (skipped)" : child.Id.ToString()));
}
