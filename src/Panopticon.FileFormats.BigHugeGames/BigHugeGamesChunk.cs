using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Panopticon.FileFormats.BigHugeGames;

/// <summary>
/// One bounded, non-required chunk skipped during a strict read. Skipped
/// chunks are reported, never silently dropped, so a census can classify the
/// result as imported with diagnostics.
/// </summary>
public readonly record struct BigHugeGamesDiagnostic(
    int ChunkId,
    long ChunkOffset,
    long ChunkSize,
    string ChunkPath,
    string Reason,
    string Message);

/// <summary>
/// Identity of the chunk currently being resolved: id, absolute position in
/// the file, and the root-relative path such as <c>/0/1[2]/6[0]</c>. Passed
/// to the payload resolver so classified exceptions carry chunk context.
/// </summary>
public readonly record struct BigHugeGamesChunkContext(
    ushort Id,
    int Offset,
    int Size,
    string ChunkPath,
    string? FilePath)
{
    public BigHugeGamesMalformedException Malformed(string reason, string message)
        => new(reason, message, FilePath, Id, Offset, Size, ChunkPath);

    public BigHugeGamesUnsupportedException Unsupported(string reason, string message)
        => new(reason, message, FilePath, Id, Offset, Size, ChunkPath);
}

/// <summary>
/// Resolves the byte length a chunk's payload occupies before its first
/// child. Returns the length (0 for container chunks whose extent is only a
/// header plus children), or -1 to skip the whole chunk as an unknown,
/// non-required extent. Throws a <see cref="BigHugeGamesChunkException"/>
/// subclass to classify malformed or unsupported known chunks.
/// </summary>
public delegate int BigHugeGamesPayloadLengthResolver(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context);

/// <summary>Base of the classified read failures of the container.</summary>
public abstract class BigHugeGamesChunkException : Exception
{
    protected BigHugeGamesChunkException(
        string reason,
        string message,
        string? filePath,
        int chunkId,
        long chunkOffset,
        long chunkSize,
        string chunkPath,
        Exception? innerException)
        : base(BuildMessage(reason, message, filePath, chunkId, chunkOffset, chunkSize, chunkPath), innerException)
    {
        Reason = reason;
        FilePath = filePath;
        ChunkId = chunkId;
        ChunkOffset = chunkOffset;
        ChunkSize = chunkSize;
        ChunkPath = chunkPath;
    }

    /// <summary>Stable snake_case classifier, for example <c>coverage_mismatch</c>.</summary>
    public string Reason { get; }

    /// <summary>Path of the file being read, when known.</summary>
    public string? FilePath { get; }

    /// <summary>Chunk id, or -1 before a header could be read.</summary>
    public int ChunkId { get; }

    /// <summary>Absolute byte offset of the chunk header.</summary>
    public long ChunkOffset { get; }

    /// <summary>Recorded chunk size including the 8-byte header.</summary>
    public long ChunkSize { get; }

    /// <summary>Root-relative chunk path such as <c>/0/1[2]</c>.</summary>
    public string ChunkPath { get; }

    private static string BuildMessage(
        string reason,
        string message,
        string? filePath,
        int chunkId,
        long chunkOffset,
        long chunkSize,
        string chunkPath)
        => $"{reason}: {message} (chunk {chunkPath} id {chunkId} offset {chunkOffset} size {chunkSize}, file {filePath ?? "<unknown>"})";
}

/// <summary>A malformed, inconsistent, or unvalidated container. Census outcome Failed.</summary>
public sealed class BigHugeGamesMalformedException : BigHugeGamesChunkException
{
    public BigHugeGamesMalformedException(
        string reason,
        string message,
        string? filePath = null,
        int chunkId = -1,
        long chunkOffset = -1,
        long chunkSize = -1,
        string chunkPath = "/",
        Exception? innerException = null)
        : base(reason, message, filePath, chunkId, chunkOffset, chunkSize, chunkPath, innerException)
    {
    }
}

/// <summary>A recognised file whose required semantics are not implemented. Census outcome Unsupported.</summary>
public sealed class BigHugeGamesUnsupportedException : BigHugeGamesChunkException
{
    public BigHugeGamesUnsupportedException(
        string reason,
        string message,
        string? filePath = null,
        int chunkId = -1,
        long chunkOffset = -1,
        long chunkSize = -1,
        string chunkPath = "/",
        Exception? innerException = null)
        : base(reason, message, filePath, chunkId, chunkOffset, chunkSize, chunkPath, innerException)
    {
    }
}

/// <summary>
/// One node of a Big Huge Games chunk tree. The header is 8 bytes: u32 size
/// including the header, u16 id, u16 declared child count, all little
/// endian. Child extents follow the payload and must cover the rest of the
/// parent extent exactly.
/// </summary>
public sealed class BigHugeGamesChunk
{
    public const int HeaderSize = 8;

    /// <summary>Nesting bound; real trees are far shallower and deeper counts indicate corruption.</summary>
    private const int MaxDepth = 1024;

    private BigHugeGamesChunk(
        ushort id,
        int offset,
        int size,
        int declaredChildCount,
        string chunkPath,
        bool skipped,
        List<BigHugeGamesChunk> children)
    {
        Id = id;
        Offset = offset;
        Size = size;
        DeclaredChildCount = declaredChildCount;
        ChunkPath = chunkPath;
        Skipped = skipped;
        _children = children;
    }

    private readonly List<BigHugeGamesChunk> _children;

    public ushort Id { get; }

    /// <summary>Absolute byte offset of the header in the file.</summary>
    public int Offset { get; }

    /// <summary>Recorded size including <see cref="HeaderSize"/>.</summary>
    public int Size { get; }

