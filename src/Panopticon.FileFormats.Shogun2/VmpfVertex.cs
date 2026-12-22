#nullable enable

using System;
using System.Buffers.Binary;
using System.Numerics;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// One decoded VMPF vertex in the bone space of each influence. Layouts: deep dive section 4, tables
/// "Vertex format 0", "Vertex format 1", and "Format 2 stride 64". Rigid vertices (formats 0 and 2)
/// store their single position, normal, tangent, and binormal in the rigid fields; their second
/// influence fields are zero or null and <see cref="Weight0"/> is 255.
/// </summary>
public readonly struct VmpfVertex
{
    public VmpfVertex(
        Vector3 position0,
        Vector3 position1,
        Vector2 uv,
        Vector3 normal0,
        Vector3 normal1,
        byte boneIndex0,
        byte boneIndex1,
        byte weight0,
        Vector3 tangent0,
        Vector3 binormal0,
        Vector3? tangent1,
        Vector3? binormal1)
    {
        Position0 = position0;
        Position1 = position1;
        Uv = uv;
        Normal0 = normal0;
        Normal1 = normal1;
        BoneIndex0 = boneIndex0;
        BoneIndex1 = boneIndex1;
        Weight0 = weight0;
        Tangent0 = tangent0;
        Binormal0 = binormal0;
        Tangent1 = tangent1;
        Binormal1 = binormal1;
    }

    /// <summary>Position in bone 0's space; the model-space position for rigid vertices.</summary>
    public Vector3 Position0 { get; }

    /// <summary>Position in bone 1's space; zero for rigid vertices and single-influence skinned vertices.</summary>
    public Vector3 Position1 { get; }

    public Vector2 Uv { get; }

    public Vector3 Normal0 { get; }

    /// <summary>Second-influence normal; zero for rigid vertices.</summary>
    public Vector3 Normal1 { get; }

    /// <summary>Bone index into the reference clip bone table.</summary>
    public byte BoneIndex0 { get; }

    public byte BoneIndex1 { get; }

    /// <summary>Raw influence weight of bone 0 (0 to 255). 255 marks a single-influence vertex.</summary>
    public byte Weight0 { get; }

    public Vector3 Tangent0 { get; }

    public Vector3 Binormal0 { get; }

    /// <summary>Second-influence tangent; null in version 0 skinned parts and for rigid vertices.</summary>
    public Vector3? Tangent1 { get; }

    /// <summary>Second-influence binormal; null in version 0 skinned parts and for rigid vertices.</summary>
    public Vector3? Binormal1 { get; }

    internal static VmpfVertex DecodeRigid(ReadOnlySpan<byte> v)
    {
        return new VmpfVertex(
            ReadFloat3(v, 0),
            Vector3.Zero,
            ReadFloat2(v, 28),
            ReadByteVector(v, 16),
            Vector3.Zero,
            boneIndex0: 0,
            boneIndex1: 0,
            weight0: 255,
            tangent0: ReadByteVector(v, 20),
            binormal0: ReadByteVector(v, 24),
            tangent1: null,
            binormal1: null);
    }

    internal static VmpfVertex DecodeSkinned(ReadOnlySpan<byte> v, bool hasSecondFrame)
    {
        return new VmpfVertex(
            ReadHalf3(v, 0),
            ReadHalf3(v, 8),
            new Vector2(ReadHalf(v, 6), ReadHalf(v, 14)),
            ReadByteVector(v, 24),
            ReadByteVector(v, 28),
            boneIndex0: v[27],
            boneIndex1: v[31],
            weight0: v[35],
            tangent0: ReadByteVector(v, 32),
            binormal0: ReadByteVector(v, 36),
            tangent1: hasSecondFrame ? ReadByteVector(v, 40) : null,
            binormal1: hasSecondFrame ? ReadByteVector(v, 44) : null);
    }

    private static float ReadHalf(ReadOnlySpan<byte> v, int offset)
    {
        return (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(v[offset..]));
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

    // Stored as z, y, x bytes with the zero or weight byte after them; same order as RMV2 (deep dive section 4).
    private static Vector3 ReadByteVector(ReadOnlySpan<byte> v, int offset)
    {
        return new Vector3(UnitFromByte(v[offset + 2]), UnitFromByte(v[offset + 1]), UnitFromByte(v[offset]));
    }

    private static float UnitFromByte(byte value)
    {
        return value / 255.0f * 2.0f - 1.0f;
    }
}
