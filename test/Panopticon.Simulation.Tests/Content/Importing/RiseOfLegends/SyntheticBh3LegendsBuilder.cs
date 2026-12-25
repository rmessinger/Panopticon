using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Writes synthetic Rise of Legends BH3 byte images entirely in memory: chunk
/// framing, geometry arrays, and bone records. Every byte pattern is composed
/// by this builder, so tests need no installed game file. Expected values in
/// the tests are separate hand-written literals, never derived from this
/// builder or from the reader.
/// </summary>
internal static class SyntheticBh3LegendsBuilder
{
    public const ushort RootChunkId = 0;
    public const ushort MeshChunkId = 1;
    public const ushort PositionsChunkId = 2;
    public const ushort NormalsChunkId = 3;
    public const ushort UvChunkId = 4;
    public const ushort IndexChunkId = 5;
    public const ushort BoneNodeChunkId = 6;
    public const ushort BoneRecordChunkId = 7;
    public const ushort TangentsChunkId = 8;
    public const ushort SkinWeightsChunkId = 50;
    public const ushort SkinReferencesChunkId = 51;
    public const ushort BoundsChunkId = 13;
    public const ushort BoundsLeafChunkId = 14;
    public const ushort UnknownRootChunkAId = 70;
    public const ushort UnknownRootChunkBId = 90;
    public const ushort UnknownMeshChunkId = 110;
    public const ushort UnknownBoneChunkId = 113;
    public const ushort BoneRecordWithBlockChunkId = 111;
    public const ushort ContainerChunkId = 1000;
    public const ushort ExporterVersionChunkId = 1001;
    public const ushort ExportStringChunkId = 1002;

    public const uint BoneFlagExtendedTail = 0x200;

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

    /// <summary>Chunk 2: u32 count, then count bone-local positions as three little endian floats.</summary>
    public static byte[] PositionsChunk(IReadOnlyList<Vector3> positions)
    {
        var payload = new byte[4 + 12 * positions.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)positions.Count);
        for (var i = 0; i < positions.Count; i++)
        {
            WriteFloat(payload, 4 + i * 12, positions[i].X);
            WriteFloat(payload, 8 + i * 12, positions[i].Y);
            WriteFloat(payload, 12 + i * 12, positions[i].Z);
        }

