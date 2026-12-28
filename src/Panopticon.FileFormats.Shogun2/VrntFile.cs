#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Reader for SHOGUN 2 <c>.unit_variant</c> files (VRNT), versions 0 and 2. A file lists categories
/// (slots), each with a contiguous run of mesh records. A choice names a VMPF part mesh without its
/// extension and a texture stem without its suffix; both are stored as UTF-16 with the file's own
/// separators and case. Categories with no mesh records are skipped. Layout: measured in
/// WI-C12c-02 (version 2: 24-byte header; version 0: 20-byte header; both use 528-byte category and
/// 1026-byte mesh records).
/// </summary>
public sealed class VrntFile
{
    private static readonly byte[] Magic = "VRNT"u8.ToArray();

    private const int Version0HeaderSize = 20;
    private const int Version2HeaderSize = 24;
    private const int CategoryRecordSize = 528;
    private const int MeshRecordSize = 1026;
    private const int FixedStringBytes = 512;
    private const int FixedStringUnits = FixedStringBytes / 2;

    private VrntFile(string path, int version, IReadOnlyList<VrntSlot> slots, IReadOnlyList<string> emptySlotNames)
    {
        Path = path;
        Version = version;
        Slots = slots;
        EmptySlotNames = emptySlotNames;
    }

    /// <summary>Path used in error messages.</summary>
    public string Path { get; }

    /// <summary>File version, 0 or 2.</summary>
    public int Version { get; }

    /// <summary>Non-empty categories in file order.</summary>
    public IReadOnlyList<VrntSlot> Slots { get; }

    /// <summary>Names of categories with zero choices, in file order. Unnamed empty categories are omitted.</summary>
    public IReadOnlyList<string> EmptySlotNames { get; }

    /// <summary>
    /// Reads the whole stream and parses it. Any malformed header, table, or string throws
    /// <see cref="InvalidDataException"/> naming <paramref name="path"/> and the byte offset.
    /// </summary>
    public static VrntFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var data = buffer.ToArray();

        if (data.Length < Magic.Length + sizeof(uint))
        {
            throw Fail(path, data.Length, $"file ends inside the magic and version ({data.Length} bytes)");
        }

        if (!data.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw Fail(path, 0, "bad magic, expected VRNT");
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        return version switch
        {
            2 => Parse(path, data, 2, Version2HeaderSize),
            0 => Parse(path, data, 0, Version0HeaderSize),
            _ => throw Fail(path, 4, $"unsupported version {version}, expected 0 or 2"),
        };
    }

    private static VrntFile Parse(string path, byte[] data, int version, int headerSize)
    {
        if (data.Length < headerSize)
        {
            throw Fail(path, data.Length, $"file ends inside the {headerSize}-byte header");
        }

        var categoryCount = (long)ReadUInt32(data, 8);
        var headerField = ReadUInt32(data, 12);
        if (headerField != headerSize)
        {
            throw Fail(path, 12, $"header field is {headerField}, expected {headerSize}");
        }

        var meshOffset = (long)ReadUInt32(data, 16);
        var expectedMeshOffset = headerSize + categoryCount * CategoryRecordSize;
        if (meshOffset != expectedMeshOffset)
        {
            throw Fail(path, 16, $"mesh table at {meshOffset}, expected {expectedMeshOffset} after {categoryCount} categories");
        }

        if (meshOffset > data.Length)
        {
            throw Fail(path, 16, $"mesh table at {meshOffset} starts past the end of the file ({data.Length} bytes)");
        }

        var meshBytes = data.Length - (long)meshOffset;
        if (meshBytes % MeshRecordSize != 0)
        {
            throw Fail(path, meshOffset, $"mesh table of {meshBytes} bytes is not a whole number of {MeshRecordSize}-byte records");
        }

        var meshCount = meshBytes / MeshRecordSize;
        var slots = new List<VrntSlot>();
        var emptySlotNames = new List<string>();
        var nextMesh = 0L;
        for (var c = 0L; c < categoryCount; c++)
        {
            var record = headerSize + c * CategoryRecordSize;
            var name = ReadFixedString(path, data, record);
            var choiceCount = (long)ReadUInt32(data, record + 520);
            var firstMesh = (long)ReadUInt32(data, record + 524);
            if (choiceCount == 0)
            {
                if (name.Length > 0)
                {
                    emptySlotNames.Add(name);
                }

                continue;
            }

            if (name.Length == 0)
            {
                throw Fail(path, record, $"category {c} has {choiceCount} choices and no name");
            }

            if (firstMesh != nextMesh)
            {
                throw Fail(path, record + 524, $"category '{name}' starts at mesh {firstMesh}, expected {nextMesh}");
            }

            if (firstMesh + choiceCount > meshCount)
            {
                throw Fail(path, record + 520, $"category '{name}' ends past mesh {meshCount}");
            }

            var choices = new List<VrntChoice>((int)choiceCount);
            for (var m = firstMesh; m < firstMesh + choiceCount; m++)
            {
                var mesh = meshOffset + m * MeshRecordSize;
                choices.Add(new VrntChoice(
                    ReadFixedString(path, data, mesh),
                    ReadFixedString(path, data, mesh + FixedStringBytes)));
            }

            slots.Add(new VrntSlot(name, choices));
            nextMesh += choiceCount;
        }

        if (nextMesh != meshCount)
        {
            throw Fail(path, meshOffset, $"categories reference {nextMesh} meshes but the table holds {meshCount}");
        }

        return new VrntFile(path, version, slots, emptySlotNames);
    }

    /// <summary>
    /// NUL-terminated UTF-16LE string in a fixed 512-byte field. Bytes after the terminator must be zero.
    /// </summary>
    private static string ReadFixedString(string path, byte[] data, long offset)
    {
        var units = (int)offset;
        var end = -1;
        for (var i = 0; i < FixedStringUnits; i++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(units + i * 2)) == 0)
            {
                end = i;
                break;
            }
        }

        if (end < 0)
        {
            throw Fail(path, offset, "string field has no NUL terminator");
        }

        for (var i = end; i < FixedStringUnits; i++)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(units + i * 2)) != 0)
            {
                throw Fail(path, offset + i * 2, "non-zero padding after the string terminator");
            }
        }

        return Encoding.Unicode.GetString(data, units, end * 2);
    }

    private static uint ReadUInt32(byte[] data, long offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)offset));
    }

    private static InvalidDataException Fail(string path, long offset, string reason)
    {
        return new InvalidDataException($"VRNT '{path}' at offset {offset}: {reason}.");
    }
}

/// <summary>One part choice: mesh path (no extension) and texture stem (no suffix), as stored.</summary>
public sealed record VrntChoice(string MeshPath, string TextureStem);

/// <summary>A named category with one or more choices, in file order.</summary>
public sealed record VrntSlot(string Name, IReadOnlyList<VrntChoice> Choices);
