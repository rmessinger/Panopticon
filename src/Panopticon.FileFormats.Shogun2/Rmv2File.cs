#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Reader for SHOGUN 2 RMV2 rigid models, versions 0 to 2. Layout: deep dive section 3. The reader
/// decodes every LOD and mesh in source space; pivots and axis conversion are the caller's job.
/// Unknown vertex layouts are reported through <see cref="Rmv2Mesh.Layout"/>, never thrown.
/// </summary>
public sealed class Rmv2File
{
    private const uint LegacyRigidModelMagic = 0x12345678;
    private const int HeaderSize = 12;
    private const int LodEntrySize = 20;
    private const int SkeletonNameSize = 512;
    private const int MeshHeaderSize = 48;
    private const int TextureSlotSize = 512;
    private const int ShaderNameSize = 64;
    private const int ModelNameSize = 64;
    private const int DeclaredTailSize = 172;
    private const int ConditionTextBytesInDeclaredTail = 124;

    private Rmv2File(string path, uint version, string skeletonName, IReadOnlyList<Rmv2Lod> lods)
    {
        Path = path;
        Version = version;
        SkeletonName = skeletonName;
        Lods = lods;
    }

    public string Path { get; }

    public uint Version { get; }

    /// <summary>Skeleton name; empty for version 0, which stores none.</summary>
    public string SkeletonName { get; }

    public IReadOnlyList<Rmv2Lod> Lods { get; }

