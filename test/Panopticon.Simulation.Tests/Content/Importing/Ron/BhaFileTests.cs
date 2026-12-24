using System;
using System.Buffers.Binary;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Golden and malformed tests for the BHA reader over wholly synthetic
/// in-memory fixtures; no installed game file participates. The golden
/// fixture pins the chunk tree, the preorder track identity with child
/// counts (the sequence a later topology match compares against the BH3
/// bone tree), every key's raw values, and the timeline duration against
/// hand-written literals. All fixture rotations and translations are
/// distinct, so a record stride or field-order error cannot reproduce them
/// and the equality assertions would fail.
/// </summary>
public sealed class BhaFileTests
{
    private const string GoldenPath = "synthetic/golden.bha";

    // Preorder track tree: 0 -> {1, 4}, 1 -> {2, 3}, 4 -> {5}. Track key sums
    // are 1.0, 1.0, 0.5, 1.0, 1.0, 0.1875, so the root track carries the 1.0
    // global timeline with tied longest tracks.
    private static readonly GoldenKey[] GoldenRootKeys =
    {
        new(0.5f, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f)),
        new(0.25f, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(-1f, -2f, -3f)),
        new(0.25f, new Quaternion(1f, 0f, 0f, 0f), new Vector3(4f, -5f, 6f)),
    };

    private static readonly GoldenKey[] GoldenTrack1Keys =
    {
        new(0.25f, new Quaternion(0f, 1f, 0f, 0f), new Vector3(0.5f, 0.25f, -0.75f)),
        new(0.75f, new Quaternion(0f, 0f, 1f, 0f), new Vector3(-2.5f, 1.5f, 2f)),
    };

    private static readonly GoldenKey[] GoldenTrack2Keys =
    {
        new(0.125f, new Quaternion(0f, 0f, 0f, -1f), new Vector3(10f, -20f, 30f)),
        new(0.375f, new Quaternion(0.25f, -0.5f, 0.125f, 1f), new Vector3(-0.125f, 0.0625f, 3.5f)),
    };

    private static readonly GoldenKey[] GoldenTrack3Keys =
    {
        new(0.5f, new Quaternion(0.75f, 0.25f, -0.5f, 0.5f), new Vector3(7f, 8f, 9f)),
        new(0.5f, new Quaternion(-0.125f, 0.375f, 0.625f, -0.25f), new Vector3(-11f, 12f, -13f)),
    };

    private static readonly GoldenKey[] GoldenTrack4Keys =
    {
        new(1f, new Quaternion(0.9f, -0.1f, 0.2f, 0.4f), new Vector3(100f, 0.5f, -0.25f)),
    };

    private static readonly GoldenKey[] GoldenTrack5Keys =
    {
        new(0.0625f, new Quaternion(0.3f, 0.4f, 0.5f, 0.6f), new Vector3(-1.5f, 2.5f, -3.5f)),
        new(0.125f, new Quaternion(-0.6f, -0.4f, -0.3f, -0.2f), new Vector3(0.75f, -0.75f, 1.25f)),
    };

    [Fact]
    public void Golden_ChunkTree_MatchesExpectedIdsSizesAndOrder()
    {
        var bytes = BuildGoldenFile();
        var file = BhaFile.Read(bytes, GoldenPath);

        Assert.Equal(560, file.RootChunk.Size);
        Assert.Equal(SyntheticBha.RootChunkId, file.RootChunk.Id);
        Assert.Equal(1, file.RootChunk.DeclaredChildCount);
        Assert.Equal(
            new ushort[] { SyntheticBha.TrackChunkId },
            file.RootChunk.Children.Select(child => child.Id).ToArray());

        var rootTrack = file.RootChunk.Children[0];
        Assert.Equal(
            new ushort[] { SyntheticBha.KeysChunkId, SyntheticBha.TrackChunkId, SyntheticBha.TrackChunkId },
            rootTrack.Children.Select(child => child.Id).ToArray());

        // Keys chunk: 8 header + i32 count + 3 * 36-byte records = 120; the
        // first child track's keys chunk holds 2 records = 84; the deepest
        // leaf track is its own header plus such a keys chunk = 92.
        Assert.Equal(120, rootTrack.Children[0].Size);
        Assert.Equal(84, rootTrack.Children[1].Children[0].Size);
        Assert.Equal(92, rootTrack.Children[2].Children[1].Size);

        Assert.Equal(GoldenPath, file.FilePath);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void Golden_Tracks_MatchExpectedPreorderIdentityAndChildCounts()
    {
        var file = ReadGolden();

        Assert.Equal(6, file.Tracks.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, file.Tracks.Select(track => track.Index).ToArray());
        Assert.Equal(new[] { -1, 0, 1, 1, 0, 4 }, file.Tracks.Select(track => track.ParentIndex).ToArray());

        // The preorder child-count sequence is the topology match input.
        Assert.Equal(new[] { 2, 2, 0, 0, 1, 0 }, file.Tracks.Select(track => track.ChildIndices.Count).ToArray());
        Assert.Equal(new[] { 1, 4 }, file.Tracks[0].ChildIndices);
        Assert.Equal(new[] { 2, 3 }, file.Tracks[1].ChildIndices);
        Assert.Empty(file.Tracks[2].ChildIndices);
        Assert.Empty(file.Tracks[3].ChildIndices);
        Assert.Equal(new[] { 5 }, file.Tracks[4].ChildIndices);
        Assert.Empty(file.Tracks[5].ChildIndices);
    }

    [Fact]
    public void Golden_Keys_MatchIndependentRawLiterals()
    {
        var file = ReadGolden();

        Assert.Equal(new[] { 3, 2, 2, 2, 1, 2 }, file.Tracks.Select(track => track.Keys.Count).ToArray());
        AssertKeys(file.Tracks[0], GoldenRootKeys);
        AssertKeys(file.Tracks[1], GoldenTrack1Keys);
        AssertKeys(file.Tracks[2], GoldenTrack2Keys);
        AssertKeys(file.Tracks[3], GoldenTrack3Keys);
        AssertKeys(file.Tracks[4], GoldenTrack4Keys);
        AssertKeys(file.Tracks[5], GoldenTrack5Keys);

        // Root key sum 0.5 + 0.25 + 0.25; the fixture values are f32-exact,
        // so the duration comparison is exact.
        Assert.Equal(1.0, file.Duration);
    }

    [Fact]
    public void GoldenFixture_Guard_RotationsAndTranslationsAreDistinct()
    {
        var keys = GoldenRootKeys
            .Concat(GoldenTrack1Keys)
            .Concat(GoldenTrack2Keys)
            .Concat(GoldenTrack3Keys)
            .Concat(GoldenTrack4Keys)
            .Concat(GoldenTrack5Keys)
            .ToArray();

        // Fixture guard: with every rotation and translation distinct, any
        // record stride or field-order error produces values that cannot
        // match the golden literals, so the equality assertions cannot pass
        // vacuously.
        Assert.Equal(keys.Length, keys.Select(key => key.Rotation).Distinct().Count());
        Assert.Equal(keys.Length, keys.Select(key => key.Translation).Distinct().Count());
    }

    [Fact]
    public void TimelineSumMismatch_FailsTimelineSumMismatch()
    {
        var bytes = SyntheticBha.Clip(
            SyntheticBha.Track(
                SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f))),
                SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1.01f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f))))));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "timeline_sum_mismatch");
        Assert.Contains("(track 1)", exception.Message);
    }

    [Fact]
    public void TimelineSumWithinTolerance_ParsesWithRootDuration()
    {
        // The child track is longer than the root by roughly 5e-7 s of f32
        // rounding, inside the 1e-4 tolerance; the root sum stays the exposed
        // duration.
        var bytes = SyntheticBha.Clip(
            SyntheticBha.Track(
                SyntheticBha.Keys(
                    SyntheticBha.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)),
                    SyntheticBha.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f))),
                SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1.0000005f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f))))));

        var file = BhaFile.Read(bytes, "synthetic/tolerance.bha");

        Assert.Equal(2, file.Tracks.Count);
        Assert.Equal(1.0, file.Duration);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void MultiRootTrackTree_FailsUnsupportedWithoutPartialImport()
    {
        var first = SyntheticBha.Track(
            SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f))),
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f)))));
        var second = SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f))));
        var bytes = SyntheticBha.Clip(first, second);

        // The first tree is well formed, but the read throws instead of
        // importing it as a partial single-root clip.
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => BhaFile.Read(bytes, "synthetic/multi-root.bha"));
        Assert.Equal("multi_root_track_tree", exception.Reason);
        Assert.Equal(SyntheticBha.RootChunkId, exception.ChunkId);
        Assert.Equal(0L, exception.ChunkOffset);
        Assert.Equal("/0", exception.ChunkPath);
        Assert.Equal("synthetic/multi-root.bha", exception.FilePath);
        Assert.Contains("2 chunk 8 track trees", exception.Message);
        Assert.Contains("2, 1", exception.Message);
    }

    [Fact]
    public void MultiRootClassificationPrecedesTrackValidation()
    {
        // The second root tree is malformed (no keys child), but the
        // root-level multi-root check runs before any tree is parsed.
        var bytes = SyntheticBha.Clip(
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)))),
            SyntheticBha.Track());

        AssertClassified<BigHugeGamesUnsupportedException>(bytes, "multi_root_track_tree");
    }

    [Fact]
    public void Chunk10BesideTrackTree_FailsUnsupportedChunk10Root()
    {
        var bytes = SyntheticBha.Clip(
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)))),
            SyntheticBha.Chunk(10, SyntheticBha.Concat(SyntheticBha.U32(3), SyntheticBha.Fill(3 * 24, 0xcd))));

        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => BhaFile.Read(bytes, "synthetic/chunk10.bha"));
        Assert.Equal("chunk10_root", exception.Reason);
        Assert.Equal(10, exception.ChunkId);
        Assert.Equal("/0/10[1]", exception.ChunkPath);
        Assert.Contains("3 records of 24 bytes", exception.Message);
    }

    [Fact]
    public void Chunk10CountOverrunsPayload_FailsCountOverrunsPayload()
    {
        var bytes = SyntheticBha.Clip(
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)))),
            SyntheticBha.Chunk(10, SyntheticBha.Concat(SyntheticBha.U32(1000), SyntheticBha.Fill(24, 0xcd))));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "count_overruns_payload");
        Assert.Equal(10, exception.ChunkId);
    }

    [Fact]
    public void RecognizedKeysChunkBesideTrackTree_FailsUnsupportedRootChildUnexpected()
    {
        // A chunk 7 sibling of the track tree is well formed but has no root
        // meaning; the read throws instead of importing the track tree while
        // silently ignoring the sibling.
        var bytes = SyntheticBha.Clip(
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)))),
            SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f))));

        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => BhaFile.Read(bytes, "synthetic/root-sibling.bha"));
        Assert.Equal("root_child_unexpected", exception.Reason);
        Assert.Equal(SyntheticBha.KeysChunkId, exception.ChunkId);
        Assert.Equal("/0/7[1]", exception.ChunkPath);
        Assert.Contains("id 7", exception.Message);
    }

    [Fact]
    public void ExtraKeyRecordsPastDeclaredCount_AreIgnoredAndReported()
    {
        // The child track declares 2 keys but carries 3 records; the extra
        // record's 10.0 time would break the timeline check if it were
        // counted, so a successful read proves the extra record was excluded.
        var bytes = SyntheticBha.Clip(
            SyntheticBha.Track(
                SyntheticBha.Keys(
                    SyntheticBha.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)),
                    SyntheticBha.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f))),
                SyntheticBha.Track(SyntheticBha.Keys(
                    2,
                    SyntheticBha.Key(0.5f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f)),
                    SyntheticBha.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)),
                    SyntheticBha.Key(10f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f))))));

        var file = BhaFile.Read(bytes, GoldenPath);

        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("records_past_key_count", diagnostic.Reason);
        Assert.Equal(SyntheticBha.KeysChunkId, diagnostic.ChunkId);
        Assert.Equal("/0/8[0]/8[1]/7[0]", diagnostic.ChunkPath);
        Assert.Contains("declares 2 keys", diagnostic.Message);
        Assert.Contains("1 extra 36-byte records", diagnostic.Message);

        Assert.Equal(2, file.Tracks.Count);
        Assert.Equal(2, file.Tracks[1].Keys.Count);
        Assert.Equal(1.0, file.Duration);
    }

    [Fact]
    public void PartialRecordTail_FailsRecordsPartialTail()
    {
        var bytes = SyntheticBha.Clip(SyntheticBha.Track(SyntheticBha.Keys(
            2,
            SyntheticBha.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)),
            SyntheticBha.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f)),
            SyntheticBha.Fill(10, 0xab))));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "records_partial_tail");
    }

    [Fact]
    public void NegativeKeyCount_FailsKeyCountInvalid()
    {
        var bytes = SyntheticBha.Clip(SyntheticBha.Track(SyntheticBha.Keys(-7)));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "key_count_invalid");
    }

    [Fact]
    public void KeyCountOverrunsPayload_FailsCountOverrunsPayload()
    {
        // The count claims 1000 keys; one 36-byte record follows.
        var bytes = SyntheticBha.Clip(SyntheticBha.Track(SyntheticBha.Keys(
            1000,
            SyntheticBha.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)))));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "count_overruns_payload");
        Assert.Equal(SyntheticBha.KeysChunkId, exception.ChunkId);
    }

    [Fact]
    public void KeysPayloadTooSmallForCount_FailsCountTruncated()
    {
        var bytes = SyntheticBha.Clip(SyntheticBha.Track(
            SyntheticBha.Chunk(SyntheticBha.KeysChunkId, new byte[] { 0x06, 0x00 })));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "count_truncated");
    }

    [Fact]
    public void NonFiniteKeyTime_FailsNonFiniteValue()
    {
        var bytes = ClipWithSingleTrack(SyntheticBha.Key(float.NaN, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "non_finite_value");
    }

    [Fact]
    public void NonFiniteKeyRotation_FailsNonFiniteValue()
    {
        var bytes = ClipWithSingleTrack(SyntheticBha.Key(1f, Q(0f, float.PositiveInfinity, 0f, 1f), V(1f, 0f, 0f)));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "non_finite_value");
    }

    [Fact]
    public void NonFiniteKeyTranslation_FailsNonFiniteValue()
    {
        var bytes = ClipWithSingleTrack(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, float.NegativeInfinity)));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "non_finite_value");
    }

    [Fact]
    public void NegativeKeyTime_FailsNegativeKeyTime()
    {
        var bytes = ClipWithSingleTrack(SyntheticBha.Key(-0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "negative_key_time");
    }

    [Fact]
    public void TrackWithoutLeadingKeysChunk_FailsTrackChildrenInvalid()
    {
        // The root track's first child is another track instead of keys.
        var bytes = SyntheticBha.Clip(SyntheticBha.Track(
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f))))));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "track_children_invalid");
    }

    [Fact]
    public void TrackChildAfterKeysWithForeignId_FailsTrackChildrenInvalid()
    {
        var bytes = SyntheticBha.Clip(SyntheticBha.Track(
            SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f))),
            SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f)))));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "track_children_invalid");
        Assert.Equal(SyntheticBha.KeysChunkId, exception.ChunkId);
        Assert.Equal("/0/8[0]/7[1]", exception.ChunkPath);
    }

    [Fact]
    public void UnknownChunkInsideTrack_IsSkippedAndReported()
    {
        var bytes = SyntheticBha.Clip(SyntheticBha.Track(
            SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f))),
            SyntheticBha.Chunk(9, new byte[] { 1, 2, 3 }),
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f))))));

        var file = BhaFile.Read(bytes, GoldenPath);

        // Offset 64: root header 8, root track header 8, keys chunk 48 (8 +
        // 4 + one 36-byte record). Size 11: the 8-byte header plus the
        // 3-byte payload.
        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("unknown_chunk_skipped", diagnostic.Reason);
        Assert.Equal(9, diagnostic.ChunkId);
        Assert.Equal(11L, diagnostic.ChunkSize);
        Assert.Equal(64L, diagnostic.ChunkOffset);
        Assert.Equal("/0/8[0]/9[1]", diagnostic.ChunkPath);

        // The clip still imports fully; the outcome is imported with
        // diagnostics.
        Assert.Equal(2, file.Tracks.Count);
    }

    [Fact]
    public void RootWithoutTrackTree_FailsRootChildrenInvalid()
    {
        AssertClassified<BigHugeGamesMalformedException>(SyntheticBha.Clip(), "root_children_invalid");
    }

    [Fact]
    public void RootChunkIdNotZero_FailsRootChunkInvalid()
    {
        // Id 20 is outside the required BHA ids, so the payload resolver does
        // not reinterpret the root extent.
        var bytes = SyntheticBha.Chunk(
            20,
            Array.Empty<byte>(),
            SyntheticBha.Track(SyntheticBha.Keys(SyntheticBha.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f)))));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "root_chunk_invalid");
        Assert.Equal(20, exception.ChunkId);
    }

    [Fact]
    public void TrailingByteAfterRoot_FailsCoverageMismatch()
    {
        var bytes = SyntheticBha.Concat(BuildGoldenFile(), new byte[] { 0xab });

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "coverage_mismatch");
        Assert.Equal(SyntheticBha.RootChunkId, exception.ChunkId);
    }

    [Fact]
    public void TruncatedTail_FailsCoverageMismatch()
    {
        var bytes = BuildGoldenFile()[..^3];

        AssertClassified<BigHugeGamesMalformedException>(bytes, "coverage_mismatch");
    }

    [Fact]
    public void UndersizedFile_FailsTruncatedHeader()
    {
        AssertClassified<BigHugeGamesMalformedException>(new byte[] { 0x01, 0x02, 0x03, 0x04 }, "truncated_header");
    }

    private static byte[] BuildGoldenFile()
    {
        // Preorder: track 0 (root) -> tracks 1 and 4; track 1 -> tracks 2 and
        // 3; track 4 -> track 5. Child counts 2, 2, 0, 0, 1, 0.
        return SyntheticBha.Clip(
            SyntheticBha.Track(
                SyntheticBha.Keys(Records(GoldenRootKeys)),
                SyntheticBha.Track(
                    SyntheticBha.Keys(Records(GoldenTrack1Keys)),
                    SyntheticBha.Track(SyntheticBha.Keys(Records(GoldenTrack2Keys))),
                    SyntheticBha.Track(SyntheticBha.Keys(Records(GoldenTrack3Keys)))),
                SyntheticBha.Track(
                    SyntheticBha.Keys(Records(GoldenTrack4Keys)),
                    SyntheticBha.Track(SyntheticBha.Keys(Records(GoldenTrack5Keys))))));
    }

    private static BhaFile ReadGolden()
    {
        return BhaFile.Read(BuildGoldenFile(), GoldenPath);
    }

    private static byte[][] Records(GoldenKey[] keys)
        => keys.Select(key => SyntheticBha.Key(key.Time, key.Rotation, key.Translation)).ToArray();

    private static byte[] ClipWithSingleTrack(params byte[][] keysRecords)
        => SyntheticBha.Clip(SyntheticBha.Track(SyntheticBha.Keys(keysRecords)));

    private static void AssertKeys(BhaTrack track, GoldenKey[] expected)
    {
        Assert.Equal(expected.Length, track.Keys.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            var key = track.Keys[i];
            Assert.Equal(expected[i].Time, key.Time);
            Assert.Equal(expected[i].Rotation, key.Rotation);
            Assert.Equal(expected[i].Translation, key.Translation);
            Assert.Equal(expected[i].Rotation.X, key.DuplicateRotationX);
        }
    }

    private static Quaternion Q(float x, float y, float z, float w) => new(x, y, z, w);

    private static Vector3 V(float x, float y, float z) => new(x, y, z);

    private static T AssertClassified<T>(byte[] bytes, string reason)
        where T : BigHugeGamesChunkException
    {
        var exception = Assert.Throws<T>(() => BhaFile.Read(bytes, GoldenPath));
        Assert.Equal(reason, exception.Reason);
        return exception;
    }

    private readonly record struct GoldenKey(float Time, Quaternion Rotation, Vector3 Translation);

    /// <summary>
    /// Writes synthetic BHA byte images entirely in memory: chunk framing,
    /// key records, and track trees. Every byte pattern is composed here, so
    /// tests need no installed game file. Expected values in the tests are
    /// separate hand-written literals, never derived from this builder or
    /// from the reader.
    /// </summary>
    private static class SyntheticBha
    {
        public const ushort RootChunkId = 0;
        public const ushort KeysChunkId = 7;
        public const ushort TrackChunkId = 8;

        public static byte[] Concat(params byte[][] parts)
        {
            var length = 0;
            foreach (var part in parts)
            {
                length += part.Length;
            }

            var bytes = new byte[length];
            var cursor = 0;
            foreach (var part in parts)
            {
                Buffer.BlockCopy(part, 0, bytes, cursor, part.Length);
                cursor += part.Length;
            }

            return bytes;
        }

        /// <summary>u32 size including the 8-byte header, u16 id, u16 declared child count.</summary>
        public static byte[] Chunk(ushort id, byte[] payload, params byte[][] children)
        {
            var bodyLength = payload.Length;
            foreach (var child in children)
            {
                bodyLength += child.Length;
            }

            var bytes = new byte[8 + bodyLength];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bytes.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)children.Length);
            Buffer.BlockCopy(payload, 0, bytes, 8, payload.Length);
            var cursor = 8 + payload.Length;
            foreach (var child in children)
            {
                Buffer.BlockCopy(child, 0, bytes, cursor, child.Length);
                cursor += child.Length;
            }

            return bytes;
        }

        public static byte[] U32(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            return bytes;
        }

        public static byte[] F32(float value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
            return bytes;
        }

        public static byte[] Fill(int length, byte value)
        {
            var bytes = new byte[length];
            Array.Fill(bytes, value);
            return bytes;
        }

        /// <summary>One 36-byte key record: f32 time, quaternion x y z w, translation x y z, and an f32 repeating quaternion x.</summary>
        public static byte[] Key(float time, Quaternion rotation, Vector3 translation)
        {
            return Concat(
                F32(time),
                F32(rotation.X),
                F32(rotation.Y),
                F32(rotation.Z),
                F32(rotation.W),
                F32(translation.X),
                F32(translation.Y),
                F32(translation.Z),
                F32(rotation.X));
        }

        /// <summary>Chunk 7: i32 declared key count, then the key records.</summary>
        public static byte[] Keys(int declaredKeyCount, params byte[][] records)
            => Chunk(KeysChunkId, Concat(U32(unchecked((uint)declaredKeyCount)), Concat(records)));

        public static byte[] Keys(params byte[][] records) => Keys(records.Length, records);

        /// <summary>Chunk 8 track: empty payload over the keys chunk first, then child tracks.</summary>
        public static byte[] Track(params byte[][] children) => Chunk(TrackChunkId, Array.Empty<byte>(), children);

        /// <summary>Chunk 0 root: empty payload over the root track trees.</summary>
        public static byte[] Clip(params byte[][] rootChildren) => Chunk(RootChunkId, Array.Empty<byte>(), rootChildren);
    }
}
