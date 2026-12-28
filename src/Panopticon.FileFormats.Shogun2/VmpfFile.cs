#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>Attachment point stored in a version 3 format 0 or 1 trailer.</summary>
public sealed record VmpfAttachment(string Name, Matrix4x4 Matrix, uint Bone);

public sealed record VmpfFloatParameter(string Name, float Value);

public sealed record VmpfVector4Parameter(string Name, Vector4 Value);

/// <summary>
/// Reader for SHOGUN 2 VMPF part files, versions 0, 2, and 3, vertex formats 0 to 2. Layout: deep dive
/// section 4. Positions are stored in the source space; skinned positions stay in their bone spaces
/// until <see cref="VmpfPart.GetBindPose"/> is called.
/// </summary>
public sealed class VmpfFile
{
    private const int HeaderSize = 36;
    private const int FormatTwoPrefixSize = 276;
    private const int FormatTwoNameSize = 80;
    private const int MaterialNameSize = 64;
    private const int NameSlotSize = 64;
    private const int AttachmentSize = 100;
    private const int FloatParameterSize = 68;
    private const int Vector4ParameterSize = 80;
    private const int SkeletonSlotIndex = 0;

    private VmpfFile(
        string path,
        uint version,
        uint vertexFormat,
        VmpfAttachment? attachment,
        IReadOnlyList<VmpfPart> parts,
        IReadOnlyList<VmpfFloatParameter> floatParameters,
        IReadOnlyList<VmpfVector4Parameter> vector4Parameters,
        string skeletonName,
        IReadOnlyList<string> materialNames,
        long trailingByteCount)
    {
        Path = path;
        Version = version;
        VertexFormat = vertexFormat;
        Attachment = attachment;
        Parts = parts;
        FloatParameters = floatParameters;
        Vector4Parameters = vector4Parameters;
        SkeletonName = skeletonName;
        MaterialNames = materialNames;
        TrailingByteCount = trailingByteCount;
    }

    public string Path { get; }

    public uint Version { get; }

    public uint VertexFormat { get; }

    public VmpfAttachment? Attachment { get; }

    public IReadOnlyList<VmpfPart> Parts { get; }

    public IReadOnlyList<VmpfFloatParameter> FloatParameters { get; }

    public IReadOnlyList<VmpfVector4Parameter> Vector4Parameters { get; }

    /// <summary>
    /// Skeleton name: name slot 0 for formats 0 and 1 (none in version 0, so empty), and the 80-byte
    /// trailer name for format 2.
    /// </summary>
    public string SkeletonName { get; }

    /// <summary>Material set names from name slots 1 and up (formats 0 and 1 only); empty otherwise.</summary>
    public IReadOnlyList<string> MaterialNames { get; }

    /// <summary>Bytes after the final parsed field. Zero when the file ends exactly where its layout ends.</summary>
    public long TrailingByteCount { get; }

