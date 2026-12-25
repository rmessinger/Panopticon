using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;

namespace Panopticon.FileFormats.BigHugeGames;

/// <summary>
/// One animation key as stored: 36 bytes of duration, rotation, translation,
/// and a trailing uniform scale. Values are raw; the duration reading of
/// <see cref="Duration"/> is the interval to the next key, verified by
/// conversion over the installed corpus, and the trailing field is read as a
/// scale because it measured 1.0 in every installed record, unlike the Rise
/// of Nations trailing rotation-x repeat.
/// </summary>
public sealed class BhaLegendsKey
{
    internal BhaLegendsKey(float duration, Quaternion rotation, Vector3 translation, float scale)
    {
        Duration = duration;
        Rotation = rotation;
        Translation = translation;
        Scale = scale;
    }

    /// <summary>Raw f32 as stored, read as the interval to the next key; the terminal key stores 0 because it has no following interval. Measured values are 1/30 and 1/15 steps.</summary>
    public float Duration { get; }

    /// <summary>Rotation stored as x, y, z, w. Convention is unverified; exposed as stored.</summary>
    public Quaternion Rotation { get; }

    public Vector3 Translation { get; }

    /// <summary>Trailing f32 read as a uniform scale; 1.0 across the measured corpus.</summary>
    public float Scale { get; }
}

/// <summary>
/// One bone track of the preorder walk of the chunk 8 tree. Identity is the
/// preorder <see cref="Index"/>, never a name; the preorder child-count
/// sequence is what a later topology match compares against the BH3 bone
/// tree.
/// </summary>
public sealed class BhaLegendsTrack
{
    private readonly List<int> _childIndices;

    internal BhaLegendsTrack(int index, int parentIndex, BhaLegendsKey[] keys, byte[] flags, List<int> childIndices)
    {
        Index = index;
        ParentIndex = parentIndex;
        Keys = keys;
        Flags = flags;
        _childIndices = childIndices;
    }

    /// <summary>Preorder position in the track tree; the topology key.</summary>
    public int Index { get; }

    /// <summary>Preorder index of the parent track, or -1 for the root track.</summary>
    public int ParentIndex { get; }

    /// <summary>Keys as stored, in stored order.</summary>
    public IReadOnlyList<BhaLegendsKey> Keys { get; }

    /// <summary>
    /// Raw flag bytes of the chunk 130 following the keys, one byte per key;
    /// empty when the track carries no chunk 130. Observed bytes correlate
    /// with changed channels (bit 1 rotation, bit 2 translation), but the
    /// semantics are unproven: the values are exposed as stored and never
    /// used to drop TRS data.
    /// </summary>
    public IReadOnlyList<byte> Flags { get; }

    public IReadOnlyList<int> ChildIndices => _childIndices;

    internal void AddChild(int index) => _childIndices.Add(index);
}

/// <summary>
/// Read access to a Rise of Legends BHA animation clip: the Big Huge Games
/// chunk container whose root carries an optional chunk 1000 header container
/// and a single chunk 8 track tree, the keys nested as the first child of
/// every track with an optional chunk 130 of one flag byte per key. The file
/// must cover every byte. Key times are read from the per-key durations as
/// the interval to the next key, so key 0 sits at t=0 and the root track's
/// full sum carries the global timeline; a non-root track whose key sum
/// outlasts the root beyond a small tolerance has no meaning under that
/// reading and is unsupported (reason timeline_sum_mismatch), never
/// malformed and never imported from the root alone. Extra records past a key
/// count are ignored and reported; a second track tree or another recognized
/// root child is unsupported and never imported partially.
/// </summary>
public sealed class BhaLegendsFile
{
    private const ushort ChunkRoot = 0;
    private const ushort ChunkKeys = 7;
    private const ushort ChunkTrack = 8;
    private const ushort ChunkKeyFlags = 130;
    private const ushort ChunkContainer = 1000;
    private const ushort ChunkExporterVersion = 1001;
    private const ushort ChunkExportString = 1002;

    private const int KeyRecordSize = 36;

    /// <summary>
    /// Relative slack between the root key sum and the longest track sum,
    /// floored at 0.0001 s, matching the Rise of Nations BHA convention. It
    /// absorbs f32 rounding of the measured 1/30 and 1/15 key durations while
    /// staying far below a single measured key duration.
    /// </summary>
    private const double TimelineToleranceScale = 1e-4;

    private BhaLegendsFile(
        string? filePath,
        BigHugeGamesChunk rootChunk,
        List<BhaLegendsTrack> tracks,
        double duration,
        uint exporterVersion,
        List<BigHugeGamesDiagnostic> diagnostics)
    {
        FilePath = filePath;
        RootChunk = rootChunk;
        _tracks = tracks;
        Duration = duration;
        ExporterVersion = exporterVersion;
        _diagnostics = diagnostics;
    }

