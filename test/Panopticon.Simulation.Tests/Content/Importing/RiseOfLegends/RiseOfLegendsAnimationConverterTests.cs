using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Converter tests over wholly synthetic in-memory BHA and BH3 fixtures; no installed game file
/// participates and no asset is committed. Expected channel values are independent hand-written
/// literals, and composed matrices use the runtime product
/// <c>AnimatedOffset.Matrix * bind.Matrix</c> via <see cref="Transform"/>. The composition is the
/// verified shared RoN reading, while key times follow the measured Legends interval reading
/// (each duration is the interval to the next key, key 0 at t=0), which differs from RoN; these
/// tests pin the implemented conventions and do not assert an installed capture.
/// </summary>
public sealed class RiseOfLegendsAnimationConverterTests
{
    private const string ClipPath = "synthetic/clip.bha-legends";
    private const string ModelPath = "synthetic/model.bh3-legends";
    private const string OverLimitModelPath = "synthetic/static_only.bh3-legends";

    // Hand-written literal of RiseOfLegendsModelImporter.LegendsToEngineScale. Kept here so that a
    // changed constant fails these tests instead of silently passing.
    private const float CalibrationScale = 0.012571f;

    // Rotated target root bind: 90 degrees about Z, with a non-axis translation.
    private static readonly Quaternion RootBindStored = new(0f, 0f, 0.70710678f, 0.70710678f);
    private static readonly Vector3 RootBindTranslation = new(3f, -2f, 5f);

    private static readonly Quaternion StoredIdentity = new(0f, 0f, 0f, 1f);

    // Golden three-track branching clip. The root carries two keys whose durations 0.5 and 0.25
    // sum to 0.75, and each single-key child carries one 0.75 key, so every track sum is 0.75
    // and the BHA root timeline check passes. The root rotation (1, 1, 1, 1) is deliberately
    // non-unit. The tree branches so every source parent name equals its target parent name:
    // only re-parented attachment tracks are re-derived, and this fixture pins plain mapping.
    private static readonly KeySpec[] GoldenRootKeys =
    {
        new(0.5f, new Quaternion(1f, 1f, 1f, 1f), new Vector3(0.5f, -1f, 2f), 1.5f),
        new(0.25f, new Quaternion(0f, 0.6f, 0f, 0.8f), new Vector3(-1.5f, 0.25f, 4f), 0.75f),
    };

    private static readonly KeySpec[] GoldenArmKeys =
    {
        new(0.75f, StoredIdentity, new Vector3(0.3f, -0.7f, 1.1f), 1.25f),
    };

    private static readonly KeySpec[] GoldenLegKeys =
    {
        new(0.75f, StoredIdentity, new Vector3(5f, 6f, 7f), 2f),
    };

    private static readonly byte[] GoldenRootFlags = { 1, 2 };
    private static readonly byte[] GoldenZeroFlags = { 0 };

    private static readonly int[] ChainThreeCounts = { 1, 1, 0 };
    private static readonly int[] BranchThreeCounts = { 2, 0, 0 };
    private static readonly int[] ChainTwoCounts = { 1, 0 };

    private static readonly ImportedAnimationChannelType[] TrsChannelTypes =
    {
        ImportedAnimationChannelType.Quaternion,
        ImportedAnimationChannelType.TranslationX,
        ImportedAnimationChannelType.TranslationY,
        ImportedAnimationChannelType.TranslationZ,
        ImportedAnimationChannelType.Scale,
    };

