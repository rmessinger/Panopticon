using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Read access to SHOGUN 2 PFHs and THREE KINGDOMS PFH5 packs. The pack does not take ownership
/// of the stream it reads from; the caller keeps the stream open for as long as entries are opened.
/// </summary>
public sealed class PackFile
{
    private const int MagicSize = 4;
    private const int PfhsHeaderSize = 32;
    private const int Pfh5HeaderSize = 28;
    private const uint FlagStoredSize = 0x20;
    private const uint FlagTimestamp = 0x40;
    private const uint BaseTypeMask = 0x0F;
    private const uint SupportedTypeMask = BaseTypeMask | FlagStoredSize | FlagTimestamp;
    private const uint MaxBaseType = 4;
    private const ulong DataAlignment = 16;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly object _lockObject = new object();
    private readonly Stream _stream;
    private readonly List<PackEntry> _entries = new List<PackEntry>();

    private PackFile(
        Stream stream,
        string path,
        PackVariant variant,
        uint typeWord,
        ulong timestamp,
        IReadOnlyList<string> references,
        ulong indexEnd,
        ulong fileLength)
    {
        _stream = stream;
        Path = path;
        Variant = variant;
        TypeWord = typeWord;
        BaseType = (PackType)(typeWord & BaseTypeMask);
        Timestamp = timestamp;
        References = references;
        IndexEnd = indexEnd;
        FileLength = fileLength;
    }

    public string Path { get; }

    public PackVariant Variant { get; }

    public PackType BaseType { get; }

    /// <summary>The raw header type word: base type in the low nibble, flags above it.</summary>
    public uint TypeWord { get; }

    public bool HasStoredSizes => (TypeWord & FlagStoredSize) != 0;

    public bool HasEntryTimestamps => (TypeWord & FlagTimestamp) != 0;

    public ulong Timestamp { get; }

    public IReadOnlyList<string> References { get; }

    /// <summary>Byte offset where the reference and file indices end.</summary>
    public ulong IndexEnd { get; }

    public ulong FileLength { get; }

    public IReadOnlyList<PackEntry> Entries => _entries;

    internal object LockObject => _lockObject;

    internal Stream Stream => _stream;