    private readonly List<BhaLegendsTrack> _tracks;
    private readonly List<BigHugeGamesDiagnostic> _diagnostics;

    public string? FilePath { get; }

    /// <summary>Full chunk tree of the file, including skipped unknown chunks.</summary>
    public BigHugeGamesChunk RootChunk { get; }

    /// <summary>Tracks in preorder order; index 0 is the root track.</summary>
    public IReadOnlyList<BhaLegendsTrack> Tracks => _tracks;

    /// <summary>
    /// Global timeline duration: the root track's full key sum, validated
    /// against the longest track sum. Key times consume each duration as the
    /// interval to the next key, so the full sum outlasts the last key time.
    /// </summary>
    public double Duration { get; }

    /// <summary>Exporter version from chunk 1001, or 0 when chunk 1000 is absent.</summary>
    public uint ExporterVersion { get; }

    /// <summary>Bounded data skipped or ignored during the read, for example unknown chunk ids and records past a key count.</summary>
    public IReadOnlyList<BigHugeGamesDiagnostic> Diagnostics => _diagnostics;

    public static BhaLegendsFile Read(byte[] data, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        return Read(data.AsSpan(), filePath);
    }

    public static BhaLegendsFile Read(Stream stream, string? filePath = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var data = new byte[stream.Length - stream.Position];
        stream.ReadExactly(data);

        return Read(data.AsSpan(), filePath);
    }

    public static BhaLegendsFile Read(ReadOnlySpan<byte> data, string? filePath = null)
    {
        var diagnostics = new List<BigHugeGamesDiagnostic>();
        var root = BigHugeGamesChunk.ReadTree(data, ResolveBhaLegendsPayloadLength, filePath, diagnostics);

        if (root.Id != ChunkRoot)
        {
            throw root.Context(filePath).Malformed(
                "root_chunk_invalid",
                $"BHA root chunk id is {root.Id}, expected {ChunkRoot}.");
        }

        var rootChildren = InterpretedChildren(root);
        int pairStart = 0;
        uint exporterVersion = 0;
        if (rootChildren.Count > 0 && rootChildren[0].Id == ChunkContainer)
        {
            exporterVersion = ReadExporterVersion(rootChildren[0], data);
            pairStart = 1;
        }

        var rootTracks = rootChildren.Skip(pairStart).Where(child => child.Id == ChunkTrack).ToList();
        if (rootTracks.Count == 0)
        {
            throw root.Context(filePath).Malformed(
                "root_children_invalid",
                $"Root carries no chunk {ChunkTrack} track tree; declared ids are {DescribeIds(root.Children)}.");
        }

        if (rootTracks.Count > 1)
        {
            // The extra roots' meaning is unknown, so the first root alone is
            // not imported as a partial clip.
            var trackCounts = rootTracks.Select(CountTracks).ToList();
            throw root.Context(filePath).Unsupported(
                "multi_root_track_tree",
                $"Root carries {rootTracks.Count} chunk {ChunkTrack} track trees (track counts {string.Join(", ", trackCounts)}); the meaning of the extra roots is unknown, so the clip is not imported from its first root alone.");
        }

        var rootTrack = rootTracks[0];

        // A recognized chunk beside the single track tree has no root
        // meaning. Refusing beats importing the track tree while silently
        // ignoring the sibling. Skipped unknown chunks were already
        // diagnosed during the tree read; extra track roots threw above.
        foreach (var child in rootChildren.Skip(pairStart))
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

        return new BhaLegendsFile(filePath, root, tracks, duration, exporterVersion, diagnostics);
    }

