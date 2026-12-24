using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Writes synthetic BH3 byte images entirely in memory: chunk framing, geometry
/// arrays, and bone records. Every byte pattern is composed by this builder, so
/// tests need no installed game file. Expected values in the tests are separate
/// hand-written literals, never derived from this builder or from the reader.
/// </summary>
internal static class SyntheticBh3Builder
{
    public const ushort RootChunkId = 0;
    public const ushort MeshChunkId = 1;
    public const ushort PositionsChunkId = 2;
    public const ushort NormalsChunkId = 3;
    public const ushort UvChunkId = 4;
    public const ushort IndexChunkId = 5;
    public const ushort BoneNodeChunkId = 6;
    public const ushort BoneRecordChunkId = 7;

    public static byte[] Concat(params byte[][] parts)
    {
        int length = 0;
        foreach (var part in parts)
        {
            length += part.Length;
        }

        var bytes = new byte[length];
        int cursor = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, bytes, cursor, part.Length);
            cursor += part.Length;
        }

        return bytes;
    }

    /// <summary>u32 size including the 8-byte header, u16 id, u16 declared child count.</summary>
    public static byte[] Chunk(ushort id, byte[] payload, params byte[][] children)
    {
        int bodyLength = payload.Length;
        foreach (var child in children)
        {
            bodyLength += child.Length;
        }

        var bytes = new byte[8 + bodyLength];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), id);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)children.Length);
        Buffer.BlockCopy(payload, 0, bytes, 8, payload.Length);
        int cursor = 8 + payload.Length;
        foreach (var child in children)
        {
            Buffer.BlockCopy(child, 0, bytes, cursor, child.Length);
            cursor += child.Length;
        }

        return bytes;
    }

    public static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    public static byte[] I32(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    public static byte[] U16(ushort value)
    {
        var bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        return bytes;
    }

    public static byte[] F32(float value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>Chunk 2: u32 count, then count homogeneous vertices as four little endian floats.</summary>
    public static byte[] PositionsChunk(IReadOnlyList<Vector4> positions)
    {
        var payload = new byte[4 + 16 * positions.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)positions.Count);
        for (var i = 0; i < positions.Count; i++)
        {
            WriteFloat(payload, 4 + i * 16, positions[i].X);
            WriteFloat(payload, 8 + i * 16, positions[i].Y);
            WriteFloat(payload, 12 + i * 16, positions[i].Z);
            WriteFloat(payload, 16 + i * 16, positions[i].W);
        }

        return Chunk(PositionsChunkId, payload);
    }

    /// <summary>
    /// Chunk 3: u32 count, then count * tightly packed float3, then a separate
    /// count * 4 pad block of exporter residue. The pad defaults to a nonzero
    /// sentinel so that reading the packed block with a 16-byte stride cannot
    /// reproduce the expected distinct normals.
    /// </summary>
    public static byte[] NormalsChunk(IReadOnlyList<Vector3> normals, byte[]? padBlock = null)
    {
        var pad = padBlock ?? SentinelPad(normals.Count);
        var payload = new byte[4 + 12 * normals.Count + pad.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)normals.Count);
        for (var i = 0; i < normals.Count; i++)
        {
            WriteFloat(payload, 4 + i * 12, normals[i].X);
            WriteFloat(payload, 8 + i * 12, normals[i].Y);
            WriteFloat(payload, 12 + i * 12, normals[i].Z);
        }

        Buffer.BlockCopy(pad, 0, payload, 4 + 12 * normals.Count, pad.Length);
        return Chunk(NormalsChunkId, payload);
    }

    /// <summary>Nonzero per-vertex pad bytes, matching the debug-heap fill the corpus shows.</summary>
    public static byte[] SentinelPad(int vertexCount)
    {
        var pad = new byte[4 * vertexCount];
        Array.Fill(pad, (byte)0xcd);
        return pad;
    }

    /// <summary>Chunk 4: u32 count, then count texture coordinates as two little endian floats.</summary>
    public static byte[] UvChunk(IReadOnlyList<Vector2> textureCoordinates)
    {
        var payload = new byte[4 + 8 * textureCoordinates.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)textureCoordinates.Count);
        for (var i = 0; i < textureCoordinates.Count; i++)
        {
            WriteFloat(payload, 4 + i * 8, textureCoordinates[i].X);
            WriteFloat(payload, 8 + i * 8, textureCoordinates[i].Y);
        }

        return Chunk(UvChunkId, payload);
    }

    /// <summary>Chunk 5: u32 count, then count little endian u16 vertex indices.</summary>
    public static byte[] IndexChunk(params ushort[] indices)
    {
        var payload = new byte[4 + 2 * indices.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)indices.Length);
        for (var i = 0; i < indices.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4 + i * 2), indices[i]);
        }

        return Chunk(IndexChunkId, payload);
    }

    /// <summary>
    /// Chunk 7 bone record: i32 vertex start, i32 vertex count, cstring name
    /// (i32 length including the NUL), quaternion x y z w, translation x y z,
    /// and a trailing f32 that repeats quaternion x.
    /// </summary>
    public static byte[] BoneRecord(string name, int vertexStart, int vertexCount, Quaternion rotation, Vector3 translation)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        var payload = new byte[12 + nameBytes.Length + 1 + 32];
        BinaryPrimitives.WriteInt32LittleEndian(payload, vertexStart);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), vertexCount);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(8), nameBytes.Length + 1);
        Buffer.BlockCopy(nameBytes, 0, payload, 12, nameBytes.Length);
        payload[12 + nameBytes.Length] = 0;

        int floats = 12 + nameBytes.Length + 1;
        WriteFloat(payload, floats, rotation.X);
        WriteFloat(payload, floats + 4, rotation.Y);
        WriteFloat(payload, floats + 8, rotation.Z);
        WriteFloat(payload, floats + 12, rotation.W);
        WriteFloat(payload, floats + 16, translation.X);
        WriteFloat(payload, floats + 20, translation.Y);
        WriteFloat(payload, floats + 24, translation.Z);
        WriteFloat(payload, floats + 28, rotation.X);
        return Chunk(BoneRecordChunkId, payload);
    }

    /// <summary>Chunk 6 bone node: empty payload, bone record first, then child nodes.</summary>
    public static byte[] BoneNode(params byte[][] children)
    {
        return Chunk(BoneNodeChunkId, Array.Empty<byte>(), children);
    }

    /// <summary>Chunk 1 mesh container: empty payload over the position, normal, uv, and index chunks.</summary>
    public static byte[] MeshChunk(params byte[][] geometry)
    {
        return Chunk(MeshChunkId, Array.Empty<byte>(), geometry);
    }

    /// <summary>Chunk 0 root: empty payload over the mesh and bone pair.</summary>
    public static byte[] Model(params byte[][] rootChildren)
    {
        return Chunk(RootChunkId, Array.Empty<byte>(), rootChildren);
    }

    private static void WriteFloat(byte[] bytes, int offset, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value);
    }
}
