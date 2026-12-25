using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Panopticon.Tests.Data.WarBuilder;

internal static class SyntheticWarBuilderBigBuilder
{
    internal sealed record Entry(
        string Path,
        byte[] Content,
        string Tag = "",
        byte[]? Compressed = null,
        uint? DeclaredLength = null,
        ulong FirstReserved = 0,
        uint SecondReserved = 0,
        ushort EntryFlags = 0,
        uint? OffsetOverride = null,
        uint? CompressedLengthOverride = null);

    internal sealed record BuildResult(byte[] Bytes, int FirstOffsetField, int FirstPayloadOffset, int FirstCompressedLengthField);

    internal sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "panopticon-war-builder-" + Guid.NewGuid().ToString("N"));

        public TempDirectory()
        {
            Directory.CreateDirectory(Path);
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    public static string Build(string path, string entryName, byte[] content)
    {
        var fixture = BuildBytes(new Entry(entryName, content));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, fixture.Bytes);
        return path;
    }

    public static BuildResult BuildBytes(
        params Entry[] entries)
    {
        return BuildBytes(entries, "WAR-BUILDER", 11, 1);
    }

    public static BuildResult BuildBytes(
        Entry[] entries,
        string magic,
        uint headerLength,
        byte marker,
        uint headerFlags = 0,
        uint? duplicateEntryCount = null,
        ushort sentinel = 0xffff,
        byte trailingMarker = 0,
        uint? magicCharacterCount = null)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.Unicode, leaveOpen: true);
        writer.Write(headerLength);
        writer.Write(marker);
        writer.Write(magicCharacterCount ?? (uint)magic.Length);
        writer.Write(Encoding.Unicode.GetBytes(magic));
        writer.Write(headerFlags);
        writer.Write((uint)entries.Length);
        writer.Write(duplicateEntryCount ?? (uint)entries.Length);
        writer.Write(sentinel);
        writer.Write(trailingMarker);
        var rows = new List<(Entry Entry, int OffsetField, byte[] Compressed)>();
        foreach (var entry in entries)
        {
            WriteString(writer, entry.Path);
            writer.Write(entry.FirstReserved);
            var offsetField = checked((int)output.Position);
            writer.Write(0u);
            writer.Write(entry.DeclaredLength ?? (uint)entry.Content.Length);
            writer.Write(entry.SecondReserved);
            writer.Write(0u);
            WriteString(writer, entry.Tag);
            writer.Write(entry.EntryFlags);
            rows.Add((entry, offsetField, entry.Compressed ?? Compress(entry.Content)));
        }

        var firstPayloadOffset = checked((int)output.Position);
        var firstCompressedLengthField = firstPayloadOffset;
        foreach (var row in rows)
        {
            var payloadOffset = checked((uint)output.Position);
            var compressed = row.Compressed;
            output.Position = row.OffsetField;
            writer.Write(row.Entry.OffsetOverride ?? payloadOffset);
            output.Position = output.Length;
            writer.Write(row.Entry.CompressedLengthOverride ?? (uint)compressed.Length);
            writer.Write(compressed);
        }

        var bytes = output.ToArray();
        return new BuildResult(
            bytes,
            rows.Count == 0 ? -1 : rows[0].OffsetField,
            firstPayloadOffset,
            firstCompressedLengthField);
    }

    public static byte[] Compress(byte[] content)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(content);
        }

        return compressed.ToArray();
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        writer.Write((uint)value.Length);
        writer.Write(Encoding.Unicode.GetBytes(value));
    }
}