    /// <summary>Child count as recorded in the header. Skipped chunks keep the declared count.</summary>
    public int DeclaredChildCount { get; }

    /// <summary>Root-relative path such as <c>/0/1[2]</c>.</summary>
    public string ChunkPath { get; }

    /// <summary>
    /// True when the payload resolver rejected the id: the extent bounded by
    /// <see cref="Size"/> is skipped as a block, so <see cref="Children"/>
    /// is empty even when children are declared.
    /// </summary>
    public bool Skipped { get; }

    /// <summary>Interpreted child chunks in declared order; empty for skipped chunks.</summary>
    public IReadOnlyList<BigHugeGamesChunk> Children => _children;

    /// <summary>Absolute byte offset one past the chunk extent.</summary>
    public int End => Offset + Size;

    internal BigHugeGamesChunkContext Context(string? filePath)
        => new(Id, Offset, Size, ChunkPath, filePath);

    /// <summary>
    /// Reads one strict chunk tree covering every byte of <paramref name="data"/>.
    /// A coverage mismatch, a child extent beyond its parent, an unreadable
    /// header, or an out-of-range resolver result throws
    /// <see cref="BigHugeGamesMalformedException"/> with the chunk context.
    /// Skipped chunks are recorded in <paramref name="diagnostics"/> with id,
    /// path, and size.
    /// </summary>
    public static BigHugeGamesChunk ReadTree(
        ReadOnlySpan<byte> data,
        BigHugeGamesPayloadLengthResolver payloadLength,
        string? filePath,
        List<BigHugeGamesDiagnostic>? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(payloadLength);

        var root = ReadChunk(data, 0, data.Length, "/", childIndex: null, filePath, payloadLength, diagnostics, depth: 1);
        if (root.Size != data.Length)
        {
            throw new BigHugeGamesMalformedException(
                "coverage_mismatch",
                $"Root chunk size {root.Size} does not cover the {data.Length}-byte file.",
                filePath,
                root.Id,
                root.Offset,
                root.Size,
                root.ChunkPath);
        }

        return root;
    }

    private static BigHugeGamesChunk ReadChunk(
        ReadOnlySpan<byte> data,
        int offset,
        int end,
        string pathPrefix,
        int? childIndex,
        string? filePath,
        BigHugeGamesPayloadLengthResolver payloadLength,
        List<BigHugeGamesDiagnostic>? diagnostics,
        int depth)
    {
        if (depth > MaxDepth)
        {
            throw new BigHugeGamesMalformedException(
                "chunk_depth_exceeded",
                $"Chunk nesting exceeds the {MaxDepth}-level bound.",
                filePath,
                -1,
                offset,
                -1,
                pathPrefix);
        }

        if (offset + HeaderSize > end)
        {
            throw new BigHugeGamesMalformedException(
                "truncated_header",
                $"Chunk header at {offset} overruns the enclosing extent ending at {end}.",
                filePath,
                -1,
                offset,
                -1,
                pathPrefix);
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 4)..]);
        ushort declaredChildCount = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 6)..]);
        string path = childIndex is null
            ? $"{pathPrefix}{id}"
            : $"{pathPrefix}{id}[{childIndex.Value}]";

        if (size < HeaderSize)
        {
            throw new BigHugeGamesMalformedException(
                "chunk_size_invalid",
                $"Chunk size {size} is smaller than the {HeaderSize}-byte header.",
                filePath,
                id,
                offset,
                size,
                path);
        }

        long endLong = offset + (long)size;
        if (endLong > end)
        {
            throw new BigHugeGamesMalformedException(
                "coverage_mismatch",
                $"Chunk size {size} overruns the enclosing extent ending at {end}.",
                filePath,
                id,
                offset,
                size,
                path);
        }

        int chunkEnd = (int)endLong;
        var payload = data.Slice(offset + HeaderSize, (int)size - HeaderSize);
        var context = new BigHugeGamesChunkContext(id, offset, (int)size, path, filePath);
        int resolvedLength = payloadLength(payload, context);
        var children = new List<BigHugeGamesChunk>();

        if (resolvedLength < 0)
        {
            // Unknown bounded extent: skipped as a block, with or without
            // declared children, so the parent's coverage stays exact.
            diagnostics?.Add(new BigHugeGamesDiagnostic(
                id,
                offset,
                size,
                path,
                "unknown_chunk_skipped",
                $"Unknown chunk id {id} with declared size {size} and {declaredChildCount} declared children skipped."));
            return new BigHugeGamesChunk(id, offset, (int)size, declaredChildCount, path, skipped: true, children);
        }

        if (resolvedLength > payload.Length)
        {
            throw context.Malformed(
                "payload_length_invalid",
                $"Resolved payload length {resolvedLength} exceeds the {payload.Length}-byte chunk payload.");
        }

        if (declaredChildCount == 0 && resolvedLength != payload.Length)
        {
            throw context.Malformed(
                "coverage_mismatch",
                $"Chunk payload is {payload.Length} bytes but the resolved layout consumes {resolvedLength}; {payload.Length - resolvedLength} bytes are uncovered.");
        }

        int cursor = offset + HeaderSize + resolvedLength;
        for (int i = 0; i < declaredChildCount; i++)
        {
            var child = ReadChunk(data, cursor, chunkEnd, $"{path}/", i, filePath, payloadLength, diagnostics, depth + 1);
            children.Add(child);
            cursor = child.End;
        }

        if (declaredChildCount > 0 && cursor != chunkEnd)
        {
            throw context.Malformed(
                "coverage_mismatch",
                $"Children end at {cursor} but the chunk extent ends at {chunkEnd}; {chunkEnd - cursor} bytes are uncovered.");
        }

        return new BigHugeGamesChunk(id, offset, (int)size, declaredChildCount, path, skipped: false, children);
    }
}
