#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>One equipment vertex in the space of its part's bone: position, normal, and texture coordinates as stored.</summary>
public sealed record WarscapeEquipmentLibraryVertex(Vector3 Position, Vector3 Normal, Vector2 TextureCoordinates);

/// <summary>One rigid equipment part. <see cref="BoneIndex"/> is -1 for helper parts that have no bone.</summary>
public sealed record WarscapeEquipmentLibraryPart(
    string Name,
    int BoneIndex,
    IReadOnlyList<WarscapeEquipmentLibraryVertex> Vertices,
    IReadOnlyList<ushort> Indices);

/// <summary>A named file-level float parameter.</summary>
public sealed record WarscapeEquipmentLibraryFloatParameter(string Name, float Value);

/// <summary>A named file-level vector parameter: a UTF-16 text and four floats.</summary>
public sealed record WarscapeEquipmentLibraryVectorParameter(string Name, string Text, Vector4 Value);

/// <summary>
/// NAPOLEON equipment library: a <c>.variant_part_mesh</c> VMPF file of format 2, such as
/// <c>variantmodels/equipment/mesh.variant_part_mesh</c>. It holds rigid equipment parts, each in the space of one
/// reference bone. Layout, little-endian: "VMPF", u32 version (0), u32 format (2), u32 attachment (0), u32 part count,
/// u32 total vertex count, u32 total index count, u32 float parameter count, u32 vector parameter count. Then the parts,
/// the float parameters, and the vector parameters, ending exactly at the end of the file.
/// </summary>
/// <remarks>
/// Every count is checked against the bytes left before any allocation. Totals must equal the part sums, indices must
/// be below their part's vertex count, index counts must be multiples of 3, and positions, normals, and texture
/// coordinates must be finite. Bytes 36 to 63 of each vertex are not decoded.
/// </remarks>
public sealed class WarscapeEquipmentLibraryFile
{
    private const int HeaderSize = 36;
    private const uint SupportedVersion = 0;
    private const uint EquipmentFormat = 2;
    private const uint NoAttachment = 0;
    private const int PartNameSize = 80;
    private const int PartHeaderSize = PartNameSize + 4 + 4 + 4;
    private const int VertexSize = 64;
    private const int IndexSize = 2;
    private const int ParameterNameSize = 64;
    private const int FloatParameterSize = ParameterNameSize + 4;
    private const int VectorParameterMinimumSize = ParameterNameSize + 2 + 16;

    private WarscapeEquipmentLibraryFile(
        string path,
        IReadOnlyList<WarscapeEquipmentLibraryPart> parts,
        IReadOnlyList<WarscapeEquipmentLibraryFloatParameter> floatParameters,
        IReadOnlyList<WarscapeEquipmentLibraryVectorParameter> vectorParameters)
    {
        Path = path;
        Parts = parts;
        FloatParameters = floatParameters;
        VectorParameters = vectorParameters;
    }

    /// <summary>Source path supplied to the reader.</summary>
    public string Path { get; }

    /// <summary>Parts in file order.</summary>
    public IReadOnlyList<WarscapeEquipmentLibraryPart> Parts { get; }

    /// <summary>File-level float parameters in stored order.</summary>
    public IReadOnlyList<WarscapeEquipmentLibraryFloatParameter> FloatParameters { get; }

    /// <summary>File-level vector parameters in stored order.</summary>
    public IReadOnlyList<WarscapeEquipmentLibraryVectorParameter> VectorParameters { get; }

