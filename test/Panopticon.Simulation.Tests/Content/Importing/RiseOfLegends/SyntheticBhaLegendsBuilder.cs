using System;
using System.Buffers.Binary;
using System.Numerics;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Writes synthetic Rise of Legends BHA byte images entirely in memory: chunk
/// framing, key records, flag byte blocks, and track trees. Every byte
/// pattern is composed here, so tests need no installed game file. Expected
/// values in the tests are separate hand-written literals, never derived from
/// this builder or from the reader.
/// </summary>
internal static class SyntheticBhaLegendsBuilder
{
    public const ushort RootChunkId = 0;
    public const ushort KeysChunkId = 7;
    public const ushort TrackChunkId = 8;
    public const ushort KeyFlagsChunkId = 130;
    public const ushort ContainerChunkId = 1000;
    public const ushort ExporterVersionChunkId = 1001;
    public const ushort ExportStringChunkId = 1002;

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

    public static byte[] Fill(int length, byte value)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, value);
        return bytes;
    }

    public static byte[] F32(float value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>One 36-byte key record: f32 duration, quaternion x y z w, translation x y z, and a trailing uniform scale f32.</summary>
    public static byte[] Key(float duration, Quaternion rotation, Vector3 translation, float scale)
    {
        return Concat(
            F32(duration),
            F32(rotation.X),
            F32(rotation.Y),
            F32(rotation.Z),
            F32(rotation.W),
            F32(translation.X),
            F32(translation.Y),
            F32(translation.Z),
            F32(scale));
    }

    /// <summary>Chunk 7: i32 declared key count, then the key records.</summary>
    public static byte[] Keys(int declaredKeyCount, params byte[][] records)
        => Chunk(KeysChunkId, Concat(I32(declaredKeyCount), Concat(records)));

    public static byte[] Keys(params byte[][] records) => Keys(records.Length, records);

    /// <summary>Chunk 130: one raw flag byte per key.</summary>
    public static byte[] KeyFlags(params byte[] flags) => Chunk(KeyFlagsChunkId, (byte[])flags.Clone());

    /// <summary>Chunk 1000 header container: empty payload over chunks 1001 and 1002.</summary>
    public static byte[] ContainerChunk(uint exporterVersion, string exportString)
    {
        return Chunk(
            ContainerChunkId,
            Array.Empty<byte>(),
            Chunk(ExporterVersionChunkId, U32(exporterVersion)),
            Chunk(ExportStringChunkId, System.Text.Encoding.ASCII.GetBytes(exportString)));
    }

    /// <summary>Chunk 8 track: empty payload over the keys chunk first, then child tracks.</summary>
    public static byte[] Track(params byte[][] children) => Chunk(TrackChunkId, Array.Empty<byte>(), children);

    /// <summary>Unknown chunk: skipped as a bounded block and reported with a diagnostic.</summary>
    public static byte[] UnknownChunk(ushort id, byte[] payload) => Chunk(id, payload);

    /// <summary>Chunk 0 root: empty payload over the header container and the root track trees.</summary>
    public static byte[] Clip(params byte[][] rootChildren) => Chunk(RootChunkId, Array.Empty<byte>(), rootChildren);
}