    /// <summary>
    /// Parses the pack header and indices and validates every entry against the stream length.
    /// The stream is read but not disposed, and must stay open while entries are opened.
    /// </summary>
    public static PackFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("Pack stream must be readable and seekable.", nameof(stream));
        }

        var fileLength = (ulong)stream.Length;
        if (fileLength < MagicSize)
        {
            throw new InvalidDataException($"Pack '{path}' is {fileLength} bytes; it is too short to hold a magic at offset 0.");
        }

        var magic = ReadRange(stream, 0, MagicSize);
        if (!PackVariantMagic.TryIdentify(magic, out var variant))
        {
            throw new InvalidDataException($"Pack '{path}' has unknown magic {Convert.ToHexString(magic)} at offset 0.");
        }

        return variant switch
        {
            PackVariant.Pfhs => ReadPfhs(stream, path, fileLength),
            PackVariant.Pfh5 => ReadPfh5(stream, path, fileLength),
            _ => throw new NotSupportedException($"Pack '{path}' uses variant {variant} at offset 0, which is not implemented."),
        };
    }

    private static PackFile ReadPfh5(Stream stream, string path, ulong fileLength)
    {
        if (fileLength < Pfh5HeaderSize)
        {
            throw new InvalidDataException($"Pack '{path}' is {fileLength} bytes; the PFH5 header needs {Pfh5HeaderSize} bytes at offset 0.");
        }

        var header = ReadRange(stream, 0, Pfh5HeaderSize);
        var typeWord = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        var referenceCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        var referenceSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        var fileCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        var indexSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
        var timestamp = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24));

        if ((typeWord & 0x80) != 0 || (typeWord & 0x10) != 0)
        {
            throw new NotSupportedException($"Pack '{path}' uses unsupported encrypted PFH5 flags 0x{typeWord & 0x90:X2} at offset 4.");
        }

        if ((typeWord & ~(BaseTypeMask | FlagTimestamp)) != 0)
        {
            throw new NotSupportedException($"Pack '{path}' has unsupported PFH5 type flags 0x{typeWord:X8} at offset 4.");
        }

        var baseType = typeWord & BaseTypeMask;
        if (baseType > MaxBaseType)
        {
            throw new InvalidDataException($"Pack '{path}' has unknown PFH5 base type {baseType} at offset 4.");
        }

        ulong indexRegionSize;
        ulong indexEnd;
        try
        {
            indexRegionSize = checked((ulong)referenceSize + indexSize);
            indexEnd = checked((ulong)Pfh5HeaderSize + indexRegionSize);
        }
        catch (OverflowException exception)
        {
            throw new InvalidDataException($"Pack '{path}' PFH5 index size overflows 64-bit offsets at header offset 12.", exception);
        }

        if (indexEnd > fileLength || indexRegionSize > int.MaxValue)
        {
            throw new InvalidDataException($"Pack '{path}' PFH5 reference and file indices end at offset {indexEnd}, outside the {fileLength}-byte file or supported index size.");
        }

        var index = ReadRange(stream, Pfh5HeaderSize, (int)indexRegionSize);
        var references = ParsePfh5References(index.AsSpan(0, (int)referenceSize), referenceCount, path);
        var pack = new PackFile(stream, path, PackVariant.Pfh5, typeWord, timestamp, references, indexEnd, fileLength);
        ParsePfh5FileIndex(pack, index.AsSpan((int)referenceSize), fileCount, (ulong)Pfh5HeaderSize + referenceSize);
        return pack;
    }

    private static IReadOnlyList<string> ParsePfh5References(ReadOnlySpan<byte> region, uint count, string path)
    {
        var references = new List<string>();
        var position = 0;
        for (var i = 0u; i < count; i++)
        {
            if (position >= region.Length)
            {
                throw new InvalidDataException($"Pack '{path}' PFH5 reference {i} is truncated at offset {Pfh5HeaderSize + position}.");
            }

            var terminator = region[position..].IndexOf((byte)0);
            if (terminator < 0)
            {
                throw new InvalidDataException($"Pack '{path}' PFH5 reference {i} is not NUL-terminated at offset {Pfh5HeaderSize + position}.");
            }

            references.Add(DecodeUtf8(region.Slice(position, terminator), path, (ulong)Pfh5HeaderSize + (ulong)position));
            position += terminator + 1;
        }

        if (position != region.Length)
        {
            throw new InvalidDataException($"Pack '{path}' PFH5 reference index has {region.Length - position} unused bytes at offset {Pfh5HeaderSize + position}.");
        }

        return references;
    }

    private static void ParsePfh5FileIndex(PackFile pack, ReadOnlySpan<byte> index, uint fileCount, ulong baseOffset)
    {
        if (fileCount > int.MaxValue)
        {
            throw new InvalidDataException($"Pack '{pack.Path}' PFH5 file count {fileCount} exceeds the supported entry count.");
        }

        var position = 0;
        var dataOffset = pack.IndexEnd;
        for (var i = 0u; i < fileCount; i++)
        {
            var recordOffset = baseOffset + (ulong)position;
            var fixedSize = pack.HasEntryTimestamps ? 9 : 5;
            if (index.Length - position < fixedSize + 1)
            {
                throw new InvalidDataException($"Pack '{pack.Path}' PFH5 entry {i} is truncated at index offset {recordOffset}.");
            }

            var size = BinaryPrimitives.ReadUInt32LittleEndian(index.Slice(position, 4));
            position += 4;
            ulong? entryTimestamp = null;
            if (pack.HasEntryTimestamps)
            {
                entryTimestamp = BinaryPrimitives.ReadUInt32LittleEndian(index.Slice(position, 4));
                position += 4;
            }

            var compression = index[position++];
            var terminator = index[position..].IndexOf((byte)0);
            if (terminator < 0)
            {
                throw new InvalidDataException($"Pack '{pack.Path}' PFH5 entry {i} has an unterminated path at index offset {baseOffset + (ulong)position}.");
            }

            var entryPath = DecodeUtf8(index.Slice(position, terminator), pack.Path, baseOffset + (ulong)position);
            position += terminator + 1;
            if (compression != 0)
            {
                throw new NotSupportedException($"Pack '{pack.Path}' entry {i} '{entryPath}' uses unsupported compression flag {compression} at offset {recordOffset}.");
            }

            ValidateSequentialEntry(pack, i, entryPath, recordOffset, dataOffset, size);
            pack._entries.Add(new PackEntry(pack, (int)i, entryPath, dataOffset, size, size, entryTimestamp, false));
            try
            {
                dataOffset = checked(dataOffset + size);
            }
            catch (OverflowException exception)
            {
                throw new InvalidDataException($"Pack '{pack.Path}' entry {i} '{entryPath}' payload end overflows 64-bit offsets from offset {dataOffset}.", exception);
            }
        }

        if (position != index.Length)
        {
            throw new InvalidDataException($"Pack '{pack.Path}' PFH5 file index has {index.Length - position} unused bytes at offset {baseOffset + (ulong)position}.");
        }

        if (dataOffset != pack.FileLength)
        {
            throw new InvalidDataException($"Pack '{pack.Path}' PFH5 payloads end at offset {dataOffset}, not at end of file {pack.FileLength}.");
        }
    }

    private static void ValidateSequentialEntry(PackFile pack, uint index, string entryPath, ulong recordOffset, ulong dataOffset, uint size)
    {
        if (entryPath.Split('\\', '/').Any(string.IsNullOrEmpty))
        {
            throw new InvalidDataException($"Pack '{pack.Path}' entry {index} at offset {recordOffset} has an empty path segment in '{entryPath}'.");
        }

        if (dataOffset > pack.FileLength || size > pack.FileLength - dataOffset)
        {
            throw new InvalidDataException($"Pack '{pack.Path}' entry {index} '{entryPath}' stored range [{dataOffset}, {dataOffset + size}) exceeds the {pack.FileLength}-byte file.");
        }
    }

    private static PackFile ReadPfhs(Stream stream, string path, ulong fileLength)
    {
        if (fileLength < PfhsHeaderSize)
        {
            throw new InvalidDataException(
                $"Pack '{path}' is {fileLength} bytes; the PFHs header needs {PfhsHeaderSize} bytes at offset 0.");
        }

        var header = ReadRange(stream, 0, PfhsHeaderSize);
        var typeWord = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        var referenceCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        var referenceSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        var fileCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        var indexSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
        var timestamp = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(24));

        if ((typeWord & ~SupportedTypeMask) != 0)
        {
            throw new NotSupportedException($"Pack '{path}' has unsupported type flags 0x{typeWord:X8} at offset 4.");
        }

        var baseType = typeWord & BaseTypeMask;
        if (baseType > MaxBaseType)
        {
            throw new InvalidDataException($"Pack '{path}' has unknown base type {baseType} at offset 4.");
        }

        var indexRegionSize = (ulong)referenceSize + indexSize;
        var indexEnd = PfhsHeaderSize + indexRegionSize;
        if (indexEnd > fileLength)
        {
            throw new InvalidDataException(
                $"Pack '{path}' reference and file indices end at offset {indexEnd}, past the {fileLength}-byte file.");
        }

        if (indexRegionSize > int.MaxValue)
        {
            throw new InvalidDataException($"Pack '{path}' index of {indexRegionSize} bytes exceeds the supported size.");
        }

        var index = ReadRange(stream, PfhsHeaderSize, (int)indexRegionSize);
        var references = ParseReferences(index.AsSpan(0, (int)referenceSize), referenceCount, path);

        var pack = new PackFile(
            stream,
            path,
            PackVariant.Pfhs,
            typeWord,
            timestamp,
            references,
            indexEnd,
            fileLength);

        ParseFileIndex(pack, index.AsSpan((int)referenceSize), fileCount, PfhsHeaderSize + (ulong)referenceSize);

        if (pack._entries.Count > 0)
        {
            var finalEntry = pack._entries.MaxBy(entry => entry.Offset)!;
            var finalEnd = finalEntry.Offset + finalEntry.StoredSize;
            if (finalEnd != fileLength)
            {
                throw new InvalidDataException(
                    $"Pack '{path}' final entry {finalEntry.Index} '{finalEntry.Path}' ends at offset {finalEnd}, not at end of file {fileLength}.");
            }
        }

        return pack;
    }

    private static IReadOnlyList<string> ParseReferences(ReadOnlySpan<byte> region, uint count, string path)
    {
        var references = new List<string>();
        var position = 0;
        for (var i = 0u; i < count; i++)
        {
            var terminator = region.Slice(position).IndexOf((byte)0);
            if (terminator < 0)
            {
                throw new InvalidDataException(
                    $"Pack '{path}' pack reference {i} at offset {PfhsHeaderSize + position} is not NUL-terminated within the {region.Length}-byte reference index.");
            }

            references.Add(DecodeUtf8(region.Slice(position, terminator), path, PfhsHeaderSize + (ulong)position));
            position += terminator + 1;
        }

        if (position != region.Length)
        {
            throw new InvalidDataException(
                $"Pack '{path}' reference index is {region.Length} bytes but {count} references consume {position} bytes at offset {PfhsHeaderSize}.");
        }

        return references;
    }

    private static void ParseFileIndex(PackFile pack, ReadOnlySpan<byte> index, uint fileCount, ulong baseOffset)
    {
        var fixedSize = 8 + 4 + (pack.HasStoredSizes ? 4 : 0) + (pack.HasEntryTimestamps ? 8 : 0);
        var position = 0;
        for (var i = 0u; i < fileCount; i++)
        {
            var recordOffset = baseOffset + (ulong)position;
            if (index.Length - position < fixedSize + 1)
            {
                throw new InvalidDataException(
                    $"Pack '{pack.Path}' entry {i} at offset {recordOffset} is truncated before the end of the file index.");
            }

            var dataOffset = BinaryPrimitives.ReadUInt64LittleEndian(index.Slice(position, 8));
            position += 8;

            var uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(index.Slice(position, 4));
            position += 4;

            var storedSize = uncompressedSize;
            if (pack.HasStoredSizes)
            {
                storedSize = BinaryPrimitives.ReadUInt32LittleEndian(index.Slice(position, 4));
                position += 4;
            }

            ulong? timestamp = null;
            if (pack.HasEntryTimestamps)
            {
                timestamp = BinaryPrimitives.ReadUInt64LittleEndian(index.Slice(position, 8));
                position += 8;
            }

            var terminator = index.Slice(position).IndexOf((byte)0);
            if (terminator < 0)
            {
                throw new InvalidDataException(
                    $"Pack '{pack.Path}' entry {i} at offset {recordOffset} has a path that is not NUL-terminated before the end of the file index.");
            }

            var entryPath = DecodeUtf8(index.Slice(position, terminator), pack.Path, baseOffset + (ulong)position);
            position += terminator + 1;

            ValidateEntry(pack, i, entryPath, recordOffset, dataOffset, storedSize);

            var isCompressed = pack.HasStoredSizes && storedSize != uncompressedSize;
            pack._entries.Add(new PackEntry(
                pack,
                (int)i,
                entryPath,
                dataOffset,
                uncompressedSize,
                storedSize,
                timestamp,
                isCompressed));
        }

        if (position != index.Length)
        {
            throw new InvalidDataException(
                $"Pack '{pack.Path}' file index is {index.Length} bytes but {fileCount} entries consume {position} bytes; the index ends at offset {baseOffset + (ulong)index.Length}.");
        }
    }

    private static void ValidateEntry(PackFile pack, uint index, string entryPath, ulong recordOffset, ulong dataOffset, uint storedSize)
    {
        if (entryPath.Split('\\', '/').Any(string.IsNullOrEmpty))
        {
            throw new InvalidDataException(
                $"Pack '{pack.Path}' entry {index} at offset {recordOffset} has an empty path segment in '{entryPath}'.");
        }

        if (dataOffset < pack.IndexEnd)
        {
            throw new InvalidDataException(
                $"Pack '{pack.Path}' entry {index} '{entryPath}' data offset {dataOffset} lies inside the index ending at {pack.IndexEnd}.");
        }

        if (dataOffset % DataAlignment != 0)
        {
            throw new InvalidDataException(
                $"Pack '{pack.Path}' entry {index} '{entryPath}' data offset {dataOffset} is not {DataAlignment}-byte aligned.");
        }

        if (dataOffset > pack.FileLength || storedSize > pack.FileLength - dataOffset)
        {
            throw new InvalidDataException(
                $"Pack '{pack.Path}' entry {index} '{entryPath}' stored range [{dataOffset}, {dataOffset + storedSize}) exceeds the {pack.FileLength}-byte file.");
        }
    }

    private static string DecodeUtf8(ReadOnlySpan<byte> bytes, string path, ulong offset)
    {
        try
        {
            var value = StrictUtf8.GetString(bytes);
            if (value.Length == 0)
            {
                throw new InvalidDataException($"Pack '{path}' has an empty name at offset {offset}.");
            }

            return value;
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"Pack '{path}' has invalid UTF-8 at offset {offset}.", exception);
        }
    }

    private static byte[] ReadRange(Stream stream, long offset, int count)
    {
        var buffer = new byte[count];
        stream.Seek(offset, SeekOrigin.Begin);
        stream.ReadExactly(buffer, 0, count);
        return buffer;
    }
}
