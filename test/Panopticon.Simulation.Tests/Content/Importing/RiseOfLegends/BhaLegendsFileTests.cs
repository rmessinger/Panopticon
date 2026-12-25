using System;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Golden and malformed tests for the Rise of Legends BHA reader over wholly
/// synthetic in-memory fixtures; no installed game file participates. The
/// golden fixture pins the chunk tree, the optional chunk 1000 header
/// container, the preorder track identity with child counts, every key's raw
/// duration, rotation, translation, and scale, the chunk 130 flag bytes, and
/// the timeline duration against hand-written literals. All fixture key
/// fields are distinct, so a record stride or field-order error cannot
/// reproduce them and the equality assertions would fail.
/// </summary>
public sealed class BhaLegendsFileTests
{
    private const string GoldenPath = "synthetic/golden.bha-legends";

    // Preorder track tree: 0 -> {1, 2}. Key sums are 0.875 on every track, so
    // the root track carries the 0.875 global timeline with tied longest
    // tracks. All six durations are distinct f32-exact values.
    private static readonly GoldenKey[] GoldenRootKeys =
    {
        new(0.5f, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 2f, 3f), 1.25f),
        new(0.25f, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(-1f, -2f, -3f), 0.5f),
        new(0.125f, new Quaternion(1f, 0f, 0f, 0f), new Vector3(4f, -5f, 6f), 2f),
    };

    private static readonly GoldenKey[] GoldenTrack1Keys =
    {
        new(0.6875f, new Quaternion(0f, 1f, 0f, 0f), new Vector3(0.5f, 0.25f, -0.75f), 1.5f),
        new(0.1875f, new Quaternion(0f, 0f, 1f, 0f), new Vector3(-2.5f, 1.5f, 2f), 0.75f),
    };

    private static readonly GoldenKey[] GoldenTrack2Keys =
    {
        new(0.875f, new Quaternion(0.25f, -0.5f, 0.125f, 1f), new Vector3(10f, -20f, 30f), 3f),
    };

    private static readonly byte[] GoldenRootFlags = { 1, 2, 3 };
    private static readonly byte[] GoldenTrack2Flags = { 12 };

    [Fact]
    public void Golden_ChunkTree_MatchesExpectedIdsSizesAndOrder()
    {
        var bytes = BuildGoldenFile();
        var file = BhaLegendsFile.Read(bytes, GoldenPath);

        Assert.Equal(353, file.RootChunk.Size);
        Assert.Equal(SyntheticBhaLegendsBuilder.RootChunkId, file.RootChunk.Id);
        Assert.Equal(2, file.RootChunk.DeclaredChildCount);
        Assert.Equal(
            new ushort[] { SyntheticBhaLegendsBuilder.ContainerChunkId, SyntheticBhaLegendsBuilder.TrackChunkId },
            file.RootChunk.Children.Select(child => child.Id).ToArray());

        var rootTrack = file.RootChunk.Children[1];
        Assert.Equal(
            new ushort[]
            {
                SyntheticBhaLegendsBuilder.KeysChunkId,
                SyntheticBhaLegendsBuilder.KeyFlagsChunkId,
                SyntheticBhaLegendsBuilder.TrackChunkId,
                SyntheticBhaLegendsBuilder.TrackChunkId,
            },
            rootTrack.Children.Select(child => child.Id).ToArray());

        // Keys chunk: 8 header + i32 count + 3 * 36-byte records = 120; the
        // root flag block: 8 header + 3 bytes = 11; the first child track is
        // its header plus an 84-byte keys chunk = 92, the keys chunk alone
        // holding 8 + 4 + 2 * 36 = 84; the second child track adds a
        // one-byte flag block: 8 + 48 + 9 = 65.
        Assert.Equal(120, rootTrack.Children[0].Size);
        Assert.Equal(11, rootTrack.Children[1].Size);
        Assert.Equal(92, rootTrack.Children[2].Size);
        Assert.Equal(84, rootTrack.Children[2].Children[0].Size);
        Assert.Equal(65, rootTrack.Children[3].Size);

        Assert.Equal(7u, file.ExporterVersion);
        Assert.Equal(GoldenPath, file.FilePath);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void Golden_Tracks_MatchExpectedPreorderIdentityAndChildCounts()
    {
        var file = ReadGolden();

        Assert.Equal(3, file.Tracks.Count);
        Assert.Equal(new[] { 0, 1, 2 }, file.Tracks.Select(track => track.Index).ToArray());
        Assert.Equal(new[] { -1, 0, 0 }, file.Tracks.Select(track => track.ParentIndex).ToArray());

        // The preorder child-count sequence is the topology match input.
        Assert.Equal(new[] { 2, 0, 0 }, file.Tracks.Select(track => track.ChildIndices.Count).ToArray());
        Assert.Equal(new[] { 1, 2 }, file.Tracks[0].ChildIndices);
        Assert.Empty(file.Tracks[1].ChildIndices);
        Assert.Empty(file.Tracks[2].ChildIndices);
    }

    [Fact]
    public void Golden_Keys_MatchIndependentRawLiterals()
    {
        var file = ReadGolden();

        Assert.Equal(new[] { 3, 2, 1 }, file.Tracks.Select(track => track.Keys.Count).ToArray());
        AssertKeys(file.Tracks[0], GoldenRootKeys);
        AssertKeys(file.Tracks[1], GoldenTrack1Keys);
        AssertKeys(file.Tracks[2], GoldenTrack2Keys);

        // Raw flag bytes as stored: the middle track carries no chunk 130.
        Assert.Equal(GoldenRootFlags, file.Tracks[0].Flags.ToArray());
        Assert.Empty(file.Tracks[1].Flags);
        Assert.Equal(GoldenTrack2Flags, file.Tracks[2].Flags.ToArray());

        // Root key sum 0.5 + 0.25 + 0.125; the fixture values are f32-exact,
        // so the duration comparison is exact.
        Assert.Equal(0.875, file.Duration);
    }

    [Fact]
    public void GoldenFixture_Guard_KeyFieldsAreDistinct()
    {
        var keys = GoldenRootKeys
            .Concat(GoldenTrack1Keys)
            .Concat(GoldenTrack2Keys)
            .ToArray();

        // Fixture guard: with every duration, rotation, translation, and
        // scale distinct, any record stride or field-order error produces
        // values that cannot match the golden literals, so the equality
        // assertions cannot pass vacuously.
        Assert.Equal(keys.Length, keys.Select(key => key.Duration).Distinct().Count());
        Assert.Equal(keys.Length, keys.Select(key => key.Rotation).Distinct().Count());
        Assert.Equal(keys.Length, keys.Select(key => key.Translation).Distinct().Count());
        Assert.Equal(keys.Length, keys.Select(key => key.Scale).Distinct().Count());
    }

    [Fact]
    public void Golden_WithoutContainerMetadata_ParsesWithZeroExporterVersion()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(Records(GoldenRootKeys))));
        var file = BhaLegendsFile.Read(bytes, "synthetic/containerless.bha-legends");

        Assert.Single(file.RootChunk.Children);
        Assert.Equal(SyntheticBhaLegendsBuilder.TrackChunkId, file.RootChunk.Children[0].Id);
        Assert.Equal(0u, file.ExporterVersion);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void Measured_NonuniformDurationsAndTerminalZero_SumToRootTimeline()
    {
        // Measured clip shape: 1/30 and 1/15 f32 key durations with a
        // zero-duration terminal key, and flag bytes of 3 on changed-channel
        // keys followed by 8 on the terminal key.
        var rootKeys = new GoldenKey[]
        {
            new(0.033333335f, new Quaternion(0f, 0f, 0f, 1f), new Vector3(30.3f, 0f, 10.6f), 1f),
            new(0.06666667f, new Quaternion(0f, 0.001f, 0.002f, 1f), new Vector3(30.8f, -0.21f, 10.6f), 1f),
            new(0f, new Quaternion(0f, 0f, 0f, 1f), new Vector3(30.3f, 0f, 10.6f), 1f),
        };
        var childKeys = new GoldenKey[]
        {
            new(0.033333335f, new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(1f, 2f, 3f), 1f),
            new(0.033333335f, new Quaternion(1f, 0f, 0f, 0f), new Vector3(-1f, -2f, -3f), 1f),
            new(0.033333335f, new Quaternion(0f, 1f, 0f, 0f), new Vector3(4f, -5f, 6f), 1f),
        };
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(Records(rootKeys)),
                SyntheticBhaLegendsBuilder.KeyFlags(3, 3, 8),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(Records(childKeys)))));
        var file = BhaLegendsFile.Read(bytes, "synthetic/measured.bha-legends");

        Assert.Equal(2, file.Tracks.Count);
        Assert.Equal(new byte[] { 3, 3, 8 }, file.Tracks[0].Flags.ToArray());

        // Root key sum 0.033333335f + 0.06666667f + 0, hand-written as the
        // exact decimal of the f32 conversions.
        Assert.Equal(0.10000000521540642, file.Duration, 15);

        var terminal = file.Tracks[0].Keys[2];
        Assert.Equal(0f, terminal.Duration);
        Assert.Equal(new Quaternion(0f, 0f, 0f, 1f), terminal.Rotation);
        Assert.Equal(new Vector3(30.3f, 0f, 10.6f), terminal.Translation);
        Assert.All(file.Tracks[1].Keys, key => Assert.Equal(0.033333335f, key.Duration));
    }

    [Fact]
    public void TrackOutlastingRoot_FailsUnsupportedTimelineSumMismatch()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f)),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1.01f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)))));

        // A non-root track outlasting the root is unsupported, not malformed:
        // with key times read as interval-to-next durations a track past the
        // global timeline has no known meaning, so the reader refuses the clip
        // with the measured sums, track index, and tolerance instead of
        // importing the root alone as a shorter clip. The numbers below are
        // hand-computed from the fixture literals: root sum 1, f32 1.01f
        // widened to 1.0099999904632568, and the 1e-4 relative tolerance at
        // that longest sum.
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => BhaLegendsFile.Read(bytes, GoldenPath));
        Assert.Equal("timeline_sum_mismatch", exception.Reason);
        Assert.Contains(
            "Root track key sum 1 is exceeded by track 1 key sum 1.0099999904632568 by more than the 0.00010099999904632569 s tolerance",
            exception.Message);
    }

    [Fact]
    public void TrackJustBelowTolerance_ParsesWithRootDuration()
    {
        // The child track outlasts the root by the f32 distance of 1.00005f
        // (4.99e-5 s widened), below the 1e-4 relative tolerance floor, so the
        // clip parses with the root sum as the duration.
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f),
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1.00005f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f), 1f)))));

        var file = BhaLegendsFile.Read(bytes, "synthetic/tolerance-below.bha-legends");

        Assert.Equal(2, file.Tracks.Count);
        Assert.Equal(1.0, file.Duration);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void TrackJustAboveTolerance_FailsUnsupportedTimelineSumMismatch()
    {
        // The child track outlasts the root by the f32 distance of 1.0002f
        // (2.00e-4 s widened), above the 1e-4 relative tolerance floor, so the
        // read refuses the clip as unsupported.
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f),
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1.0002f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f), 1f)))));

        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => BhaLegendsFile.Read(bytes, GoldenPath));
        Assert.Equal("timeline_sum_mismatch", exception.Reason);
        Assert.Contains(
            "Root track key sum 1 is exceeded by track 1 key sum 1.0002000331878662 by more than the 0.00010002000331878663 s tolerance",
            exception.Message);
    }

    [Fact]
    public void TimelineSumWithinTolerance_ParsesWithRootDuration()
    {
        // The child track is longer than the root by roughly 4.8e-7 s of f32
        // rounding, inside the 1e-4 tolerance; the root sum stays the exposed
        // duration.
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f),
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1.0000005f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f), 1f)))));

        var file = BhaLegendsFile.Read(bytes, "synthetic/tolerance.bha-legends");

        Assert.Equal(2, file.Tracks.Count);
        Assert.Equal(1.0, file.Duration);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void MultiRootTrackTree_FailsUnsupportedWithoutPartialImport()
    {
        var first = SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f)),
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f))));
        var second = SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f), 1f)));
        var bytes = SyntheticBhaLegendsBuilder.Clip(first, second);

        // The first tree is well formed, but the read throws instead of
        // importing it as a partial single-root clip.
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => BhaLegendsFile.Read(bytes, "synthetic/multi-root.bha-legends"));
        Assert.Equal("multi_root_track_tree", exception.Reason);
        Assert.Equal(SyntheticBhaLegendsBuilder.RootChunkId, exception.ChunkId);
        Assert.Equal(0L, exception.ChunkOffset);
        Assert.Equal("/0", exception.ChunkPath);
        Assert.Equal("synthetic/multi-root.bha-legends", exception.FilePath);
        Assert.Contains("2 chunk 8 track trees", exception.Message);
        Assert.Contains("2, 1", exception.Message);
    }

    [Fact]
    public void MultiRootClassificationPrecedesTrackValidation()
    {
        // The second root tree is malformed (no keys child), but the
        // root-level multi-root check runs before any tree is parsed.
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f))),
            SyntheticBhaLegendsBuilder.Track());

        AssertClassified<BigHugeGamesUnsupportedException>(bytes, "multi_root_track_tree");
    }

    [Fact]
    public void RecognizedKeysChunkBesideTrackTree_FailsUnsupportedRootChildUnexpected()
    {
        // A chunk 7 sibling of the track tree is well formed but has no root
        // meaning; the read throws instead of importing the track tree while
        // silently ignoring the sibling.
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f))),
            SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)));

        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(() => BhaLegendsFile.Read(bytes, "synthetic/root-sibling.bha-legends"));
        Assert.Equal("root_child_unexpected", exception.Reason);
        Assert.Equal(SyntheticBhaLegendsBuilder.KeysChunkId, exception.ChunkId);
        Assert.Equal("/0/7[1]", exception.ChunkPath);
        Assert.Contains("id 7", exception.Message);
    }

    [Fact]
    public void KeyFlagsAfterChildTrack_FailsTrackChildrenInvalid()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f)),
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f))),
            SyntheticBhaLegendsBuilder.KeyFlags(1)));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "track_children_invalid");
        Assert.Equal(SyntheticBhaLegendsBuilder.KeyFlagsChunkId, exception.ChunkId);
        Assert.Equal("/0/8[0]/130[2]", exception.ChunkPath);
    }

    [Fact]
    public void DuplicateKeyFlags_FailsTrackChildrenInvalid()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f)),
            SyntheticBhaLegendsBuilder.KeyFlags(3),
            SyntheticBhaLegendsBuilder.KeyFlags(3)));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "track_children_invalid");
        Assert.Equal(SyntheticBhaLegendsBuilder.KeyFlagsChunkId, exception.ChunkId);
        Assert.Equal("/0/8[0]/130[2]", exception.ChunkPath);
    }

    [Fact]
    public void KeyFlagsWithoutLeadingKeysChunk_FailsTrackChildrenInvalid()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.KeyFlags(3),
            SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f))));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "track_children_invalid");
    }

    [Fact]
    public void TrackWithoutLeadingKeysChunk_FailsTrackChildrenInvalid()
    {
        // The root track's first child is another track instead of keys.
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f)))));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "track_children_invalid");
    }

    [Fact]
    public void FlagCountMismatch_FailsFlagCountMismatch()
    {
        // Three counted keys but only two flag bytes: chunk 130 stores
        // exactly one flag byte per key.
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Keys(3, Records(SyntheticRootThreeKeys())),
            SyntheticBhaLegendsBuilder.KeyFlags(3, 1)));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "flag_count_mismatch");
        Assert.Equal(SyntheticBhaLegendsBuilder.KeyFlagsChunkId, exception.ChunkId);
        Assert.Equal("/0/8[0]/130[1]", exception.ChunkPath);
        Assert.Contains("2 flag bytes for 3 keys", exception.Message);
    }

    [Fact]
    public void EmptyTracks_AreReadableAtParseLayer()
    {
        // Zero-count keys chunks and a zero-byte flag block are structurally
        // valid, so the parse layer reads them; conversion evidence decides
        // whether an empty clip is meaningful.
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Keys(0),
            SyntheticBhaLegendsBuilder.KeyFlags(),
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(0))));
        var file = BhaLegendsFile.Read(bytes, "synthetic/empty.bha-legends");

        Assert.Equal(2, file.Tracks.Count);
        Assert.All(file.Tracks, track => Assert.Empty(track.Keys));
        Assert.All(file.Tracks, track => Assert.Empty(track.Flags));
        Assert.Equal(0.0, file.Duration);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void ExtraKeyRecordsPastDeclaredCount_AreIgnoredAndReported()
    {
        // The child track declares 2 keys but carries 3 records; the extra
        // record's 10.0 duration would break the timeline check if it were
        // counted, so a successful read proves the extra record was excluded.
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f),
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(
                    2,
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 1f, 0f), V(0f, 0f, 1f), 1f),
                    SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f),
                    SyntheticBhaLegendsBuilder.Key(10f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)))));

        var file = BhaLegendsFile.Read(bytes, GoldenPath);

        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("records_past_key_count", diagnostic.Reason);
        Assert.Equal(SyntheticBhaLegendsBuilder.KeysChunkId, diagnostic.ChunkId);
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
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(
            2,
            SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f),
            SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f),
            SyntheticBhaLegendsBuilder.Fill(10, 0xab))));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "records_partial_tail");
    }

    [Fact]
    public void NegativeKeyCount_FailsKeyCountInvalid()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(-7)));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "key_count_invalid");
    }

    [Fact]
    public void KeyCountOverrunsPayload_FailsCountOverrunsPayload()
    {
        // The count claims 1000 keys; one 36-byte record follows.
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(
            1000,
            SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f))));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "count_overruns_payload");
        Assert.Equal(SyntheticBhaLegendsBuilder.KeysChunkId, exception.ChunkId);
    }

    [Fact]
    public void KeysPayloadTooSmallForCount_FailsCountTruncated()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Chunk(SyntheticBhaLegendsBuilder.KeysChunkId, new byte[] { 0x06, 0x00 })));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "count_truncated");
    }

    [Theory]
    [InlineData(float.NaN, 0f, 0f)]
    [InlineData(0f, float.PositiveInfinity, 0f)]
    [InlineData(0f, 0f, float.NegativeInfinity)]
    public void NonFiniteKeyComponent_FailsNonFiniteValue(float durationComponent, float rotationComponent, float translationComponent)
    {
        var bytes = ClipWithSingleTrack(SyntheticBhaLegendsBuilder.Key(
            durationComponent,
            Q(0f, rotationComponent, 0f, 1f),
            V(translationComponent, 1f, 0f),
            1f));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "non_finite_value");
    }

    [Fact]
    public void NonFiniteKeyScale_FailsNonFiniteValue()
    {
        var bytes = ClipWithSingleTrack(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), float.PositiveInfinity));

        AssertClassified<BigHugeGamesMalformedException>(bytes, "non_finite_value");
    }

    [Fact]
    public void NegativeKeyDuration_FailsNegativeKeyDuration()
    {
        var bytes = ClipWithSingleTrack(SyntheticBhaLegendsBuilder.Key(-0.5f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "negative_key_duration");
        Assert.Equal(SyntheticBhaLegendsBuilder.KeysChunkId, exception.ChunkId);
        Assert.Equal("/0/8[0]/7[0]", exception.ChunkPath);
        Assert.Equal(GoldenPath, exception.FilePath);
    }

    [Fact]
    public void UnknownChunkInsideTrack_IsSkippedAndReported()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f)),
            SyntheticBhaLegendsBuilder.UnknownChunk(9, new byte[] { 1, 2, 3 }),
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 1f, 0f, 0f), V(0f, 1f, 0f), 1f)))));

        var file = BhaLegendsFile.Read(bytes, GoldenPath);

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
    public void UnknownChunkAtRoot_IsSkippedAndReported()
    {
        var bytes = SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f))),
            SyntheticBhaLegendsBuilder.UnknownChunk(9, SyntheticBhaLegendsBuilder.U32(0x1234)));

        var file = BhaLegendsFile.Read(bytes, GoldenPath);

        var diagnostic = Assert.Single(file.Diagnostics);
        Assert.Equal("unknown_chunk_skipped", diagnostic.Reason);
        Assert.Equal(9, diagnostic.ChunkId);
        Assert.Equal(12L, diagnostic.ChunkSize);
        Assert.Equal(64L, diagnostic.ChunkOffset);
        Assert.Equal("/0/9[1]", diagnostic.ChunkPath);
        Assert.Single(file.Tracks);
    }

    [Fact]
    public void FixedTwoKeyPose_RemainsExact()
    {
        // Measured clip roots are exactly this shape: an identity pose key
        // followed by a zero-duration terminal key with the same translation.
        var bytes = SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(
            SyntheticBhaLegendsBuilder.Keys(
                SyntheticBhaLegendsBuilder.Key(0.5f, Q(0f, 0f, 0f, 1f), V(30.3f, 0f, 10.6f), 1f),
                SyntheticBhaLegendsBuilder.Key(0f, Q(0f, 0f, 0f, 1f), V(30.3f, 0f, 10.6f), 1f)),
            SyntheticBhaLegendsBuilder.KeyFlags(3, 12)));
        var file = BhaLegendsFile.Read(bytes, "synthetic/two-key-pose.bha-legends");

        var track = Assert.Single(file.Tracks);
        Assert.Equal(2, track.Keys.Count);
        Assert.Equal(new byte[] { 3, 12 }, track.Flags.ToArray());

        Assert.Equal(0.5f, track.Keys[0].Duration);
        Assert.Equal(new Quaternion(0f, 0f, 0f, 1f), track.Keys[0].Rotation);
        Assert.Equal(new Vector3(30.3f, 0f, 10.6f), track.Keys[0].Translation);
        Assert.Equal(1f, track.Keys[0].Scale);

        Assert.Equal(0f, track.Keys[1].Duration);
        Assert.Equal(new Quaternion(0f, 0f, 0f, 1f), track.Keys[1].Rotation);
        Assert.Equal(new Vector3(30.3f, 0f, 10.6f), track.Keys[1].Translation);
        Assert.Equal(1f, track.Keys[1].Scale);

        Assert.Equal(0.5, file.Duration);
        Assert.Empty(file.Diagnostics);
    }

    [Fact]
    public void TrailingByteAfterRoot_FailsCoverageMismatch()
    {
        var bytes = SyntheticBhaLegendsBuilder.Concat(BuildGoldenFile(), new byte[] { 0xab });

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "coverage_mismatch");
        Assert.Equal(SyntheticBhaLegendsBuilder.RootChunkId, exception.ChunkId);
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

    [Fact]
    public void RootChunkIdNotZero_FailsRootChunkInvalid()
    {
        // Id 20 is outside the required BHA ids, so the payload resolver does
        // not reinterpret the root extent.
        var bytes = SyntheticBhaLegendsBuilder.Chunk(
            20,
            Array.Empty<byte>(),
            SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(SyntheticBhaLegendsBuilder.Key(1f, Q(0f, 0f, 0f, 1f), V(1f, 0f, 0f), 1f))));

        var exception = AssertClassified<BigHugeGamesMalformedException>(bytes, "root_chunk_invalid");
        Assert.Equal(20, exception.ChunkId);
    }

    [Fact]
    public void RootWithoutTrackTree_FailsRootChildrenInvalid()
    {
        AssertClassified<BigHugeGamesMalformedException>(SyntheticBhaLegendsBuilder.Clip(), "root_children_invalid");
    }

    private static GoldenKey[] SyntheticRootThreeKeys() => new[]
    {
        new GoldenKey(0.25f, new Quaternion(0f, 0f, 0f, 1f), new Vector3(1f, 0f, 0f), 1f),
        new GoldenKey(0.25f, new Quaternion(0f, 1f, 0f, 0f), new Vector3(0f, 1f, 0f), 1f),
        new GoldenKey(0.5f, new Quaternion(0f, 0f, 1f, 0f), new Vector3(0f, 0f, 1f), 1f),
    };

    private static byte[] BuildGoldenFile()
    {
        // Preorder: track 0 (root, flags 1 2 3) -> tracks 1 and 2; track 2
        // carries flags 12. Child counts 2, 0, 0.
        return SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.ContainerChunk(7, "bha-legends-synthetic"),
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(Records(GoldenRootKeys)),
                SyntheticBhaLegendsBuilder.KeyFlags(GoldenRootFlags),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(Records(GoldenTrack1Keys))),
                SyntheticBhaLegendsBuilder.Track(
                    SyntheticBhaLegendsBuilder.Keys(Records(GoldenTrack2Keys)),
                    SyntheticBhaLegendsBuilder.KeyFlags(GoldenTrack2Flags))));
    }

    private static BhaLegendsFile ReadGolden()
    {
        return BhaLegendsFile.Read(BuildGoldenFile(), GoldenPath);
    }

    private static byte[][] Records(GoldenKey[] keys)
        => keys.Select(key => SyntheticBhaLegendsBuilder.Key(key.Duration, key.Rotation, key.Translation, key.Scale)).ToArray();

    private static byte[] ClipWithSingleTrack(params byte[][] keysRecords)
        => SyntheticBhaLegendsBuilder.Clip(SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(keysRecords)));

    private static void AssertKeys(BhaLegendsTrack track, GoldenKey[] expected)
    {
        Assert.Equal(expected.Length, track.Keys.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            var key = track.Keys[i];
            Assert.Equal(expected[i].Duration, key.Duration);
            Assert.Equal(expected[i].Rotation, key.Rotation);
            Assert.Equal(expected[i].Translation, key.Translation);
            Assert.Equal(expected[i].Scale, key.Scale);
        }
    }

    private static Quaternion Q(float x, float y, float z, float w) => new(x, y, z, w);

    private static Vector3 V(float x, float y, float z) => new(x, y, z);

    private static T AssertClassified<T>(byte[] bytes, string reason)
        where T : BigHugeGamesChunkException
    {
        var exception = Assert.Throws<T>(() => BhaLegendsFile.Read(bytes, GoldenPath));
        Assert.Equal(reason, exception.Reason);
        return exception;
    }

    private readonly record struct GoldenKey(float Duration, Quaternion Rotation, Vector3 Translation, float Scale);
}
