using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Panopticon.FileFormats.BigHugeGames;

/// <summary>
/// One animation key as stored: 36 bytes of time, rotation, translation, and
/// the trailing rotation-x repeat. Values are raw; the duration reading of
/// <see cref="Time"/> is the census convention and is not a proven format fact.
/// </summary>
public sealed class BhaKey
{
    internal BhaKey(float time, Quaternion rotation, Vector3 translation, float duplicateRotationX)
    {
        Time = time;
        Rotation = rotation;
        Translation = translation;
        DuplicateRotationX = duplicateRotationX;
    }

    /// <summary>Raw f32 as stored, in seconds. Read as the key's own duration; absolute times were not excluded by the corpus probes.</summary>
    public float Time { get; }

    /// <summary>Rotation stored as x, y, z, w. Convention is unverified; exposed as stored.</summary>
    public Quaternion Rotation { get; }

    public Vector3 Translation { get; }

    /// <summary>Trailing f32 that repeats <see cref="Quaternion.X"/> in every measured file; not validated.</summary>
    public float DuplicateRotationX { get; }
}

/// <summary>
/// One bone track of the preorder walk of the chunk 8 tree. Identity is the
/// preorder <see cref="Index"/>, never a name; the preorder child-count
/// sequence is what a later topology match compares against the BH3 bone tree.
/// </summary>
public sealed class BhaTrack
{
    private readonly List<int> _childIndices;

    internal BhaTrack(int index, int parentIndex, BhaKey[] keys, List<int> childIndices)
    {
        Index = index;
        ParentIndex = parentIndex;
        Keys = keys;
        _childIndices = childIndices;
    }

    /// <summary>Preorder position in the track tree; the topology key.</summary>
    public int Index { get; }

    /// <summary>Preorder index of the parent track, or -1 for the root track.</summary>
    public int ParentIndex { get; }

    /// <summary>Keys as stored, in stored order.</summary>
    public IReadOnlyList<BhaKey> Keys { get; }

    public IReadOnlyList<int> ChildIndices => _childIndices;

    internal void AddChild(int index) => _childIndices.Add(index);
}

/// <summary>
/// Read access to a Rise of Nations BHA animation clip: the Big Huge Games
/// chunk container whose root carries a single chunk 8 track tree, the keys
/// nested as the first child of every track. The file must cover every byte,
/// and the root track's key sum must equal the longest track sum because the
/// census reads key times as per-key durations that the root timeline
/// carries. Extra records past a key count are ignored and reported; a
/// second track tree, a chunk 10 record block, or another recognized root
/// child is unsupported and never imported partially.
/// </summary>
public sealed class BhaFile
{
    private const ushort ChunkRoot = 0;
    private const ushort ChunkKeys = 7;
    private const ushort ChunkTrack = 8;

    /// <summary>u32 record count followed by 24-byte records whose meaning is unknown.</summary>
    private const ushort ChunkRecords = 10;

    private const int KeyRecordSize = 36;
    private const int RecordBlockSize = 24;

    /// <summary>
    /// Relative slack between the root key sum and the longest track sum,
    /// floored at 0.0001 s. Absorbs f32 rounding of stored key times while
    /// staying far below a single measured key time, so a missing or extra
    /// key cannot hide inside it.
    /// </summary>
    private const double TimelineToleranceScale = 1e-4;

    private BhaFile(
        string? filePath,
        BigHugeGamesChunk rootChunk,
        List<BhaTrack> tracks,
        double duration,
        List<BigHugeGamesDiagnostic> diagnostics)
    {
        FilePath = filePath;
        RootChunk = rootChunk;
        _tracks = tracks;
        Duration = duration;
        _diagnostics = diagnostics;
    }

    private readonly List<BhaTrack> _tracks;
    private readonly List<BigHugeGamesDiagnostic> _diagnostics;

    public string? FilePath { get; }

    /// <summary>Full chunk tree of the file, including skipped unknown chunks.</summary>
    public BigHugeGamesChunk RootChunk { get; }

    /// <summary>Tracks in preorder order; index 0 is the root track.</summary>
    public IReadOnlyList<BhaTrack> Tracks => _tracks;

