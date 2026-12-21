using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Builds PFHs pack images in memory for install-free tests. Layout: 32-byte header, reference
/// index, file index, then entry data at 16-byte aligned offsets with no trailing padding, so the
/// last entry ends exactly at end of file.
/// </summary>
internal static class SyntheticPackBuilder
{
    internal const uint FlagStoredSize = 0x20;
    internal const uint FlagTimestamp = 0x40;

    internal readonly record struct Entry(string Path, byte[] Stored, uint UncompressedSize, ulong Timestamp = 0);

    internal static Entry Raw(string path, byte[] data)
    {
        return new Entry(path, data, (uint)data.Length);
    }

    internal static Entry Lz4Literals(string path, byte[] data)
    {
        return new Entry(path, Lz4LiteralBlock(data), (uint)data.Length);
    }

    internal static byte[] Build(uint typeWord, IReadOnlyList<Entry> entries, IReadOnlyList<string>? references = null, ulong timestamp = 0)
    {
        var referenceBytes = new List<byte>();
        foreach (var reference in references ?? Array.Empty<string>())
        {
            referenceBytes.AddRange(Encoding.UTF8.GetBytes(reference));
            referenceBytes.Add(0);
        }

        var hasStoredSize = (typeWord & FlagStoredSize) != 0;
        var hasTimestamp = (typeWord & FlagTimestamp) != 0;

        var index = new MemoryStream();
        var offsets = new ulong[entries.Count];
        var indexEnd = 32UL + (ulong)referenceBytes.Count;
        foreach (var entry in entries)
        {
            indexEnd += 8 + 4 + (hasStoredSize ? 4UL : 0UL) + (hasTimestamp ? 8UL : 0UL) + (ulong)Encoding.UTF8.GetByteCount(entry.Path) + 1;
        }

        var dataOffset = AlignUp(indexEnd, 16);
        for (var i = 0; i < entries.Count; i++)
        {
            offsets[i] = dataOffset;
            dataOffset = AlignUp(dataOffset + (ulong)entries[i].Stored.Length, 16);
        }

        var indexSize = indexEnd - 32UL - (ulong)referenceBytes.Count;
        using (var writer = new BinaryWriter(index, Encoding.UTF8, leaveOpen: true))
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                writer.Write(offsets[i]);
                writer.Write(entry.UncompressedSize);
                if (hasStoredSize)
                {
                    writer.Write((uint)entry.Stored.Length);
                }

                if (hasTimestamp)
                {
                    writer.Write(entry.Timestamp);
                }

                writer.Write(Encoding.UTF8.GetBytes(entry.Path));
                writer.Write((byte)0);
            }
        }

        var output = new MemoryStream();
        var header = new byte[32];
        Encoding.ASCII.GetBytes("PFHs").CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), typeWord);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)(references?.Count ?? 0));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)referenceBytes.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)entries.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)indexSize);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), timestamp);
        output.Write(header);
        output.Write(referenceBytes.ToArray());
        output.Write(index.ToArray());

        for (var i = 0; i < entries.Count; i++)
        {
            while (output.Length < (long)offsets[i])
            {
                output.WriteByte(0);
            }

            output.Write(entries[i].Stored);
        }

        return output.ToArray();
    }

    /// <summary>Literals-only LZ4 block: a valid encoding that is larger than its input.</summary>
    internal static byte[] Lz4LiteralBlock(byte[] data)
    {
        using var stream = new MemoryStream();

        var nibble = Math.Min(15, data.Length);
        stream.WriteByte((byte)(nibble << 4));

        if (nibble == 15)
        {
            var remaining = data.Length - 15;
            while (true)
            {
                var extra = Math.Min(255, remaining);
                stream.WriteByte((byte)extra);
                remaining -= extra;
                if (extra < 255)
                {
                    break;
                }
            }
        }

        stream.Write(data, 0, data.Length);
        return stream.ToArray();
    }

    internal static void WriteU32(byte[] bytes, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    internal static void WriteU64(byte[] bytes, int offset, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset), value);
    }

    internal static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "panopticon-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static ulong AlignUp(ulong value, ulong alignment)
    {
        return (value + alignment - 1) / alignment * alignment;
    }
}