    public static Rmv2File Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);

        var data = ReadAll(stream);
        if (data.Length < 4)
        {
            throw new InvalidDataException(
                $"RMV2 '{path}' is {data.Length} bytes; the signature at offset 0 needs 4.");
        }

        if (!data.AsSpan(0, 4).SequenceEqual("RMV2"u8))
        {
            var word = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (word == LegacyRigidModelMagic)
            {
                throw new NotSupportedException(
                    $"'{path}' has signature 0x{word:X8}: it is a legacy .rigid_model file, which is deferred. " +
                    "Only RMV2 (.rigid_model_v2) is supported.");
            }

            throw new NotSupportedException(
                $"'{path}' has signature 0x{word:X8} at offset 0, not 'RMV2'.");
        }

        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException(
                $"RMV2 '{path}' is truncated: the header needs {HeaderSize} bytes, the file has {data.Length}.");
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if (version > 2)
        {
            throw new NotSupportedException(
                $"RMV2 '{path}' has version {version} at offset 4; supported versions are 0, 1, and 2.");
        }

        var lodCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        var tableEnd = HeaderSize + (long)LodEntrySize * lodCount;
        if (tableEnd > data.Length)
        {
            throw new InvalidDataException(
                $"RMV2 '{path}' LOD table of {lodCount} entries ends at offset {tableEnd}, " +
                $"past the end of the file ({data.Length} bytes).");
        }

        var skeletonName = string.Empty;
        var headerEnd = tableEnd;
        if (version >= 1)
        {
            var nameEnd = tableEnd + 4 + SkeletonNameSize;
            if (nameEnd > data.Length)
            {
                throw new InvalidDataException(
                    $"RMV2 '{path}' skeleton name at offset {tableEnd} ends at {nameEnd}, " +
                    $"past the end of the file ({data.Length} bytes).");
            }

            skeletonName = Rmv2Utf16Field.Read(data.AsSpan((int)tableEnd + 4, SkeletonNameSize));
            headerEnd = nameEnd;
        }

        var lods = new Rmv2Lod[lodCount];
        for (var lodIndex = 0; lodIndex < lodCount; lodIndex++)
        {
            var entry = HeaderSize + LodEntrySize * lodIndex;
            var meshCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry));
            var totalVertexBytes = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 4));
            var totalIndexBytes = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 8));
            var firstMeshOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(entry + 12));
            var lodDistance = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(entry + 16));

            var meshes = ReadMeshes(data, path, version, lodIndex, meshCount, firstMeshOffset, headerEnd);
            lods[lodIndex] = new Rmv2Lod(
                meshCount, totalVertexBytes, totalIndexBytes, firstMeshOffset, lodDistance, meshes);
        }

        return new Rmv2File(path, version, skeletonName, lods);
    }

    private static List<Rmv2Mesh> ReadMeshes(
        ReadOnlySpan<byte> data,
        string path,
        uint version,
        int lodIndex,
        uint meshCount,
        uint firstMeshOffset,
        long headerEnd)
    {
        var meshes = new List<Rmv2Mesh>();
        if (meshCount == 0)
        {
            return meshes;
        }

        if (firstMeshOffset < headerEnd)
        {
            throw new InvalidDataException(
                $"RMV2 '{path}' LOD {lodIndex} first mesh offset {firstMeshOffset} is inside the header " +
                $"(header ends at {headerEnd}).");
        }

        if (firstMeshOffset + (long)MeshHeaderSize > data.Length)
        {
            throw new InvalidDataException(
                $"RMV2 '{path}' LOD {lodIndex} first mesh offset {firstMeshOffset} is past the end of the file " +
                $"({data.Length} bytes).");
        }

        long offset = firstMeshOffset;
        for (var meshIndex = 0; meshIndex < meshCount; meshIndex++)
        {
            var mesh = ReadMesh(data, path, version, lodIndex, meshIndex, offset);
            meshes.Add(mesh);
            offset = mesh.Offset + mesh.SectionSize;
        }

        return meshes;
    }

    private static Rmv2Mesh ReadMesh(
        ReadOnlySpan<byte> data,
        string path,
        uint version,
        int lodIndex,
        int meshIndex,
        long offset)
    {
        if (offset + MeshHeaderSize > data.Length)
        {
            throw MeshError(path, lodIndex, meshIndex, offset,
                $"mesh header is past the end of the file ({data.Length} bytes).");
        }

        var section = data.Slice((int)offset);
        var materialId = BinaryPrimitives.ReadUInt16LittleEndian(section);
        var renderFlags = BinaryPrimitives.ReadUInt16LittleEndian(section.Slice(2));
        var sectionSize = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(4));
        var vertexOffset = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(8));
        var vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(12));
        var indexOffset = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(16));
        var indexCount = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(20));
        var boundsMin = ReadVector3(section.Slice(24));
        var boundsMax = ReadVector3(section.Slice(36));

        if (sectionSize < MeshHeaderSize)
        {
            throw MeshError(path, lodIndex, meshIndex, offset,
                $"section size {sectionSize} is smaller than the {MeshHeaderSize}-byte header.");
        }

        if (offset + sectionSize > data.Length)
        {
            throw MeshError(path, lodIndex, meshIndex, offset,
                $"section size {sectionSize} runs past the end of the file ({data.Length} bytes).");
        }

        if (vertexOffset < MeshHeaderSize || vertexOffset > sectionSize)
        {
            throw MeshError(path, lodIndex, meshIndex, offset,
                $"vertex offset {vertexOffset} is outside the section of {sectionSize} bytes.");
        }

        if (indexOffset < vertexOffset || indexOffset > sectionSize)
        {
            throw MeshError(path, lodIndex, meshIndex, offset,
                $"index offset {indexOffset} is outside the section of {sectionSize} bytes after the vertex offset {vertexOffset}.");
        }

        var vertexBytes = indexOffset - vertexOffset;
        var stride = 0;
        if (vertexCount > 0)
        {
            if (vertexBytes % vertexCount != 0)
            {
                throw MeshError(path, lodIndex, meshIndex, offset,
                    $"vertex block of {vertexBytes} bytes is not a whole multiple of {vertexCount} vertices, " +
                    "so the stride is not a whole number.");
            }

            stride = checked((int)(vertexBytes / vertexCount));
        }

        if (indexOffset + 2L * indexCount > sectionSize)
        {
            throw MeshError(path, lodIndex, meshIndex, offset,
                $"index block of {indexCount} indices runs past the section end ({sectionSize} bytes).");
        }

        if (indexCount % 3 != 0)
        {
            throw MeshError(path, lodIndex, meshIndex, offset,
                $"index count {indexCount} is not a multiple of 3.");
        }

        var indices = new ushort[indexCount];
        for (var k = 0; k < indexCount; k++)
        {
            var index = BinaryPrimitives.ReadUInt16LittleEndian(section.Slice((int)indexOffset + 2 * k));
            if (index >= vertexCount)
            {
                throw MeshError(path, lodIndex, meshIndex, offset,
                    $"index {index} at index position {k} is at or above the vertex count {vertexCount}.");
            }

            indices[k] = index;
        }

        var material = ParseMaterial(section.Slice(MeshHeaderSize, (int)vertexOffset - MeshHeaderSize), version, materialId);
        var vertexBlock = section.Slice((int)vertexOffset, (int)vertexBytes).ToArray();
        var layout = Rmv2Mesh.ResolveLayout(version, materialId, stride);
        var vertices = Rmv2Vertex.DecodeBlock(layout, vertexBlock, stride, checked((int)vertexCount));

        return new Rmv2Mesh(
            meshIndex,
            offset,
            materialId,
            renderFlags,
            sectionSize,
            vertexCount,
            stride,
            layout,
            boundsMin,
            boundsMax,
            material.ModelName,
            material.ShaderName,
            material.TextureSlots,
            material.Tail,
            material.ConditionText,
            material.Pivot,
            vertexBlock,
            vertices,
            indices,
            material.BoneIndex);
    }

    private static MaterialFields ParseMaterial(ReadOnlySpan<byte> block, uint version, ushort materialId)
    {
        string? shaderName = null;
        var modelName = string.Empty;
        var slots = new List<string>();
        ReadOnlySpan<byte> tail;

        if (version == 0 && materialId == 7)
        {
            // One 512-byte texture path with no name field and no tail.
            if (block.Length >= TextureSlotSize)
            {
                slots.Add(Rmv2Utf16Field.Read(block.Slice(0, TextureSlotSize)));
            }

            tail = block.Length > TextureSlotSize ? block.Slice(TextureSlotSize) : ReadOnlySpan<byte>.Empty;
        }
        else
        {
            var position = 0;
            if (version == 2 && block.Length - position >= ShaderNameSize)
            {
                shaderName = Rmv2Utf16Field.Read(block.Slice(position, ShaderNameSize));
                position += ShaderNameSize;
            }

            if (block.Length - position >= ModelNameSize)
            {
                modelName = Rmv2Utf16Field.Read(block.Slice(position, ModelNameSize));
                position += ModelNameSize;
            }

            while (block.Length - position >= TextureSlotSize)
            {
                slots.Add(Rmv2Utf16Field.Read(block.Slice(position, TextureSlotSize)));
                position += TextureSlotSize;
            }

            tail = block.Slice(position);
        }

        var tailBytes = tail.ToArray();
        string? conditionText = null;
        if (version == 0 && tailBytes.Length == DeclaredTailSize)
        {
            conditionText = Rmv2Utf16Field.Read(tailBytes.AsSpan(0, ConditionTextBytesInDeclaredTail));
        }
        else if (version >= 1 && tailBytes.Length == 64)
        {
            conditionText = Rmv2Utf16Field.Read(tailBytes);
        }

        Vector3? pivot = null;
        if (tailBytes.Length == 12)
        {
            pivot = new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(tailBytes.AsSpan(0)),
                BinaryPrimitives.ReadSingleLittleEndian(tailBytes.AsSpan(4)),
                BinaryPrimitives.ReadSingleLittleEndian(tailBytes.AsSpan(8)));
        }

        int? boneIndex = null;
        if (tailBytes.Length == 4)
        {
            var bone = BinaryPrimitives.ReadInt32LittleEndian(tailBytes.AsSpan(0));
            boneIndex = bone >= 0 ? bone : null;
        }

        return new MaterialFields(modelName, shaderName, slots.ToArray(), tailBytes, conditionText, pivot, boneIndex);
    }

    private static Vector3 ReadVector3(ReadOnlySpan<byte> span)
    {
        return new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(span),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(4)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(8)));
    }

    private static InvalidDataException MeshError(string path, int lodIndex, int meshIndex, long offset, string detail)
    {
        return new InvalidDataException(
            $"RMV2 '{path}' LOD {lodIndex} mesh {meshIndex} at offset {offset}: {detail}");
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private readonly record struct MaterialFields(
        string ModelName,
        string? ShaderName,
        string[] TextureSlots,
        byte[] Tail,
        string? ConditionText,
        Vector3? Pivot,
        int? BoneIndex);
}