    /// <summary>
    /// Global timeline duration: the root track's key sum, validated against
    /// the longest track sum. Reads the stored times as durations; that
    /// reading is inferred, and stronger uses wait for conversion evidence.
    /// </summary>
    public double Duration { get; }

    /// <summary>Bounded data skipped or ignored during the read, for example unknown chunk ids and records past a key count.</summary>
    public IReadOnlyList<BigHugeGamesDiagnostic> Diagnostics => _diagnostics;

    public static BhaFile Read(byte[] data, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        return Read(data.AsSpan(), filePath);
    }

    public static BhaFile Read(Stream stream, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var data = new byte[stream.Length - stream.Position];
        stream.ReadExactly(data);

        return Read(data.AsSpan(), filePath);
    }

    public static BhaFile Read(ReadOnlySpan<byte> data, string? filePath = null)
    {
        var diagnostics = new List<BigHugeGamesDiagnostic>();
        var root = BigHugeGamesChunk.ReadTree(data, ResolveBhaPayloadLength, filePath, diagnostics);

        if (root.Id != ChunkRoot)
        {
            throw root.Context(filePath).Malformed(
                "root_chunk_invalid",
                $"BHA root chunk id is {root.Id}, expected {ChunkRoot}.");
        }

        var rootChildren = InterpretedChildren(root);
        foreach (var child in rootChildren)
        {
            if (child.Id == ChunkRecords)
            {
                // Chunk 10's records carry no established meaning, so no part
                // of the clip is read, exactly as for a second track root.
                uint recordCount = BinaryPrimitives.ReadUInt32LittleEndian(Payload(data, child));
                throw child.Context(filePath).Unsupported(
                    "chunk10_root",
                    $"Chunk {ChunkRecords} carries {recordCount} records of {RecordBlockSize} bytes each whose meaning is unknown; the clip is not imported.");
            }
        }

        var rootTracks = rootChildren.Where(child => child.Id == ChunkTrack).ToList();
        if (rootTracks.Count == 0)
        {
            throw root.Context(filePath).Malformed(
                "root_children_invalid",
                $"Root carries no chunk {ChunkTrack} track tree; declared ids are {DescribeIds(root.Children)}.");
        }

        if (rootTracks.Count > 1)
        {
            // The reference reads the first root and ignores the rest. The
            // other roots' meaning is unknown, so the first root alone is not
            // imported as a partial clip.
            var trackCounts = rootTracks.Select(CountTracks).ToList();
            throw root.Context(filePath).Unsupported(
                "multi_root_track_tree",
                $"Root carries {rootTracks.Count} chunk {ChunkTrack} track trees (track counts {string.Join(", ", trackCounts)}); the meaning of the extra roots is unknown, so the clip is not imported from its first root alone.");
        }

        var rootTrack = rootTracks[0];

        // A recognized chunk beside the single track tree has no root
        // meaning. Refusing beats importing the track tree while silently
        // ignoring the sibling. Skipped unknown chunks were already
        // diagnosed during the tree read; chunk 10 and extra track roots
        // threw above.
        foreach (var child in rootChildren)
        {
            if (child.Id != ChunkTrack)
            {
                throw child.Context(filePath).Unsupported(
                    "root_child_unexpected",
                    $"Root child id {child.Id} is not a chunk {ChunkTrack} track tree; the root carries a single track tree, so the clip is not imported with the extra chunk ignored.");
            }
        }

        var tracks = ReadTrackTree(rootTrack, data, filePath, diagnostics);
        double duration = ValidateTimeline(tracks, rootTrack.Context(filePath));

        return new BhaFile(filePath, root, tracks, duration, diagnostics);
    }