    [Fact]
    public void Golden_MultiTrack_MapsToTargetDirectIndices_WhenNamesReorder()
    {
        // Source chain root$$$ -> arm -> leg against a branching target whose preorder order puts
        // leg at bone 1 and arm at bone 2: the channels must carry target indices, not source ones.
        var animation = ConvertGolden(unitScale: 1.15f);

        Assert.Equal(15, animation.Channels.Count);
        Assert.All(animation.Channels, channel => Assert.Equal(ImportedAnimationTargetKind.DirectIndex, channel.Target.Kind));

        foreach (var type in TrsChannelTypes)
        {
            _ = Channel(animation, 0, type);
            _ = Channel(animation, 1, type);
            _ = Channel(animation, 2, type);
        }

        // The arm track (source index 1) lands on target bone 2, the leg track (source index 2) on
        // target bone 1; the expected translations are the independent fixture literals.
        Assert.Equal(0.3f, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(5f, Channel(animation, 1, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
    }

    [Fact]
    public void Golden_ChannelValues_AreIndependentLiterals()
    {
        var animation = ConvertGolden(unitScale: 1.15f);

        // Interval-to-next key times: key 0 sits at t=0, key 1 at the exact
        // 0.5 s first duration, and the clip duration stays the 0.75 s root
        // sum of both durations.
        var times = Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes.Select(key => key.Time).ToArray();
        Assert.Equal(new[] { TimeSpan.Zero, TimeSpan.FromTicks(5_000_000) }, times);
        Assert.Equal(TimeSpan.FromTicks(7_500_000), animation.Duration);

        // Normalized in double precision, conjugated, and Y-reflected: (1, 1, 1, 1) becomes
        // (0.5, -0.5, 0.5, 0.5); the 0.6/0.8 key conjugates to (0, -0.6, 0, 0.8) and reflects
        // to itself.
        Assert.Equal(new Quaternion(0.5f, -0.5f, 0.5f, 0.5f), Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes[0].QuaternionValue);
        Assert.Equal(new Quaternion(0f, -0.6f, 0f, 0.8f), Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes[1].QuaternionValue);

        // Y-reflected translation, untouched by unitScale 1.15.
        Assert.Equal(0.5f, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(1f, Channel(animation, 0, ImportedAnimationChannelType.TranslationY).Keyframes[0].FloatValue);
        Assert.Equal(2f, Channel(animation, 0, ImportedAnimationChannelType.TranslationZ).Keyframes[0].FloatValue);
        Assert.Equal(-1.5f, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[1].FloatValue);
        Assert.Equal(-0.25f, Channel(animation, 0, ImportedAnimationChannelType.TranslationY).Keyframes[1].FloatValue);
        Assert.Equal(4f, Channel(animation, 0, ImportedAnimationChannelType.TranslationZ).Keyframes[1].FloatValue);

        // Non-1 trailing scales survive as a Scale channel beside the quaternion and translations.
        Assert.Equal(1.5f, Channel(animation, 0, ImportedAnimationChannelType.Scale).Keyframes[0].FloatValue);
        Assert.Equal(0.75f, Channel(animation, 0, ImportedAnimationChannelType.Scale).Keyframes[1].FloatValue);
        Assert.Equal(1.25f, Channel(animation, 2, ImportedAnimationChannelType.Scale).Keyframes[0].FloatValue);
        Assert.Equal(2f, Channel(animation, 1, ImportedAnimationChannelType.Scale).Keyframes[0].FloatValue);
    }

    [Fact]
    public void Chunk130Flags_NeverDropKeysOrChangeInterpolation()
    {
        // The root flags claim changed channels and the arm track's single flag byte claims none;
        // every key must still be emitted and every channel must stay linear.
        var animation = ConvertGolden(unitScale: 1f);

        Assert.Equal(2, Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes.Count);
        Assert.Equal(ImportedAnimationInterpolation.Linear, Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Interpolation);
        Assert.Equal(
            new[] { TimeSpan.Zero },
            Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes.Select(key => key.Time).ToArray());
        Assert.Equal(ImportedAnimationInterpolation.Linear, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Interpolation);
    }

    [Fact]
    public void RootSpellingDifference_MapsRootByPosition()
    {
        // Clip roots spell "root$$$" and model roots "root $$$"; the root maps 0 -> 0 by preorder
        // position, so the conversion succeeds where a name match would fail.
        var animation = ConvertGolden(unitScale: 1f);

        foreach (var type in TrsChannelTypes)
        {
            var times = Channel(animation, 0, type).Keyframes.Select(key => key.Time).ToArray();
            Assert.Equal(new[] { TimeSpan.Zero, TimeSpan.FromTicks(5_000_000) }, times);
        }

        Assert.Equal(0.5f, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
    }

    [Fact]
    public void SameSourceAndTargetObject_MapsDuplicateNamesDirectly()
    {
        // One file object as source and target maps every track to its own index, so repeated
        // names stay direct-indexed instead of collapsing onto the first name match.
        var model = Bh3LegendsFile.Read(ModelBytes(ChainThreeCounts, new[] { "root$$$", "dup", "dup" }, ThreeBoneRanges()), ModelPath);
        var clip = BhaLegendsFile.Read(Clip(Track(
            SingleIdentityKeys(10f),
            null,
            Track(SingleIdentityKeys(20f), null, Track(SingleIdentityKeys(30f), null)))), ClipPath);

        var animation = RiseOfLegendsAnimationConverter.Convert(clip, model, model, "synthetic", 1f);

        Assert.Equal(15, animation.Channels.Count);
        Assert.Equal(10f, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(20f, Channel(animation, 1, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(30f, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
    }

    [Fact]
    public void TwoKeyPose_IsExactAtIntervalKeyTimes()
    {
        // A fixed two-key pose: each key sits at the sum of the durations before it, so the
        // first key lands exactly at t=0 and the second at the 0.5 s first duration, never on
        // an assumed fps grid. 0.5 s is exactly 5,000,000 ticks.
        var animation = ConvertGolden(unitScale: 1f);

        foreach (var type in TrsChannelTypes)
        {
            var times = Channel(animation, 0, type).Keyframes.Select(key => key.Time).ToArray();
            Assert.Equal(new[] { TimeSpan.Zero, TimeSpan.FromTicks(5_000_000) }, times);
        }
    }

    [Fact]
    public void NonUniformDurations_PlaceKeysAtIntervalStartsAndKeepDuration()
    {
        // The measured walk shape [0.5, 0.25, 0]: key 0 sits at t=0, key 1 at the 0.5 s first
        // interval, and the terminal zero-duration key at the 0.75 s sum of the previous two;
        // the clip duration stays the 0.75 s root sum.
        var rootKeys = new[]
        {
            new KeySpec(0.5f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f),
            new KeySpec(0.25f, StoredIdentity, new Vector3(4f, 5f, 6f), 1f),
            new KeySpec(0f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f),
        };
        var childKeys = new[] { new KeySpec(0.75f, StoredIdentity, new Vector3(7f, 8f, 9f), 1f) };
        var clip = BhaLegendsFile.Read(Clip(Track(rootKeys, null, Track(childKeys, null))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root$$$", "arm" }, TwoBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root $$$", "arm" }, TwoBoneRanges()), ModelPath);

        var animation = RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f);

        var times = Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes.Select(key => key.Time).ToArray();
        Assert.Equal(new[] { TimeSpan.Zero, TimeSpan.FromTicks(5_000_000), TimeSpan.FromTicks(7_500_000) }, times);
        Assert.Equal(TimeSpan.FromTicks(7_500_000), animation.Duration);
    }

    [Fact]
    public void StaticTwoKeyPose_SpansTheClipInsteadOfCollapsing()
    {
        // The measured static pose storage [clipLength, 0]: the two keys sit at t=0 and at the
        // exact 0.75 s clip length, not both at the end of the clip.
        var rootKeys = new[]
        {
            new KeySpec(0.75f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f),
            new KeySpec(0f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f),
        };
        var childKeys = new[] { new KeySpec(0.75f, StoredIdentity, new Vector3(7f, 8f, 9f), 1f) };
        var clip = BhaLegendsFile.Read(Clip(Track(rootKeys, null, Track(childKeys, null))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root$$$", "arm" }, TwoBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root $$$", "arm" }, TwoBoneRanges()), ModelPath);

        var animation = RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f);

        var times = Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes.Select(key => key.Time).ToArray();
        Assert.Equal(new[] { TimeSpan.Zero, TimeSpan.FromTicks(7_500_000) }, times);
        Assert.Equal(TimeSpan.FromTicks(7_500_000), animation.Duration);
    }

    [Fact]
    public void Convert_TopologyCountMismatch_ThrowsBeforeAnyChannel()
    {
        // Four tracks against a three-bone source model: topology fails before any mapping or
        // channel work, so nothing partial can exist.
        var clip = BhaLegendsFile.Read(Clip(Track(
            SingleIdentityKeys(),
            null,
            Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null))))), ClipPath);
        var source = Bh3LegendsFile.Read(SourceChainThreeModel(), ModelPath);
        var target = Bh3LegendsFile.Read(TargetBranchThreeModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsTopologyValidator.TopologyMismatchReason, exception.Reason);
    }

    [Fact]
    public void Convert_ParentSequenceMismatch_ThrowsBeforeAnyChannel()
    {
        // Equal three-node counts, but the chain clip's parent sequence differs from the branching
        // source model at preorder index 2 (track parent 1 versus bone parent 0).
        var clip = BhaLegendsFile.Read(Clip(Track(
            SingleIdentityKeys(),
            null,
            Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null)))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(BranchThreeCounts, new[] { "root$$$", "arm", "leg" }, ThreeBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(TargetBranchThreeModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsTopologyValidator.TopologyMismatchReason, exception.Reason);
        Assert.Contains("first differing preorder index", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingTargetName_ThrowsTargetMissing()
    {
        var clip = BhaLegendsFile.Read(Clip(Track(
            SingleIdentityKeys(),
            null,
            Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null)))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainThreeCounts, new[] { "root$$$", "arm", "tail" }, ThreeBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root $$$", "arm" }, TwoBoneRanges()), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.TargetMissingReason, exception.Reason);
        Assert.Contains("tail", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MultipleTargetMatches_ThrowTargetAmbiguous()
    {
        var clip = BhaLegendsFile.Read(Clip(Track(
            SingleIdentityKeys(),
            null,
            Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null)))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainThreeCounts, new[] { "root$$$", "arm", "leg" }, ThreeBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(BranchThreeCounts, new[] { "root $$$", "arm", "arm" }, ThreeBoneRanges()), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.TargetAmbiguousReason, exception.Reason);
        Assert.Contains("matches 2 target bones", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateMappedTracks_ThrowTargetAmbiguous()
    {
        // Two distinct source bones that differ only in case both match the single target bone, so
        // both would drive one bone's channels; the retarget is refused.
        var clip = BhaLegendsFile.Read(Clip(Track(
            SingleIdentityKeys(),
            null,
            Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null)))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainThreeCounts, new[] { "root$$$", "arm", "ARM" }, ThreeBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root $$$", "arm" }, TwoBoneRanges()), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.TargetAmbiguousReason, exception.Reason);
        Assert.Contains("tracks 1 and 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyTrack_ThrowsClassifiedWithoutChannels()
    {
        var clip = BhaLegendsFile.Read(Clip(Track(SingleIdentityKeys(), null, Track(Array.Empty<KeySpec>(), null))), ClipPath);
        var source = Bh3LegendsFile.Read(TwoBoneSourceModel(), ModelPath);
        var target = Bh3LegendsFile.Read(TwoBoneTargetModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.TrackEmptyReason, exception.Reason);
    }

    [Fact]
    public void DegenerateRotation_ThrowsClassified()
    {
        var degenerate = new[] { new KeySpec(1f, new Quaternion(0f, 0f, 0f, 0f), new Vector3(1f, 2f, 3f), 1f) };
        var clip = BhaLegendsFile.Read(Clip(Track(degenerate, null, Track(SingleIdentityKeys(), null))), ClipPath);
        var source = Bh3LegendsFile.Read(TwoBoneSourceModel(), ModelPath);
        var target = Bh3LegendsFile.Read(TwoBoneTargetModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.KeyRotationInvalidReason, exception.Reason);
    }

    [Theory]
    [InlineData(float.NaN, 0f, 0f, 1f)]
    [InlineData(0f, float.PositiveInfinity, 0f, 0f)]
    [InlineData(0f, 0f, float.NegativeInfinity, 1f)]
    public void NonFiniteRotation_RejectedByReaderBeforeConversion(float x, float y, float z, float w)
    {
        // BhaLegendsFile.Read rejects non-finite key values (reason non_finite_value), so the
        // converter's own check is a second line of defence the public reader path never reaches.
        var nonFinite = new[] { new KeySpec(1f, new Quaternion(x, y, z, w), new Vector3(1f, 2f, 3f), 1f) };

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => BhaLegendsFile.Read(Clip(Track(nonFinite, null, Track(SingleIdentityKeys(), null))), ClipPath));
        Assert.Equal("non_finite_value", exception.Reason);
    }

    [Theory]
    [InlineData(float.NaN, 0.70710678f, 0f)]
    [InlineData(0f, 0f, float.PositiveInfinity)]
    public void NonFiniteTranslation_RejectedByReaderBeforeConversion(float x, float y, float z)
    {
        var nonFinite = new[] { new KeySpec(1f, StoredIdentity, new Vector3(x, y, z), 1f) };

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => BhaLegendsFile.Read(Clip(Track(nonFinite, null, Track(SingleIdentityKeys(), null))), ClipPath));
        Assert.Equal("non_finite_value", exception.Reason);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-2f)]
    public void NonPositiveScale_ThrowsClassified(float scale)
    {
        var badScale = new[] { new KeySpec(1f, StoredIdentity, new Vector3(1f, 2f, 3f), scale) };
        var clip = BhaLegendsFile.Read(Clip(Track(badScale, null, Track(SingleIdentityKeys(), null))), ClipPath);
        var source = Bh3LegendsFile.Read(TwoBoneSourceModel(), ModelPath);
        var target = Bh3LegendsFile.Read(TwoBoneTargetModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.KeyScaleInvalidReason, exception.Reason);
    }

    [Fact]
    public void NonFiniteScale_RejectedByReaderBeforeConversion()
    {
        var nonFinite = new[] { new KeySpec(1f, StoredIdentity, new Vector3(1f, 2f, 3f), float.PositiveInfinity) };

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => BhaLegendsFile.Read(Clip(Track(nonFinite, null, Track(SingleIdentityKeys(), null))), ClipPath));
        Assert.Equal("non_finite_value", exception.Reason);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void InvalidUnitScale_Throws(float unitScale)
    {
        var clip = BhaLegendsFile.Read(Clip(Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null))), ClipPath);
        var source = Bh3LegendsFile.Read(SourceChainThreeModel(), ModelPath);
        var target = Bh3LegendsFile.Read(TargetBranchThreeModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", unitScale));
        Assert.Equal(RiseOfLegendsAnimationConverter.UnitScaleInvalidReason, exception.Reason);
    }

    [Fact]
    public void UnrepresentableSingleKeyTime_ThrowsBeforeAnyChannel()
    {
        // A finite key duration of 1e20 s makes the accumulated total and the clip duration
        // 1e27 ticks: not a TimeSpan; the key itself sits at t=0. Root and child carry matching
        // sums, so the BHA reader accepts the clip and the converter refuses it before any
        // channel exists.
        var huge = new[] { new KeySpec(1e20f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f) };
        var clip = BhaLegendsFile.Read(Clip(Track(huge, null, Track(huge, null))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root$$$", "arm" }, TwoBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root $$$", "arm" }, TwoBoneRanges()), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.TimeUnrepresentableReason, exception.Reason);
    }

    [Fact]
    public void UnrepresentableCumulativeTime_ThrowsEvenWhenEachKeyFits()
    {
        // Each key time (t=0 and the 9e11 s first duration, 9e18 < 2^63 ticks) fits, but the
        // accumulated sum of both durations (1.8e12 s, 1.8e19 ticks) does not, and that same sum
        // is the clip duration. Root and child sums match, so the reader accepts the clip.
        var rootKeys = new[]
        {
            new KeySpec(9e11f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f),
            new KeySpec(9e11f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f),
        };
        var childKeys = new[] { new KeySpec(1.8e12f, StoredIdentity, new Vector3(1f, 2f, 3f), 1f) };
        var clip = BhaLegendsFile.Read(Clip(Track(rootKeys, null, Track(childKeys, null))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root$$$", "arm" }, TwoBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root $$$", "arm" }, TwoBoneRanges()), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.TimeUnrepresentableReason, exception.Reason);
    }

    [Fact]
    public void RootOffsetTranslation_ScaledExactlyOnce_ByBindComposition()
    {
        // Stored offset (2, -1, 0.5) on the root, identity rotation. The stored value crosses the
        // Y-reflection boundary once into the channel (2, 1, 0.5), and the root bind imports as
        // the reflected stored bind (rotation TransformRotation(Conjugate(RootBindStored)),
        // translation (3, 2, 5)). The root's scale carries unitScale times the
        // LegendsToEngineScale calibration once through composition; the channel itself must keep
        // the reflected raw magnitude, so a converter-side scaling would square it.
        var rootKeys = new[] { new KeySpec(1f, StoredIdentity, new Vector3(2f, -1f, 0.5f), 1f) };
        var clip = BhaLegendsFile.Read(Clip(Track(rootKeys, null, Track(SingleIdentityKeys(), null))), ClipPath);
        var source = Bh3LegendsFile.Read(ModelBytes(ChainTwoCounts, new[] { "root$$$", "arm" }, TwoBoneRanges()), ModelPath);
        var target = Bh3LegendsFile.Read(ModelBytes(
            ChainTwoCounts,
            new[] { "root $$$", "arm" },
            TwoBoneRanges(),
            RootBindStored,
            RootBindTranslation), ModelPath);

        var animation = RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1.15f);

        var channelTranslation = new Vector3(
            Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue,
            Channel(animation, 0, ImportedAnimationChannelType.TranslationY).Keyframes[0].FloatValue,
            Channel(animation, 0, ImportedAnimationChannelType.TranslationZ).Keyframes[0].FloatValue);
        Assert.Equal(new Vector3(2f, 1f, 0.5f), channelTranslation);

        // Expected root translation: rootScale * (reflected offset rotated by the reflected bind)
        // + rootScale * reflected bind translation; the reflected values are the independent
        // literals of the stored fixture inputs.
        var rootScale = 1.15f * CalibrationScale;
        var engineBindRotation = RiseOfLegendsCoordinates.TransformRotation(Quaternion.Conjugate(RootBindStored));
        var engineBindTranslation = RiseOfLegendsCoordinates.TransformPosition(RootBindTranslation);
        var expectedTranslation = rootScale
            * (Vector3.Transform(new Vector3(2f, 1f, 0.5f), engineBindRotation) + engineBindTranslation);
        var composed = ComposeChannels(
            animation, 0, 0, engineBindTranslation * rootScale, engineBindRotation, rootScale);
        AssertVectorClose(expectedTranslation, new Vector3(composed.M41, composed.M42, composed.M43));
    }

    [Fact]
    public void StaticOnlyTarget_IsRefusedUnsupported_ByConvert()
    {
        // A target over the four-bone blend limit imports static only and can never play the
        // result, so Convert refuses classified before any topology or channel work; no
        // ImportedAnimation exists afterwards. The source model is exempt.
        var clip = BhaLegendsFile.Read(Clip(Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null))), ClipPath);
        var source = Bh3LegendsFile.Read(SourceChainThreeModel(), ModelPath);
        var target = Bh3LegendsFile.Read(OverLimitTargetModel(), OverLimitModelPath);

        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(
            () => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", 1f));
        Assert.Equal(RiseOfLegendsAnimationConverter.SkinInfluenceLimitReason, exception.Reason);
        Assert.Contains(OverLimitModelPath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullOrEmptyArguments_Throw()
    {
        var clip = BhaLegendsFile.Read(Clip(Track(SingleIdentityKeys(), null, Track(SingleIdentityKeys(), null))), ClipPath);
        var source = Bh3LegendsFile.Read(SourceChainThreeModel(), ModelPath);
        var target = Bh3LegendsFile.Read(TargetBranchThreeModel(), ModelPath);

        Assert.Throws<ArgumentNullException>(() => RiseOfLegendsAnimationConverter.Convert(null!, source, target, "synthetic", 1f));
        Assert.Throws<ArgumentNullException>(() => RiseOfLegendsAnimationConverter.Convert(clip, null!, target, "synthetic", 1f));
        Assert.Throws<ArgumentNullException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, null!, "synthetic", 1f));
        Assert.Throws<ArgumentException>(() => RiseOfLegendsAnimationConverter.Convert(clip, source, target, "", 1f));
    }

    // ---- fixture composition ------------------------------------------------------------------

    private static ImportedAnimation ConvertGolden(float unitScale)
    {
        // The clip branches like both skeletons: the arm and leg tracks are siblings of the root,
        // so the reorder mapping is exercised without re-parenting any track.
        var clip = BhaLegendsFile.Read(Clip(Track(GoldenRootKeys, GoldenRootFlags, Track(GoldenArmKeys, GoldenZeroFlags), Track(GoldenLegKeys, null))), ClipPath);
        var source = Bh3LegendsFile.Read(SourceBranchThreeModel(), ModelPath);
        var target = Bh3LegendsFile.Read(TargetBranchThreeModel(), ModelPath);
        return RiseOfLegendsAnimationConverter.Convert(clip, source, target, "synthetic", unitScale);
    }

    /// <summary>Branching source root with arm at bone 1 and leg at bone 2, parents like the target.</summary>
    private static byte[] SourceBranchThreeModel()
        => ModelBytes(BranchThreeCounts, new[] { "root$$$", "arm", "leg" }, ThreeBoneRanges());

    /// <summary>Source chain root$$$ -&gt; arm -&gt; leg over three bones, for tests that convert chain clips.</summary>
    private static byte[] SourceChainThreeModel()
        => ModelBytes(ChainThreeCounts, new[] { "root$$$", "arm", "leg" }, ThreeBoneRanges());

    /// <summary>Target branching root with leg at bone 1 and arm at bone 2.</summary>
    private static byte[] TargetBranchThreeModel()
        => ModelBytes(BranchThreeCounts, new[] { "root $$$", "leg", "arm" }, ThreeBoneRanges());

    /// <summary>Two-bone source chain for two-track clips.</summary>
    private static byte[] TwoBoneSourceModel()
        => ModelBytes(ChainTwoCounts, new[] { "root$$$", "arm" }, TwoBoneRanges());

    /// <summary>
    /// A five-bone chain whose five skin entries all reference render vertex 0 with positive
    /// weights: over the four-bone blend limit, so the file imports static only.
    /// </summary>
    private static byte[] OverLimitTargetModel()
    {
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk([new Vector3(0.5f, 0f, 0f), new Vector3(1.5f, 0f, 0f), new Vector3(2.5f, 0f, 0f), new Vector3(3.5f, 0f, 0f), new Vector3(4.5f, 0f, 0f)]),
            SyntheticBh3LegendsBuilder.NormalsChunk([new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f), new Vector3(0f, 0f, 1f)]),
            SyntheticBh3LegendsBuilder.UvChunk([new Vector2(0f, 0f)]),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 0, 0),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk([0, 0, 0, 0, 0]),
            SyntheticBh3LegendsBuilder.SkinWeightChunk([0.2f, 0.2f, 0.2f, 0.2f, 0.2f]));
        var tree = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord("b4", 4, 1, StoredIdentity, new Vector3(0f, 0f, 1f), 1f, 0));
        for (var i = 3; i >= 0; i--)
        {
            tree = SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord($"b{i}", i, 1, StoredIdentity, new Vector3(0f, 0f, 1f), 1f, 0), tree);
        }

        return SyntheticBh3LegendsBuilder.Model(mesh, tree);
    }

    /// <summary>Two-bone target chain with the model root spelling.</summary>
    private static byte[] TwoBoneTargetModel()
        => ModelBytes(ChainTwoCounts, new[] { "root $$$", "arm" }, TwoBoneRanges());

    private static byte[] Clip(params byte[][] rootChildren)
        => SyntheticBhaLegendsBuilder.Clip(rootChildren);

    /// <summary>A track: its keys chunk first, then an optional flag byte block, then child tracks.</summary>
    private static byte[] Track(KeySpec[] keys, byte[]? flags, params byte[][] childTracks)
    {
        var children = new List<byte[]>(childTracks.Length + 2) { KeysChunk(keys) };
        if (flags is not null)
        {
            children.Add(SyntheticBhaLegendsBuilder.KeyFlags(flags));
        }

        children.AddRange(childTracks);
        return SyntheticBhaLegendsBuilder.Track(children.ToArray());
    }

    private static byte[] KeysChunk(KeySpec[] keys)
    {
        var records = new byte[keys.Length][];
        for (var i = 0; i < keys.Length; i++)
        {
            records[i] = SyntheticBhaLegendsBuilder.Key(keys[i].Duration, keys[i].Rotation, keys[i].Translation, keys[i].Scale);
        }

        return SyntheticBhaLegendsBuilder.Keys(keys.Length, records);
    }

    private static byte[] ModelBytes(
        int[] childCounts,
        string[] names,
        (int Start, int Count)[] ranges,
        Quaternion? rootRotation = null,
        Vector3? rootTranslation = null)
        => SyntheticBh3LegendsBuilder.Model(Mesh(6), BoneNodes(childCounts, names, ranges, 0, rootRotation, rootTranslation));

    private static byte[] BoneNodes(
        int[] childCounts,
        string[] names,
        (int Start, int Count)[] ranges,
        int index,
        Quaternion? rootRotation,
        Vector3? rootTranslation)
    {
        var rotation = index == 0 && rootRotation.HasValue ? rootRotation.Value : StoredIdentity;
        var translation = index == 0 && rootTranslation.HasValue ? rootTranslation.Value : new Vector3(0f, 0f, 1f);
        var children = new byte[childCounts[index] + 1][];
        children[0] = SyntheticBh3LegendsBuilder.BoneRecord(
            names[index],
            ranges[index].Start,
            ranges[index].Count,
            rotation,
            translation,
            1f,
            0);
        int next = index + 1;
        for (int i = 0; i < childCounts[index]; i++)
        {
            children[i + 1] = BoneNodes(childCounts, names, ranges, next, rootRotation, rootTranslation);
            next += SubtreeSize(childCounts, next);
        }

        return SyntheticBh3LegendsBuilder.BoneNode(children);
    }

    private static int SubtreeSize(int[] childCounts, int index)
    {
        int size = 1;
        int child = index + 1;
        for (int i = 0; i < childCounts[index]; i++)
        {
            int childSize = SubtreeSize(childCounts, child);
            size += childSize;
            child += childSize;
        }

        return size;
    }

    private static (int Start, int Count)[] ThreeBoneRanges() => new[] { (0, 2), (2, 2), (4, 2) };

    private static (int Start, int Count)[] TwoBoneRanges() => new[] { (0, 3), (3, 3) };

    private static byte[] Mesh(int skinEntryCount)
    {
        var positions = new Vector3[skinEntryCount];
        var normals = new Vector3[skinEntryCount];
        var textureCoordinates = new Vector2[skinEntryCount];
        for (int i = 0; i < skinEntryCount; i++)
        {
            positions[i] = new Vector3(i + 0.5f, -i - 1.5f, (2 * i) - 3f);
            normals[i] = new Vector3(0f, 0f, 1f);
            textureCoordinates[i] = new Vector2(i * 0.25f, 1f - (i * 0.125f));
        }

        return SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(positions),
            SyntheticBh3LegendsBuilder.NormalsChunk(normals),
            SyntheticBh3LegendsBuilder.UvChunk(textureCoordinates),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 0, 2, 1));
    }

    // ---- shared expectation helpers -----------------------------------------------------------

    private static KeySpec[] SingleIdentityKeys(float translationX = 1f)
        => new[] { new KeySpec(1f, StoredIdentity, new Vector3(translationX, 2f, 3f), 1f) };

    /// <summary>
    /// Runtime composition from the channels (offset) and the bind, as the engine does:
    /// <c>AnimatedOffset.Matrix * bind.Matrix</c>.
    /// </summary>
    private static Matrix4x4 ComposeChannels(
        ImportedAnimation animation, int bone, int keyIndex,
        Vector3 bindTranslation, Quaternion bindRotation, float bindScale)
    {
        var offsetRotation = Channel(animation, bone, ImportedAnimationChannelType.Quaternion).Keyframes[keyIndex].QuaternionValue;
        var offsetTranslation = new Vector3(
            Channel(animation, bone, ImportedAnimationChannelType.TranslationX).Keyframes[keyIndex].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationY).Keyframes[keyIndex].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationZ).Keyframes[keyIndex].FloatValue);

        var offset = new Transform(offsetTranslation, offsetRotation, 1f).Matrix;
        var bind = new Transform(bindTranslation, bindRotation, bindScale).Matrix;
        return offset * bind;
    }

    private static void AssertVectorClose(Vector3 expected, Vector3 actual)
    {
        Assert.True(MathF.Abs(expected.X - actual.X) <= 1e-4f * MathF.Max(1f, MathF.Abs(expected.X)), $"X expected {expected.X} but was {actual.X}.");
        Assert.True(MathF.Abs(expected.Y - actual.Y) <= 1e-4f * MathF.Max(1f, MathF.Abs(expected.Y)), $"Y expected {expected.Y} but was {actual.Y}.");
        Assert.True(MathF.Abs(expected.Z - actual.Z) <= 1e-4f * MathF.Max(1f, MathF.Abs(expected.Z)), $"Z expected {expected.Z} but was {actual.Z}.");
    }

    private static ImportedAnimationChannel Channel(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => animation.Channels.Single(channel =>
            channel.Target.Kind == ImportedAnimationTargetKind.DirectIndex
            && channel.Target.DirectIndex == bone
            && channel.ChannelType == type);
}

/// <summary>A stored Legends BHA key: per-key duration, rotation, raw translation, trailing uniform scale.</summary>
internal readonly record struct KeySpec(float Duration, Quaternion Rotation, Vector3 Translation, float Scale);
