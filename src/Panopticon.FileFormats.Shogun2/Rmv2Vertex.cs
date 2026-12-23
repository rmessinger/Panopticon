#nullable enable

using System;
using System.Buffers.Binary;
using System.Numerics;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// One decoded RMV2 vertex in source space. Field offsets per layout: deep dive section 3, "Vertex
/// stride". Byte vectors decode in z, y, x byte order; stride 52 half vectors are stored x, y, z.
/// <see cref="TextureCoordinates1"/> is decoded only where the layout stores a second set.
/// </summary>
public readonly struct Rmv2Vertex
{
    public Rmv2Vertex(
        Vector3 position,
        Vector3? normal,
        Vector3? tangent,
        Vector3? binormal,
        Vector2? textureCoordinates0,
        Vector2? textureCoordinates1)
    {
        Position = position;
        Normal = normal;
        Tangent = tangent;
        Binormal = binormal;
        TextureCoordinates0 = textureCoordinates0;
        TextureCoordinates1 = textureCoordinates1;
    }

    public Vector3 Position { get; }

    public Vector3? Normal { get; }

    public Vector3? Tangent { get; }

    public Vector3? Binormal { get; }

    public Vector2? TextureCoordinates0 { get; }

    public Vector2? TextureCoordinates1 { get; }

    internal static Rmv2Vertex[] DecodeBlock(
        Rmv2VertexLayout layout,
        ReadOnlySpan<byte> block,
        int stride,
        int vertexCount)
    {
        if (layout == Rmv2VertexLayout.Unknown)
        {
            return Array.Empty<Rmv2Vertex>();
        }

        var vertices = new Rmv2Vertex[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            vertices[i] = DecodeVertex(layout, block.Slice(i * stride, stride));
        }

        return vertices;
    }

    private static Rmv2Vertex DecodeVertex(Rmv2VertexLayout layout, ReadOnlySpan<byte> v)
    {
        return layout switch
        {
            Rmv2VertexLayout.Half12 => new Rmv2Vertex(
                ReadHalfPosition(v, 0), null, null, null, ReadHalf2(v, 8), null),
            Rmv2VertexLayout.Half16 => new Rmv2Vertex(
                ReadHalfPosition(v, 0), null, null, null, null, null),
            Rmv2VertexLayout.Half28Flags => new Rmv2Vertex(
                ReadHalfPosition(v, 0), ReadByteVector(v, 12), ReadByteVector(v, 16), ReadByteVector(v, 20),
                ReadHalf2(v, 8), null),
            Rmv2VertexLayout.Half32 => new Rmv2Vertex(
                ReadHalfPosition(v, 0), ReadByteVector(v, 16), ReadByteVector(v, 20), ReadByteVector(v, 24),
                ReadHalf2(v, 8), ReadHalf2(v, 12)),
            Rmv2VertexLayout.Half40 => new Rmv2Vertex(
                ReadHalfPosition(v, 0), ReadByteVector(v, 20), ReadByteVector(v, 24), ReadByteVector(v, 28),
                ReadHalf2(v, 16), null),
            Rmv2VertexLayout.Float44 => new Rmv2Vertex(
                ReadFloat3(v, 0), ReadByteVector(v, 28), ReadByteVector(v, 32), ReadByteVector(v, 36),
                ReadFloat2(v, 12), ReadFloat2(v, 20)),
            Rmv2VertexLayout.Half52Vegetation => new Rmv2Vertex(
                ReadHalfPosition(v, 0), ReadHalf3(v, 8), ReadHalf3(v, 16), ReadHalf3(v, 24),
                ReadHalf2(v, 32), null),
            _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, "No decoder for this layout."),
        };
    }

    private static float ReadHalf(ReadOnlySpan<byte> v, int offset)
    {
        return (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(v[offset..]));
    }

    private static Vector3 ReadHalfPosition(ReadOnlySpan<byte> v, int offset)
    {
        // A nonzero w scales xyz; the census measured w = 1 in strides 40 and 52.
        var w = ReadHalf(v, offset + 6);
        var scale = w != 0.0f ? w : 1.0f;
        return new Vector3(
            ReadHalf(v, offset) * scale,
            ReadHalf(v, offset + 2) * scale,
            ReadHalf(v, offset + 4) * scale);
    }

    private static Vector2 ReadHalf2(ReadOnlySpan<byte> v, int offset)
    {
        return new Vector2(ReadHalf(v, offset), ReadHalf(v, offset + 2));
    }

    private static Vector3 ReadHalf3(ReadOnlySpan<byte> v, int offset)
    {
        return new Vector3(ReadHalf(v, offset), ReadHalf(v, offset + 2), ReadHalf(v, offset + 4));
    }

    private static Vector3 ReadFloat3(ReadOnlySpan<byte> v, int offset)
    {
        return new Vector3(
            BinaryPrimitives.ReadSingleLittleEndian(v[offset..]),
            BinaryPrimitives.ReadSingleLittleEndian(v[(offset + 4)..]),
            BinaryPrimitives.ReadSingleLittleEndian(v[(offset + 8)..]));
    }

    private static Vector2 ReadFloat2(ReadOnlySpan<byte> v, int offset)
    {
        return new Vector2(
            BinaryPrimitives.ReadSingleLittleEndian(v[offset..]),
            BinaryPrimitives.ReadSingleLittleEndian(v[(offset + 4)..]));
    }

    private static Vector3 ReadByteVector(ReadOnlySpan<byte> v, int offset)
    {
        // Stored as z, y, x bytes; the fourth byte of each 4-byte group is ignored.
        return new Vector3(UnitFromByte(v[offset + 2]), UnitFromByte(v[offset + 1]), UnitFromByte(v[offset]));
    }

    private static float UnitFromByte(byte value)
    {
        return value / 255.0f * 2.0f - 1.0f;
    }
}
