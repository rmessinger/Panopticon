using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Builds PFH5 pack images in memory for install-free tests. Layout: 28-byte header, reference
/// index, file index, then payloads back to back with no padding, so the last payload ends at end
/// of file.
/// </summary>
internal static class Pfh5PackBuilder
{
    internal const int HeaderSize = 28;
    internal const int TypeOffset = 4;
    internal const int ReferenceCountOffset = 8;
    internal const int ReferenceSizeOffset = 12;
    internal const int FileCountOffset = 16;
    internal const int IndexSizeOffset = 20;
    internal const int TimestampOffset = 24;

    internal const uint FlagTimestamp = 0x40;
    internal const uint FlagEncryptedData = 0x10;
    internal const uint FlagEncryptedIndex = 0x80;

    internal readonly record struct Entry(string Path, byte[] Data, uint Timestamp = 0, byte Compression = 0);

    /// <summary>A file record whose declared size is not backed by data. Used for sparse large packs.</summary>
    internal readonly record struct IndexRecord(string Path, uint Size, uint Timestamp = 0, byte Compression = 0);

    internal static Entry Raw(string path, byte[] data)
    {
        return new Entry(path, data);
    }

    /// <summary>Header, reference index and file index: every byte before the first payload.</summary>
    internal static byte[] BuildHead(uint typeWord, IReadOnlyList<IndexRecord> records, IReadOnlyList<string>? references = null, uint timestamp = 0)
    {
        var referenceBytes = new List<byte>();
        foreach (var reference in references ?? Array.Empty<string>())
        {
            referenceBytes.AddRange(Encoding.UTF8.GetBytes(reference));
            referenceBytes.Add(0);
        }

        var hasTimestamp = (typeWord & FlagTimestamp) != 0;
        var index = new MemoryStream();
        using (var writer = new BinaryWriter(index, Encoding.UTF8, leaveOpen: true))
        {
            foreach (var record in records)
            {
                writer.Write(record.Size);
                if (hasTimestamp)
                {
                    writer.Write(record.Timestamp);
                }

                writer.Write(record.Compression);
                writer.Write(Encoding.UTF8.GetBytes(record.Path));
                writer.Write((byte)0);
            }
        }

        var indexBytes = index.ToArray();
        var header = new byte[HeaderSize];
        Encoding.ASCII.GetBytes("PFH5").CopyTo(header, 0);
        WriteU32(header, TypeOffset, typeWord);
        WriteU32(header, ReferenceCountOffset, (uint)(references?.Count ?? 0));
        WriteU32(header, ReferenceSizeOffset, (uint)referenceBytes.Count);
        WriteU32(header, FileCountOffset, (uint)records.Count);
        WriteU32(header, IndexSizeOffset, (uint)indexBytes.Length);
        WriteU32(header, TimestampOffset, timestamp);

        using var output = new MemoryStream();
        output.Write(header);
        output.Write(referenceBytes.ToArray());
        output.Write(indexBytes);
        return output.ToArray();
    }

    internal static byte[] Build(uint typeWord, IReadOnlyList<Entry> entries, IReadOnlyList<string>? references = null, uint timestamp = 0)
    {
        var records = entries
            .Select(entry => new IndexRecord(entry.Path, (uint)entry.Data.Length, entry.Timestamp, entry.Compression))
            .ToList();
        var head = BuildHead(typeWord, records, references, timestamp);

        using var output = new MemoryStream();
        output.Write(head);
        foreach (var entry in entries)
        {
            output.Write(entry.Data);
        }

        return output.ToArray();
    }

    internal static void WriteU32(byte[] bytes, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    internal static uint ReadU32(byte[] bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
    }
}