    /// <summary>
    /// Validates that the root track's key sum equals the longest track sum
    /// and returns it as the clip duration. Under the duration reading the
    /// root carries the global timeline, so a longer track would mean the
    /// stored times are not durations.
    /// </summary>
    private static double ValidateTimeline(List<BhaTrack> tracks, BigHugeGamesChunkContext rootTrackContext)
    {
        double rootSum = KeySum(tracks[0]);
        double longest = rootSum;
        int longestIndex = 0;
        for (int i = 1; i < tracks.Count; i++)
        {
            double sum = KeySum(tracks[i]);
            if (sum > longest)
            {
                longest = sum;
                longestIndex = i;
            }
        }

        double tolerance = TimelineToleranceScale * Math.Max(1.0, Math.Abs(longest));
        if (Math.Abs(rootSum - longest) > tolerance)
        {
            throw rootTrackContext.Malformed(
                "timeline_sum_mismatch",
                $"Root track key sum {rootSum} differs from the longest track sum {longest} (track {longestIndex}) by more than the {tolerance} tolerance; key times are read as durations, so the root track carries the global timeline.");
        }

        return rootSum;
    }

    private static double KeySum(BhaTrack track)
    {
        double sum = 0;
        foreach (var key in track.Keys)
        {
            sum += key.Time;
        }

        return sum;
    }