        return Chunk(PositionsChunkId, payload);
    }

    /// <summary>Chunk 3: u32 count, then count packed float3 normals as stored.</summary>
    public static byte[] NormalsChunk(IReadOnlyList<Vector3> normals)
    {
        return Chunk(NormalsChunkId, Float3ArrayPayload(normals));
    }

    /// <summary>Chunk 8: u32 count, then count packed float3 tangents.</summary>
    public static byte[] TangentsChunk(IReadOnlyList<Vector3> tangents)
    {
        return Chunk(TangentsChunkId, Float3ArrayPayload(tangents));
    }

    /// <summary>Chunk 4: u32 count, then count render-vertex texture coordinates as two floats.</summary>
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

    /// <summary>Chunk 5: u32 count, then count little endian u16 render-vertex indices.</summary>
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

    /// <summary>Chunk 51: u32 count, then one u32 render-vertex reference per skin entry.</summary>
    public static byte[] SkinReferenceChunk(params uint[] references)
    {
        var payload = new byte[4 + 4 * references.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)references.Length);
        for (var i = 0; i < references.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4 + i * 4), references[i]);
        }

        return Chunk(SkinReferencesChunkId, payload);
    }

    /// <summary>Chunk 50: u32 count, then one float weight per skin entry.</summary>
    public static byte[] SkinWeightChunk(params float[] weights)
    {
        var payload = new byte[4 + 4 * weights.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)weights.Length);
        for (var i = 0; i < weights.Length; i++)
        {
            WriteFloat(payload, 4 + i * 4, weights[i]);
        }

        return Chunk(SkinWeightsChunkId, payload);
    }

    /// <summary>
    /// Chunk 7 bone record, or chunk 111 when a block is given: i32 vertex
    /// start, i32 vertex count, cstring name (i32 length including the NUL),
    /// quaternion x y z w, translation x y z, scale, u32 flags, then the
    /// chunk 111 u32 block size and block bytes, then 8 bytes when flag 0x200
    /// is set.
    /// </summary>
    public static byte[] BoneRecord(
        string name,
        int vertexStart,
        int vertexCount,
        Quaternion rotation,
        Vector3 translation,
        float scale,
        uint flags,
        byte[]? block = null)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        int fixedLength = 12 + nameBytes.Length + 1 + 36;
        int blockLength = block is null ? 0 : 4 + block.Length;
        int tailLength = (flags & BoneFlagExtendedTail) != 0 ? 8 : 0;
        var payload = new byte[fixedLength + blockLength + tailLength];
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
        WriteFloat(payload, floats + 28, scale);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(floats + 32), flags);

        int cursor = fixedLength;
        if (block is not null)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(cursor), (uint)block.Length);
            Buffer.BlockCopy(block, 0, payload, cursor + 4, block.Length);
            cursor += blockLength;
        }

        for (int i = 0; i < tailLength; i++)
        {
            payload[cursor + i] = 0x5a;
        }

        return Chunk(block is null ? BoneRecordChunkId : BoneRecordWithBlockChunkId, payload);
    }

    /// <summary>Chunk 6 bone node: empty payload, bone record first, then child nodes.</summary>
    public static byte[] BoneNode(params byte[][] children)
    {
        return Chunk(BoneNodeChunkId, Array.Empty<byte>(), children);
    }

    /// <summary>Chunk 1 mesh container: empty payload over the geometry chunks.</summary>
    public static byte[] MeshChunk(params byte[][] geometry)
    {
        return Chunk(MeshChunkId, Array.Empty<byte>(), geometry);
    }

    /// <summary>Chunk 1000 header container: empty payload over chunks 1001 and 1002.</summary>
    public static byte[] ContainerChunk(uint exporterVersion, string exportString)
    {
        return Chunk(
            ContainerChunkId,
            Array.Empty<byte>(),
            Chunk(ExporterVersionChunkId, U32(exporterVersion)),
            Chunk(ExportStringChunkId, Encoding.ASCII.GetBytes(exportString)));
    }

    /// <summary>Chunk 13 bounds container over empty leaf chunks 14 to 16, mirroring the corpus shape.</summary>
    public static byte[] BoundsChunk()
    {
        return Chunk(
            BoundsChunkId,
            Array.Empty<byte>(),
            Chunk(BoundsLeafChunkId, Array.Empty<byte>()),
            Chunk((ushort)(BoundsLeafChunkId + 1), Array.Empty<byte>()),
            Chunk((ushort)(BoundsLeafChunkId + 2), Array.Empty<byte>()));
    }

    /// <summary>Unknown chunk: skipped as a bounded block and reported with a diagnostic.</summary>
    public static byte[] UnknownChunk(ushort id, byte[] payload)
    {
        return Chunk(id, payload);
    }

    /// <summary>Chunk 0 root: empty payload over the header container, mesh and bone pair, and trailers.</summary>
    public static byte[] Model(params byte[][] rootChildren)
    {
        return Chunk(RootChunkId, Array.Empty<byte>(), rootChildren);
    }

    private static byte[] Float3ArrayPayload(IReadOnlyList<Vector3> values)
    {
        var payload = new byte[4 + 12 * values.Count];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, (uint)values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            WriteFloat(payload, 4 + i * 12, values[i].X);
            WriteFloat(payload, 8 + i * 12, values[i].Y);
            WriteFloat(payload, 12 + i * 12, values[i].Z);
        }

        return payload;
    }

    private static void WriteFloat(byte[] bytes, int offset, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value);
    }
}