    /// <summary>
    /// Reads a format 2 equipment library. Throws <see cref="InvalidDataException"/> naming <paramref name="path"/> for a
    /// wrong signature, version, format, or attachment flag, a count that exceeds the bytes left, a truncated field,
    /// an index outside its part, a non-finite value, a total that disagrees with the parts, or trailing bytes.
    /// </summary>
    public static WarscapeEquipmentLibraryFile Read(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(path);

        var cursor = new Cursor(bytes, path);
        cursor.Require(HeaderSize, "header");
        if (!cursor.ReadSpan(4).SequenceEqual("VMPF"u8))
        {
            throw new InvalidDataException($"VMPF equipment library '{path}' has no 'VMPF' signature at offset 0.");
        }

        var version = cursor.ReadU32();
        if (version != SupportedVersion)
        {
            throw cursor.Fail($"version {version}; expected {SupportedVersion}");
        }

        var format = cursor.ReadU32();
        if (format != EquipmentFormat)
        {
            throw cursor.Fail($"format {format}; an equipment library is format {EquipmentFormat}");
        }

        var attachment = cursor.ReadU32();
        if (attachment != NoAttachment)
        {
            throw cursor.Fail($"attachment flag {attachment}; expected {NoAttachment}");
        }

        var partCount = cursor.ReadU32();
        var totalVertices = cursor.ReadU32();
        var totalIndices = cursor.ReadU32();
        var floatCount = cursor.ReadU32();
        var vectorCount = cursor.ReadU32();

        cursor.RequireCount(partCount, PartHeaderSize, "part");
        var parts = new List<WarscapeEquipmentLibraryPart>();
        long vertexSum = 0;
        long indexSum = 0;
        for (var partIndex = 0u; partIndex < partCount; partIndex++)
        {
            var name = cursor.ReadName(PartNameSize);
            var bone = cursor.ReadI32();
            var vertexCount = cursor.ReadU32();
            var indexCount = cursor.ReadU32();
            cursor.Require((long)vertexCount * VertexSize + (long)indexCount * IndexSize, $"part '{name}' ({vertexCount} vertices, {indexCount} indices)");
            if (indexCount % 3 != 0)
            {
                throw cursor.Fail($"part '{name}' has {indexCount} indices; a multiple of 3 is required");
            }

            var vertices = new WarscapeEquipmentLibraryVertex[vertexCount];
            for (var v = 0; v < vertices.Length; v++)
            {
                vertices[v] = ReadVertex(cursor, name, v);
            }

            var indices = new ushort[indexCount];
            for (var i = 0; i < indices.Length; i++)
            {
                var index = cursor.ReadU16();
                if (index >= vertexCount)
                {
                    throw cursor.Fail($"part '{name}' index {index} at position {i} is not below its {vertexCount} vertices");
                }

                indices[i] = index;
            }

            vertexSum += vertexCount;
            indexSum += indexCount;
            parts.Add(new WarscapeEquipmentLibraryPart(name, bone, vertices, indices));
        }

        if (vertexSum != totalVertices || indexSum != totalIndices)
        {
            throw cursor.Fail(
                $"header totals {totalVertices} vertices and {totalIndices} indices disagree with the parts' sums {vertexSum} and {indexSum}");
        }

        cursor.RequireCount(floatCount, FloatParameterSize, "float parameter");
        var floatParameters = new List<WarscapeEquipmentLibraryFloatParameter>();
        for (var i = 0u; i < floatCount; i++)
        {
            var name = cursor.ReadName(ParameterNameSize);
            floatParameters.Add(new WarscapeEquipmentLibraryFloatParameter(name, cursor.ReadF32()));
        }

        cursor.RequireCount(vectorCount, VectorParameterMinimumSize, "vector parameter");
        var vectorParameters = new List<WarscapeEquipmentLibraryVectorParameter>();
        for (var i = 0u; i < vectorCount; i++)
        {
            var name = cursor.ReadName(ParameterNameSize);
            var length = cursor.ReadU16();
            cursor.Require(length * 2, $"vector parameter '{name}' text of {length} characters");
            var text = Encoding.Unicode.GetString(cursor.ReadSpan(length * 2));
            var value = new Vector4(cursor.ReadF32(), cursor.ReadF32(), cursor.ReadF32(), cursor.ReadF32());
            vectorParameters.Add(new WarscapeEquipmentLibraryVectorParameter(name, text, value));
        }

        if (cursor.Remaining != 0)
        {
            throw cursor.Fail($"{cursor.Remaining} trailing bytes after the last field");
        }

        return new WarscapeEquipmentLibraryFile(path, parts, floatParameters, vectorParameters);
    }

    private static WarscapeEquipmentLibraryVertex ReadVertex(Cursor cursor, string partName, int vertexIndex)
    {
        var block = cursor.ReadSpan(VertexSize);
        var position = new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(block[0..]),
            BinaryPrimitives.ReadSingleLittleEndian(block[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(block[8..]));
        var normal = new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(block[12..]),
            BinaryPrimitives.ReadSingleLittleEndian(block[16..]),
            BinaryPrimitives.ReadSingleLittleEndian(block[20..]));
        var uv = new Vector2(
            BinaryPrimitives.ReadSingleLittleEndian(block[28..]),
            BinaryPrimitives.ReadSingleLittleEndian(block[32..]));
        if (!IsFinite(position) || !IsFinite(normal) || !IsFinite(uv))
        {
            throw cursor.Fail($"part '{partName}' vertex {vertexIndex} has a non-finite position, normal, or texture coordinate");
        }

        return new WarscapeEquipmentLibraryVertex(position, normal, uv);
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static bool IsFinite(Vector2 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y);
    }

    /// <summary>Little-endian cursor over the file bytes. Each read checks the remaining bytes first.</summary>
    private sealed class Cursor
    {
        private readonly byte[] _data;
        private readonly string _path;
        private int _position;

        public Cursor(byte[] data, string path)
        {
            _data = data;
            _path = path;
        }

        public long Remaining => _data.Length - _position;

        public void Require(long bytes, string what)
        {
            if (bytes > Remaining)
            {
                throw Fail($"{what} needs {bytes} bytes but {Remaining} remain");
            }
        }

        /// <summary>Checks that <paramref name="count"/> records of <paramref name="each"/> bytes fit in the bytes left.</summary>
        public void RequireCount(uint count, int each, string what)
        {
            Require((long)count * each, $"{count} {what}s");
        }

        public ReadOnlySpan<byte> ReadSpan(int bytes)
        {
            Require(bytes, "field");
            var span = _data.AsSpan(_position, bytes);
            _position += bytes;
            return span;
        }

        public uint ReadU32()
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(ReadSpan(4));
        }

        public int ReadI32()
        {
            return BinaryPrimitives.ReadInt32LittleEndian(ReadSpan(4));
        }

        public float ReadF32()
        {
            return BinaryPrimitives.ReadSingleLittleEndian(ReadSpan(4));
        }

        public ushort ReadU16()
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(ReadSpan(2));
        }

        /// <summary>Reads a zero-padded UTF-16LE field of <paramref name="size"/> bytes, ending at the first NUL unit.</summary>
        public string ReadName(int size)
        {
            var field = ReadSpan(size);
            var length = 0;
            while (length + 1 < field.Length && (field[length] != 0 || field[length + 1] != 0))
            {
                length += 2;
            }

            return Encoding.Unicode.GetString(field[..length]);
        }

        public InvalidDataException Fail(string message)
        {
            return new InvalidDataException($"VMPF equipment library '{_path}' at offset {_position}: {message}.");
        }
    }
}
