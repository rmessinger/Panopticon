#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Panopticon.Data.Map;

namespace Panopticon.Content.Importing.MapSources;

/// <summary>
/// Name-table trailer for a generated package's SidesList section. After the asset payload the trailer
/// holds the writer's AssetNameCollection table, a uint16 trailer version, a uint32 table byte length,
/// and the 8-byte ASCII magic. Older readers stop at the asset's declared size and ignore the trailer.
/// </summary>
internal static class RetainedSidesListNames
{
    internal const ushort TrailerVersion = 1;

    internal const int MaxEntries = 4096;

    private const int HeaderBytes = 6;

    private const int FooterBytes = 2 + 4 + MagicBytesLength;

    private const int MagicBytesLength = 8;

    private const string Magic = "SLNAMES1";

    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(Magic);

    /// <summary>Returns the asset payload length (header plus declared data size) and rejects a size that exceeds the bytes.</summary>
    public static int PayloadLength(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderBytes)
        {
            throw new InvalidDataException("The SidesList section is shorter than its asset header.");
        }

        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[2..]);
        var payloadEnd = (long)HeaderBytes + dataSize;

        if (payloadEnd > bytes.Length)
        {
            throw new InvalidDataException($"The SidesList data size {dataSize} exceeds the {bytes.Length - HeaderBytes} bytes present.");
        }

        return (int)payloadEnd;
    }

    /// <summary>Whether the bytes end with the trailer magic and carry room for a footer.</summary>
    public static bool HasTrailer(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= HeaderBytes + FooterBytes && bytes[^MagicBytesLength..].SequenceEqual(MagicBytes);

    /// <summary>The asset payload without any trailer.</summary>
    public static byte[] PayloadOf(byte[] bytes) => bytes[..PayloadLength(bytes)];

    /// <summary>Appends the name table of <paramref name="names"/> to a complete payload.</summary>
    public static byte[] Append(byte[] payload, AssetNameCollection names)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(names);

        using var table = new MemoryStream();

        using (var writer = new BinaryWriter(table, Encoding.UTF8, leaveOpen: true))
        {
            names.WriteTo(writer);
        }

        using var result = new MemoryStream();
        result.Write(payload);
        result.Write(table.ToArray());

        using (var footer = new BinaryWriter(result, Encoding.UTF8, leaveOpen: true))
        {
            footer.Write(TrailerVersion);
            footer.Write((uint)table.Length);
            footer.Write(MagicBytes);
        }

        return result.ToArray();
    }

    /// <summary>
    /// Reads the name table of a trailer-bearing section. Every structural violation throws InvalidDataException;
    /// nothing falls back to the positional reconstruction.
    /// </summary>
    public static AssetNameCollection Read(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var payloadLength = PayloadLength(bytes);

        if (payloadLength == bytes.Length)
        {
            throw new InvalidDataException("The SidesList section has no name-table trailer.");
        }

        if (!HasTrailer(bytes))
        {
            throw new InvalidDataException("The SidesList section has trailing bytes that are not a name-table trailer.");
        }

        var footerStart = bytes.Length - FooterBytes;
        var trailerVersion = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(footerStart));

        if (trailerVersion != TrailerVersion)
        {
            throw new InvalidDataException($"The SidesList name-table trailer version {trailerVersion} is not supported.");
        }

        var tableLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(footerStart + 2));
        var gap = footerStart - payloadLength;

        if (tableLength != gap)
        {
            throw new InvalidDataException($"The SidesList name table declares {tableLength} bytes where the section holds {gap}.");
        }

        var table = bytes.AsSpan(payloadLength, gap).ToArray();
        ValidateTable(table);

        using var stream = new MemoryStream(table);
        using var reader = new BinaryReader(stream);

        return AssetNameCollection.Parse(reader);
    }

    private static void ValidateTable(byte[] table)
    {
        using var stream = new MemoryStream(table);
        using var reader = new BinaryReader(stream);
        var seenNames = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            var count = reader.ReadUInt32();

            if (count > MaxEntries)
            {
                throw new InvalidDataException($"The SidesList name table declares {count} entries, above the {MaxEntries} limit.");
            }

            for (var expected = count; expected >= 1; expected--)
            {
                var name = reader.ReadString();
                var index = reader.ReadUInt32();

                if (index != expected)
                {
                    throw new InvalidDataException($"The SidesList name table entry {index} is out of sequence; expected index {expected}.");
                }

                if (!seenNames.Add(name))
                {
                    throw new InvalidDataException($"The SidesList name table repeats the name '{name}'.");
                }
            }
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException("The SidesList name table is truncated.", exception);
        }

        if (stream.Position != table.Length)
        {
            throw new InvalidDataException("The SidesList name table is not fully consumed by its entries.");
        }
    }
}
