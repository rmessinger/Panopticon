#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Reader for WARSCAPE texture atlas index files (version 1). Each record names a source texture, the atlas
/// rectangle it was packed into, and its source size. Rendering does not use this reader.
/// </summary>
/// <remarks>
/// Layout: u32 version (1), u32 0, u32 record count, then records of 1048 bytes: source stem and source file
/// (512-byte UTF-16LE fields, NUL terminated, zero padded; the literal <c>BlankTexture</c> file means none), then
/// six f32: atlas u, v, width, height as fractions, and source pixel width and height.
/// </remarks>
public sealed class WarscapeAtlasFile
{
    private const uint SupportedVersion = 1;
    private const int HeaderSize = 12;
    private const int FieldBytes = 512;
    private const int RecordSize = 2 * FieldBytes + 6 * sizeof(float);
    private const string BlankTexture = "BlankTexture";

    private WarscapeAtlasFile(string path, IReadOnlyList<WarscapeAtlasEntry> entries)
    {
        Path = path;
        Entries = entries;
    }

    public string Path { get; }

    public IReadOnlyList<WarscapeAtlasEntry> Entries { get; }

    public static WarscapeAtlasFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var data = buffer.ToArray();
        if (data.Length < HeaderSize)
        {
            throw Fail(path, data.Length, $"file ends inside the {HeaderSize}-byte header");
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0));
        if (version != SupportedVersion)
        {
            throw Fail(path, 0, $"version is {version}, expected {SupportedVersion}");
        }

        var reserved = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if (reserved != 0)
        {
            throw Fail(path, 4, $"reserved field is {reserved}, expected 0");
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        var expectedLength = HeaderSize + (long)count * RecordSize;
        if (data.Length < expectedLength)
        {
            throw Fail(path, data.Length, $"file ends inside record table: {count} records need {expectedLength} bytes");
        }

        if (data.Length > expectedLength)
        {
            throw Fail(path, expectedLength, $"{data.Length - expectedLength} trailing bytes after {count} records");
        }

        var entries = new List<WarscapeAtlasEntry>((int)count);
        for (var i = 0; i < count; i++)
        {
            var offset = HeaderSize + i * RecordSize;
            var stem = ReadField(path, data, offset);
            var file = ReadField(path, data, offset + FieldBytes);
            var numbers = offset + 2 * FieldBytes;
            entries.Add(new WarscapeAtlasEntry(
                stem,
                file == BlankTexture ? null : file,
                ReadFloat(data, numbers),
                ReadFloat(data, numbers + 4),
                ReadFloat(data, numbers + 8),
                ReadFloat(data, numbers + 12),
                ReadFloat(data, numbers + 16),
                ReadFloat(data, numbers + 20)));
        }

        return new WarscapeAtlasFile(path, entries);
    }

    /// <summary>NUL-terminated UTF-16LE in a fixed field; bytes after the terminator must be zero.</summary>
    private static string ReadField(string path, byte[] data, int offset)
    {
        var units = FieldBytes / 2;
        var end = -1;
        for (var i = 0; i < units; i++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 2 * i)) == 0)
            {
                end = i;
                break;
            }
        }

        if (end < 0)
        {
            throw Fail(path, offset, "string field has no NUL terminator");
        }

        for (var i = end; i < units; i++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 2 * i)) != 0)
            {
                throw Fail(path, offset + 2 * i, "non-zero padding after the string terminator");
            }
        }

        return Encoding.Unicode.GetString(data, offset, end * 2);
    }

    private static float ReadFloat(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(offset));
    }

    private static InvalidDataException Fail(string path, long offset, string reason)
    {
        return new InvalidDataException($"Warscape atlas '{path}' at offset {offset}: {reason}.");
    }
}

/// <summary>
/// One atlas record. <see cref="SourceFile"/> is null for the <c>BlankTexture</c> placeholder. The rectangle fields
/// are fractions of the atlas; the source size is in pixels.
/// </summary>
public sealed record WarscapeAtlasEntry(
    string SourceStem,
    string? SourceFile,
    float U,
    float V,
    float Width,
    float Height,
    float SourcePixelWidth,
    float SourcePixelHeight);