    /// <summary>
    /// Validates that no non-root track's key sum outlasts the root track's
    /// sum beyond a small relative tolerance and returns the root sum as the
    /// clip duration. A violating clip is unsupported rather than malformed:
    /// under the verified interval-to-next reading a track running past the
    /// global timeline has no known meaning, and the root alone is never
    /// imported as a shorter clip.
    /// </summary>
    private static double ValidateTimeline(List<BhaLegendsTrack> tracks, BigHugeGamesChunkContext rootTrackContext)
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
            throw rootTrackContext.Unsupported(
                "timeline_sum_mismatch",
                $"Root track key sum {Number(rootSum)} is exceeded by track {longestIndex} key sum {Number(longest)} by more than the {Number(tolerance)} s tolerance; key times are read as interval-to-next durations, so the root track carries the global timeline and the clip is not imported from the root alone.");
        }

        return rootSum;
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static double KeySum(BhaLegendsTrack track)
    {
        double sum = 0;
        foreach (var key in track.Keys)
        {
            sum += key.Duration;
        }

        return sum;
    }

    /// <summary>Payload byte length before the first child, per chunk id; -1 skips unknown ids.</summary>
    private static int ResolveBhaLegendsPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        switch (context.Id)
        {
            case ChunkRoot:
            case ChunkTrack:
            case ChunkContainer:
                return 0;
            case ChunkKeys:
                return KeysPayloadLength(payload, context);
            case ChunkKeyFlags:
            case ChunkExporterVersion:
            case ChunkExportString:
                // Known leaves: consume whatever bounded payload they carry.
                // The chunk 130 flag count is validated against the track's
                // key count during the track read.
                return payload.Length;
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

    private static List<BhaLegendsTrack> ReadTrackTree(BigHugeGamesChunk rootTrack, ReadOnlySpan<byte> data, string? filePath, List<BigHugeGamesDiagnostic> diagnostics)
    {
        var tracks = new List<BhaLegendsTrack>();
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
        List<BhaLegendsTrack> tracks,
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
        byte[] flags = Array.Empty<byte>();
        int childCursor = 1;
        if (childCursor < children.Count && children[childCursor].Id == ChunkKeyFlags)
        {
            flags = ReadKeyFlags(children[childCursor], keys.Length, data, filePath);
            childCursor++;
        }

        int index = tracks.Count;
        tracks.Add(new BhaLegendsTrack(index, parentIndex, keys, flags, new List<int>()));

        for (int i = childCursor; i < children.Count; i++)
        {
            if (children[i].Id != ChunkTrack)
            {
                throw children[i].Context(filePath).Malformed(
                    "track_children_invalid",
                    $"Track child {i} has id {children[i].Id}; only key records ({ChunkKeys}), one flag byte block ({ChunkKeyFlags}), and child tracks ({ChunkTrack}) follow.");
            }

            CollectTracks(children[i], data, filePath, diagnostics, tracks, index);
        }
    }

    /// <summary>Chunk 130's bounded payload must hold exactly one flag byte per key; the bytes are exposed raw.</summary>
    private static byte[] ReadKeyFlags(BigHugeGamesChunk flagsChunk, int keyCount, ReadOnlySpan<byte> data, string? filePath)
    {
        var payload = Payload(data, flagsChunk);
        if (payload.Length != keyCount)
        {
            throw flagsChunk.Context(filePath).Malformed(
                "flag_count_mismatch",
                $"Chunk {ChunkKeyFlags} carries {payload.Length} flag bytes for {keyCount} keys; the chunk stores exactly one flag byte per key.");
        }

        return payload.ToArray();
    }

    private static BhaLegendsKey[] ReadKeys(BigHugeGamesChunk keysChunk, ReadOnlySpan<byte> data, string? filePath, List<BigHugeGamesDiagnostic> diagnostics)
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

        var keys = new BhaLegendsKey[keyCount];
        for (int i = 0; i < keyCount; i++)
        {
            var record = payload.Slice(4 + i * KeyRecordSize);
            float duration = BinaryPrimitives.ReadSingleLittleEndian(record);
            float rotationX = BinaryPrimitives.ReadSingleLittleEndian(record[4..]);
            float rotationY = BinaryPrimitives.ReadSingleLittleEndian(record[8..]);
            float rotationZ = BinaryPrimitives.ReadSingleLittleEndian(record[12..]);
            float rotationW = BinaryPrimitives.ReadSingleLittleEndian(record[16..]);
            float translationX = BinaryPrimitives.ReadSingleLittleEndian(record[20..]);
            float translationY = BinaryPrimitives.ReadSingleLittleEndian(record[24..]);
            float translationZ = BinaryPrimitives.ReadSingleLittleEndian(record[28..]);
            float scale = BinaryPrimitives.ReadSingleLittleEndian(record[32..]);
            if (!float.IsFinite(duration)
                || !float.IsFinite(rotationX) || !float.IsFinite(rotationY) || !float.IsFinite(rotationZ) || !float.IsFinite(rotationW)
                || !float.IsFinite(translationX) || !float.IsFinite(translationY) || !float.IsFinite(translationZ)
                || !float.IsFinite(scale))
            {
                throw keysChunk.Context(filePath).Malformed(
                    "non_finite_value",
                    $"Key {i} carries a non-finite duration, rotation, translation, or scale component.");
            }

            if (duration < 0f)
            {
                // A stored duration is the interval to the next key, which
                // cannot be negative.
                throw keysChunk.Context(filePath).Malformed(
                    "negative_key_duration",
                    $"Key {i} duration {duration} is negative; key times are read as interval-to-next durations.");
            }

            keys[i] = new BhaLegendsKey(duration, new Quaternion(rotationX, rotationY, rotationZ, rotationW), new Vector3(translationX, translationY, translationZ), scale);
        }

        return keys;
    }

    private static uint ReadExporterVersion(BigHugeGamesChunk container, ReadOnlySpan<byte> data)
    {
        var versionChunk = InterpretedChildren(container).FirstOrDefault(child => child.Id == ChunkExporterVersion);
        if (versionChunk is null)
        {
            return 0;
        }

        var payload = Payload(data, versionChunk);
        return payload.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(payload) : 0u;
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