    public static VmpfFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);

        var data = ReadAll(stream);
        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException(
                $"VMPF '{path}' is {data.Length} bytes; the header needs {HeaderSize} at offset 0.");
        }

        if (!data.AsSpan(0, 4).SequenceEqual("VMPF"u8))
        {
            throw new NotSupportedException(
                $"'{path}' has signature {Describe(data)} at offset 0, not 'VMPF'.");
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if (version is not (0 or 2 or 3))
        {
            throw new NotSupportedException(
                $"VMPF '{path}' has version {version} at offset 4; supported versions are 0, 2, and 3.");
        }

        var vertexFormat = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        if (vertexFormat > 2)
        {
            throw new NotSupportedException(
                $"VMPF '{path}' has vertex format {vertexFormat} at offset 8; supported formats are 0, 1, and 2.");
        }

        var attachmentFlag = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
        var partCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16));
        var floatCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28));
        var vector4Count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32));

        // Header totals are ignored: the part sums are authoritative where the header reads zero.
        var position = (long)HeaderSize;
        var parts = new List<VmpfPart>();
        for (var partIndex = 0; partIndex < partCount; partIndex++)
        {
            parts.Add(ReadPart(data, path, version, vertexFormat, partIndex, ref position));
        }

        VmpfAttachment? attachment = null;
        if (attachmentFlag != 0 && vertexFormat != 2)
        {
            Require(data, path, position, AttachmentSize, "attachment");
            attachment = ReadAttachment(data.AsSpan((int)position));
            position += AttachmentSize;
        }

        var floatParameters = new List<VmpfFloatParameter>();
        for (var i = 0; i < floatCount; i++)
        {
            Require(data, path, position, FloatParameterSize, "float parameter");
            var span = data.AsSpan((int)position);
            floatParameters.Add(new VmpfFloatParameter(
                Rmv2Utf16Field.Read(span.Slice(0, MaterialNameSize)),
                BinaryPrimitives.ReadSingleLittleEndian(span.Slice(MaterialNameSize))));
            position += FloatParameterSize;
        }

        var vector4Parameters = new List<VmpfVector4Parameter>();
        for (var i = 0; i < vector4Count; i++)
        {
            vector4Parameters.Add(ReadVector4Parameter(data, path, version, ref position));
        }

        var skeletonName = string.Empty;
        var materialNames = new List<string>();
        if (vertexFormat == 2)
        {
            Require(data, path, position, FormatTwoNameSize, "skeleton name");
            skeletonName = Rmv2Utf16Field.Read(data.AsSpan((int)position, FormatTwoNameSize));
            position += FormatTwoNameSize;
        }
        else
        {
            var slots = version switch
            {
                3 => 4,
                2 => 1,
                _ => 0,
            };
            Require(data, path, position, (long)NameSlotSize * slots, "name slots");
            for (var slot = 0; slot < slots; slot++)
            {
                var name = Rmv2Utf16Field.Read(data.AsSpan((int)position, NameSlotSize));
                if (slot == SkeletonSlotIndex)
                {
                    skeletonName = name;
                }
                else
                {
                    materialNames.Add(name);
                }

                position += NameSlotSize;
            }
        }

        return new VmpfFile(
            path,
            version,
            vertexFormat,
            attachment,
            parts,
            floatParameters,
            vector4Parameters,
            skeletonName,
            materialNames,
            data.Length - position);
    }

    private static VmpfPart ReadPart(
        byte[] data,
        string path,
        uint version,
        uint vertexFormat,
        int partIndex,
        ref long position)
    {
        var name = string.Empty;
        var boneIndex = -1;
        var materialNames = Array.Empty<string>();
        if (vertexFormat == 2)
        {
            Require(data, path, position, FormatTwoPrefixSize, $"part {partIndex} prefix");
            var prefix = data.AsSpan((int)position);
            name = Rmv2Utf16Field.Read(prefix.Slice(0, FormatTwoNameSize));
            boneIndex = BinaryPrimitives.ReadInt32LittleEndian(prefix.Slice(FormatTwoNameSize));
            materialNames = new string[3];
            for (var k = 0; k < 3; k++)
            {
                materialNames[k] = Rmv2Utf16Field.Read(prefix.Slice(FormatTwoNameSize + 4 + k * MaterialNameSize, MaterialNameSize));
            }

            position += FormatTwoPrefixSize;
        }

        Require(data, path, position, 8, $"part {partIndex} counts");
        var vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)position));
        var indexCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)position + 4));
        position += 8;

        var stride = vertexFormat switch
        {
            1 => version == 0 ? 40 : 48,
            _ => 64,
        };

        var vertexBytes = (long)stride * vertexCount;
        Require(data, path, position, vertexBytes, $"part {partIndex} vertex block of {vertexCount} vertices");
        var vertexStart = position;
        position += vertexBytes;

        var indexBytes = 2L * indexCount;
        Require(data, path, position, indexBytes, $"part {partIndex} index block of {indexCount} indices");
        var indices = new ushort[indexCount];
        for (var k = 0; k < indexCount; k++)
        {
            var index = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)position + 2 * k));
            if (index >= vertexCount)
            {
                throw new InvalidDataException(
                    $"VMPF '{path}' part {partIndex} index {k} at offset {position + 2 * k} is {index}, " +
                    $"at or above the vertex count {vertexCount}.");
            }

            indices[k] = index;
        }

        position += indexBytes;

        var vertices = new VmpfVertex[vertexCount];
        for (var v = 0; v < vertexCount; v++)
        {
            var span = data.AsSpan((int)(vertexStart + (long)stride * v), stride);
            vertices[v] = vertexFormat == 1
                ? VmpfVertex.DecodeSkinned(span, version != 0)
                : VmpfVertex.DecodeRigid(span);
        }

        return new VmpfPart(path, partIndex, version, vertexFormat, name, boneIndex, materialNames, vertices, indices);
    }

    private static VmpfAttachment ReadAttachment(ReadOnlySpan<byte> span)
    {
        var name = Rmv2Utf16Field.Read(span.Slice(0, 32));
        var matrix = new Matrix4x4(
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(32)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(36)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(40)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(44)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(48)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(52)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(56)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(60)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(64)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(68)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(72)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(76)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(80)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(84)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(88)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(92)));
        return new VmpfAttachment(name, matrix, BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(96)));
    }

    private static VmpfVector4Parameter ReadVector4Parameter(byte[] data, string path, uint version, ref long position)
    {
        if (version == 0)
        {
            // Version 0 stores the name twice: a 64-byte field, then a u16 count and that many UTF-16 units.
            Require(data, path, position, MaterialNameSize + 2, "vec4 parameter name");
            var name = Rmv2Utf16Field.Read(data.AsSpan((int)position, MaterialNameSize));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)position + MaterialNameSize));
            var valuesOffset = MaterialNameSize + 2 + 2L * count;
            var total = valuesOffset + 16;
            Require(data, path, position, total, "vec4 parameter values");
            var vector = ReadVector4(data.AsSpan((int)(position + valuesOffset)));
            position += total;
            return new VmpfVector4Parameter(name, vector);
        }

        Require(data, path, position, Vector4ParameterSize, "vec4 parameter");
        var span = data.AsSpan((int)position);
        var parameter = new VmpfVector4Parameter(
            Rmv2Utf16Field.Read(span.Slice(0, MaterialNameSize)),
            ReadVector4(span.Slice(MaterialNameSize)));
        position += Vector4ParameterSize;
        return parameter;
    }

    private static Vector4 ReadVector4(ReadOnlySpan<byte> span)
    {
        return new Vector4(
            BinaryPrimitives.ReadSingleLittleEndian(span),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(4)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(8)),
            BinaryPrimitives.ReadSingleLittleEndian(span.Slice(12)));
    }

    private static void Require(byte[] data, string path, long offset, long length, string what)
    {
        if (offset + length > data.Length)
        {
            throw new InvalidDataException(
                $"VMPF '{path}' is truncated at offset {offset}: {what} needs {length} bytes; the file has {data.Length}.");
        }
    }

    private static string Describe(byte[] data)
    {
        var length = Math.Min(4, data.Length);
        return $"0x{BitConverter.ToString(data, 0, length).Replace("-", string.Empty)}";
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