    /// <summary>Payload byte length before the first child, per chunk id; -1 skips unknown ids.</summary>
    private static int ResolveBhaPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        switch (context.Id)
        {
            case ChunkRoot:
            case ChunkTrack:
                return 0;
            case ChunkKeys:
                return KeysPayloadLength(payload, context);
            case ChunkRecords:
                return RecordsPayloadLength(payload, context);
            default:
                return -1;
        }
    }

    private static int KeysPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        if (payload.Length < 4)
        {
            throw context.Malformed(
                "count_truncated",
                $"Key chunk payload of {payload.Length} bytes is too small for the i32 key count.");
        }

        int keyCount = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (keyCount < 0)
        {
            throw context.Malformed(
                "key_count_invalid",
                $"Key count {keyCount} is negative; a key chunk cannot declare fewer than zero keys.");
        }

        long needed = 4 + (long)keyCount * KeyRecordSize;
        if (needed > payload.Length)
        {
            throw context.Malformed(
                "count_overruns_payload",
                $"Key count {keyCount} needs {needed} bytes but the chunk payload is {payload.Length} bytes.");
        }

        long extra = payload.Length - needed;
        if (extra % KeyRecordSize != 0)
        {
            throw context.Malformed(
                "records_partial_tail",
                $"The {extra} bytes past the {keyCount} counted key records do not form whole {KeyRecordSize}-byte records.");
        }

        // Whole extra records past the count are tolerated and reported by the
        // keys read, so the resolved length consumes the whole extent and the
        // chunk stays bounded.
        return payload.Length;
    }

    private static int RecordsPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        if (payload.Length < 4)
        {
            throw context.Malformed(
                "count_truncated",
                $"Chunk {ChunkRecords} payload of {payload.Length} bytes is too small for the u32 record count.");
        }

        ulong count = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        long needed = 4 + (long)count * RecordBlockSize;
        if (needed > payload.Length)
        {
            throw context.Malformed(
                "count_overruns_payload",
                $"Chunk {ChunkRecords} record count {count} needs {needed} bytes but the chunk payload is {payload.Length} bytes.");
        }

        return (int)needed;
    }

    private static List<BhaTrack> ReadTrackTree(BigHugeGamesChunk rootTrack, ReadOnlySpan<byte> data, string? filePath, List<BigHugeGamesDiagnostic> diagnostics)
    {
        var tracks = new List<BhaTrack>();
        CollectTracks(rootTrack, data, filePath, diagnostics, tracks, parentIndex: -1);

        for (int i = 0; i < tracks.Count; i++)
        {
            int parent = tracks[i].ParentIndex;
            if (parent >= 0)
            {
                tracks[parent].AddChild(i);
            }
        }

        return tracks;
    }

    private static void CollectTracks(
        BigHugeGamesChunk trackChunk,
        ReadOnlySpan<byte> data,
        string? filePath,
        List<BigHugeGamesDiagnostic> diagnostics,
        List<BhaTrack> tracks,
        int parentIndex)
    {
        var children = InterpretedChildren(trackChunk);
        if (children.Count == 0 || children[0].Id != ChunkKeys)
        {
            throw trackChunk.Context(filePath).Malformed(
                "track_children_invalid",
                $"Track children are {DescribeIds(trackChunk.Children)}; each track starts with a key record child ({ChunkKeys}).");
        }

        var keys = ReadKeys(children[0], data, filePath, diagnostics);
        int index = tracks.Count;
        tracks.Add(new BhaTrack(index, parentIndex, keys, new List<int>()));

        for (int i = 1; i < children.Count; i++)
        {
            if (children[i].Id != ChunkTrack)
            {
                throw children[i].Context(filePath).Malformed(
                    "track_children_invalid",
                    $"Track child {i} has id {children[i].Id}; only key records ({ChunkKeys}) first and child tracks ({ChunkTrack}) follow.");
            }

            CollectTracks(children[i], data, filePath, diagnostics, tracks, index);
        }
    }

    private static BhaKey[] ReadKeys(BigHugeGamesChunk keysChunk, ReadOnlySpan<byte> data, string? filePath, List<BigHugeGamesDiagnostic> diagnostics)
    {
        var payload = Payload(data, keysChunk);
        int keyCount = BinaryPrimitives.ReadInt32LittleEndian(payload);
        int extraRecords = (payload.Length - 4) / KeyRecordSize - keyCount;
        if (extraRecords > 0)
        {
            diagnostics.Add(new BigHugeGamesDiagnostic(
                keysChunk.Id,
                keysChunk.Offset,
                keysChunk.Size,
                keysChunk.ChunkPath,
                "records_past_key_count",
                $"Key chunk declares {keyCount} keys but carries {extraRecords} extra {KeyRecordSize}-byte records; records past the count are ignored."));
        }

        var keys = new BhaKey[keyCount];
        for (int i = 0; i < keyCount; i++)
        {
            var record = payload.Slice(4 + i * KeyRecordSize);
            float time = BinaryPrimitives.ReadSingleLittleEndian(record);
            float rotationX = BinaryPrimitives.ReadSingleLittleEndian(record[4..]);
            float rotationY = BinaryPrimitives.ReadSingleLittleEndian(record[8..]);
            float rotationZ = BinaryPrimitives.ReadSingleLittleEndian(record[12..]);
            float rotationW = BinaryPrimitives.ReadSingleLittleEndian(record[16..]);
            float translationX = BinaryPrimitives.ReadSingleLittleEndian(record[20..]);
            float translationY = BinaryPrimitives.ReadSingleLittleEndian(record[24..]);
            float translationZ = BinaryPrimitives.ReadSingleLittleEndian(record[28..]);
            float duplicateX = BinaryPrimitives.ReadSingleLittleEndian(record[32..]);
            if (!float.IsFinite(time)
                || !float.IsFinite(rotationX) || !float.IsFinite(rotationY) || !float.IsFinite(rotationZ) || !float.IsFinite(rotationW)
                || !float.IsFinite(translationX) || !float.IsFinite(translationY) || !float.IsFinite(translationZ)
                || !float.IsFinite(duplicateX))
            {
                throw keysChunk.Context(filePath).Malformed(
                    "non_finite_value",
                    $"Key {i} carries a non-finite time, rotation, or translation component.");
            }

            if (time < 0f)
            {
                // Under the duration reading a key time is the key's own
                // duration, which cannot be negative.
                throw keysChunk.Context(filePath).Malformed(
                    "negative_key_time",
                    $"Key {i} time {time} is negative; key times are read as per-key durations.");
            }

            keys[i] = new BhaKey(time, new Quaternion(rotationX, rotationY, rotationZ, rotationW), new Vector3(translationX, translationY, translationZ), duplicateX);
        }

        return keys;
    }

    private static int CountTracks(BigHugeGamesChunk chunk)
        => (chunk.Id == ChunkTrack ? 1 : 0) + chunk.Children.Where(child => !child.Skipped).Sum(CountTracks);

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> data, BigHugeGamesChunk chunk)
        => data.Slice(chunk.Offset + BigHugeGamesChunk.HeaderSize, chunk.Size - BigHugeGamesChunk.HeaderSize);

    private static List<BigHugeGamesChunk> InterpretedChildren(BigHugeGamesChunk chunk)
        => chunk.Children.Where(child => !child.Skipped).ToList();

    private static string DescribeIds(IReadOnlyList<BigHugeGamesChunk> chunks)
        => string.Join(", ", chunks.Select(child => child.Skipped ? $"{child.Id} (skipped)" : child.Id.ToString()));
}
