using System;
using System.IO;
using Panopticon.FileFormats.Lz4;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// One file record of a pack. Entries are raw when they are not compressed; a compressed entry
/// is a raw LZ4 block that decodes to <see cref="UncompressedSize"/> bytes.
/// </summary>
public sealed class PackEntry
{
    internal PackEntry(
        PackFile pack,
        int index,
        string path,
        ulong offset,
        uint uncompressedSize,
        uint storedSize,
        ulong? timestamp,
        bool isCompressed)
    {
        Pack = pack;
        Index = index;
        Path = path;
        Offset = offset;
        UncompressedSize = uncompressedSize;
        StoredSize = storedSize;
        Timestamp = timestamp;
        IsCompressed = isCompressed;
    }

    public PackFile Pack { get; }

    public int Index { get; }

    public string Path { get; }

    public ulong Offset { get; }

    public uint UncompressedSize { get; }

    public uint StoredSize { get; }

    public ulong? Timestamp { get; }

    public bool IsCompressed { get; }

    public override string ToString() => Path;

    /// <summary>
    /// Opens the entry. Raw entries return a bounded view of the pack; compressed entries decode
    /// once into a new buffer.
    /// </summary>
    public Stream Open()
    {
        return IsCompressed ? OpenCompressed() : new PackEntryStream(Pack, Offset, StoredSize);
    }

    private MemoryStream OpenCompressed()
    {
        var payload = new byte[StoredSize];
        lock (Pack.LockObject)
        {
            Pack.Stream.Seek((long)Offset, SeekOrigin.Begin);
            Pack.Stream.ReadExactly(payload, 0, payload.Length);
        }

        var destination = new byte[UncompressedSize];
        int written;
        try
        {
            written = Lz4BlockDecoder.Decode(payload, destination);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException(
                $"Pack '{Pack.Path}' entry {Index} '{Path}' at offset {Offset} failed to decode: {exception.Message}",
                exception);
        }

        if (written != destination.Length)
        {
            throw new InvalidDataException(
                $"Pack '{Pack.Path}' entry {Index} '{Path}' decoded to {written} bytes; the entry records {destination.Length}.");
        }

        return new MemoryStream(destination, writable: false);
    }
}
