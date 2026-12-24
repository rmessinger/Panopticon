using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.FileFormats.BigHugeGames;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Converter tests over wholly synthetic in-memory BHA and BH3 fixtures; no installed game file
/// participates and no asset is committed. Expected local poses are derived in this file from the
/// stored source values (<see cref="ExpectedLocal"/>), separately from the converter. Composed
/// matrices use the runtime product <c>AnimatedOffset.Matrix * bind.Matrix</c> via <see cref="Transform"/>.
/// The composition and time convention are inferred from the pinned reference, not proven about the
/// game; these tests pin the implemented convention and do not assert that it matches the game.
/// </summary>
public sealed class RonAnimationConverterTests
{
    private const string ClipPath = "synthetic/clip.bha";
    private const string ModelPath = "synthetic/model.bh3";

    // Hand-written literal of RonModelImporter.RonToEngineScale. Kept here so that a changed
    // constant fails these tests instead of silently passing.
    private const float CalibrationScale = 0.103404f;

    // Rotated root bind: 90 degrees about Z, with a non-axis translation.
    private static readonly Quaternion RootBindStored = new(0f, 0f, 0.70710678f, 0.70710678f);
    private static readonly Vector3 RootBindTranslation = new(3f, -2f, 5f);

    // Child bind: 30 degrees about X, with its own translation.
    private static readonly Quaternion ChildBindStored = new(0.25881905f, 0f, 0f, 0.96592583f);
    private static readonly Vector3 ChildBindTranslation = new(1f, 2f, 0f);

    private static readonly KeySpec[] RootKeys =
    {
        new(0.5f, new Quaternion(0.6f, 0f, 0f, 0.8f), new Vector3(0.5f, -1f, 2f)),
        // Non-unit rotation: must be normalized before inversion.
        new(0.25f, new Quaternion(1f, 1f, 1f, 1f), new Vector3(-1.5f, 0.25f, 4f)),
        new(0.25f, new Quaternion(0f, 0.6f, 0f, 0.8f), new Vector3(2f, 2f, -2f)),
    };

    private static readonly KeySpec[] ChildKeys =
    {
        new(0.75f, new Quaternion(0f, 0f, 0.38268343f, 0.92387953f), new Vector3(0.3f, -0.7f, 1.1f)),
    };

    [Fact]
    public void RotatedBindTranslatedRoot_ChannelsComposeToDerivedLocalPose()
    {
        var animation = ConvertClip(RootKeys, ChildKeys, unitScale: 1.15f);

        // Two bones, four channels each, every channel direct-indexed.
        Assert.Equal(8, animation.Channels.Count);
        Assert.All(animation.Channels, channel => Assert.Equal(ImportedAnimationTargetKind.DirectIndex, channel.Target.Kind));

        AssertTrackPose(animation, 0, RootBindStored, RootBindTranslation, isRoot: true, rootScale: 1.15f * CalibrationScale, RootKeys);
        AssertTrackPose(animation, 1, ChildBindStored, ChildBindTranslation, isRoot: false, rootScale: 1f, ChildKeys);
    }

    [Fact]
    public void IdentityKeys_ComposeToScaledBindPose()
    {
        var identity = new[]
        {
            new KeySpec(0.5f, new Quaternion(0f, 0f, 0f, 1f), Vector3.Zero),
            new KeySpec(0.5f, new Quaternion(0f, 0f, 0f, 1f), Vector3.Zero),
        };
        var animation = ConvertClip(identity, identity, unitScale: 0.9f);

        var rootScale = 0.9f * CalibrationScale;
        AssertTrackPose(animation, 0, RootBindStored, RootBindTranslation, isRoot: true, rootScale, identity);
        AssertTrackPose(animation, 1, ChildBindStored, ChildBindTranslation, isRoot: false, rootScale: 1f, identity);

        // Identity offsets must reproduce the scaled bind itself: scale, then the inverse stored rotation,
        // then the calibrated translation, written out explicitly.
        var explicitBind = Matrix4x4.CreateScale(rootScale)
            * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(RootBindStored))
            * Matrix4x4.CreateTranslation(RootBindTranslation * rootScale);
        var composedRoot = ComposeChannels(
            animation, 0, 0, RootBindTranslation * rootScale, Quaternion.Conjugate(RootBindStored), rootScale);
        AssertMatrixClose(explicitBind, composedRoot);
    }

    [Fact]
    public void RootOffsetTranslation_ScaledExactlyOnce_ByBindComposition()
    {
        // Raw offset (2, -1, 0.5) on the root, identity rotation. The bound root's scale carries the
        // calibration once through composition; the channel itself must keep the raw value.
        var keys = new[] { new KeySpec(1f, new Quaternion(0f, 0f, 0f, 1f), new Vector3(2f, -1f, 0.5f)) };
        var animation = ConvertClip(keys, ChildKeys, unitScale: 1.15f);

        var rootScale = 1.15f * CalibrationScale;
        var channelTranslation = new Vector3(
            Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue,
            Channel(animation, 0, ImportedAnimationChannelType.TranslationY).Keyframes[0].FloatValue,
            Channel(animation, 0, ImportedAnimationChannelType.TranslationZ).Keyframes[0].FloatValue);
        Assert.Equal(new Vector3(2f, -1f, 0.5f), channelTranslation);

        // Expected root translation: rootScale * (raw offset rotated by the bind) + rootScale * stored bind translation.
        var expectedTranslation = rootScale
            * (Vector3.Transform(new Vector3(2f, -1f, 0.5f), Quaternion.Conjugate(RootBindStored)) + RootBindTranslation);
        var composed = ComposeChannels(
            animation, 0, 0, RootBindTranslation * rootScale, Quaternion.Conjugate(RootBindStored), rootScale);
        AssertVectorClose(expectedTranslation, new Vector3(composed.M41, composed.M42, composed.M43));
    }

    [Fact]
    public void InferredEndTimeConvention_AccumulatesDurationsAsEndTimes()
    {
        // Inferred from the pinned reference's Blender importer and its ADVFighter_attack1 glTF output;
        // not proven about the game. Durations 0.5, 0.25, 0.25 become end times 0.5, 0.75, 1.0, and the
        // animation duration is the root key sum.
        var animation = ConvertClip(RootKeys, ChildKeys, unitScale: 1f);

        var times = Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes.Select(key => key.Time).ToArray();
        Assert.Equal(new[] { TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(0.75), TimeSpan.FromSeconds(1.0) }, times);
        Assert.Equal(TimeSpan.FromSeconds(1.0), animation.Duration);
    }

    [Fact]
    public void Topology_CountMismatch_ThrowsTopologyMismatchBeforeAnyChannel()
    {
        // Three tracks against two bones: the shared root index already differs (2 child tracks against 1 child bone).
        var clip = BhaFile.Read(Clip(Track(RootKeys, Track(ChildKeys), Track(ChildKeys))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(clip, model, "synthetic", 1f));
        Assert.Equal("topology_mismatch", exception.Reason);
    }

    [Fact]
    public void Topology_SameCountDifferentShape_ThrowsTopologyMismatch()
    {
        // Three tracks against three bones with equal counts but different shapes: a chain of three
        // tracks (child counts 1, 1, 0) against a branching root (2, 0, 0).
        var chainClip = BhaFile.Read(Clip(Track(RootKeys, Track(ChildKeys, Track(ChildKeys)))), ClipPath);
        var branchModel = Bh3File.Read(ThreeBoneBranchingModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(chainClip, branchModel, "synthetic", 1f));
        Assert.Equal("topology_mismatch", exception.Reason);
    }

    [Fact]
    public void EmptyTrack_Throws_WithoutPartialOutput()
    {
        // Topology matches (two tracks against two bones) but the child track carries zero keys.
        var clip = BhaFile.Read(Clip(Track(RootKeys, Track(Array.Empty<KeySpec>()))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(clip, model, "synthetic", 1f));
        Assert.Equal(RonAnimationConverter.TrackEmptyReason, exception.Reason);
    }

    [Fact]
    public void DegenerateRotation_Throws()
    {
        var zeroRotation = new[] { new KeySpec(1f, new Quaternion(0f, 0f, 0f, 0f), Vector3.Zero) };
        var clip = BhaFile.Read(Clip(Track(zeroRotation, Track(ChildKeys))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(clip, model, "synthetic", 1f));
        Assert.Equal(RonAnimationConverter.KeyRotationInvalidReason, exception.Reason);
    }

    [Theory]
    [InlineData(1e20f, 1e20f, 1e20f, 1e20f, 0.5f, 0.5f, 0.5f, 0.5f)]
    [InlineData(3e38f, 3e38f, 0f, 0f, 0.70710678f, 0.70710678f, 0f, 0f)]
    [InlineData(float.MaxValue, 0f, 0f, 0f, 1f, 0f, 0f, 0f)]
    [InlineData(-2e19f, 0f, 0f, 0f, -1f, 0f, 0f, 0f)]
    public void HugeFiniteRotation_NormalizesToFiniteUnitOutput(
        float x, float y, float z, float w, float expectedX, float expectedY, float expectedZ, float expectedW)
    {
        // Components whose float squares overflow still normalize in double precision. The expected
        // values are the normalized stored rotation, then inverted (channel convention).
        var huge = new[] { new KeySpec(1f, new Quaternion(x, y, z, w), Vector3.Zero) };
        var animation = ConvertClip(huge, ChildKeys, unitScale: 1f);

        var channel = Channel(animation, 0, ImportedAnimationChannelType.Quaternion).Keyframes[0].QuaternionValue;
        Assert.True(float.IsFinite(channel.X) && float.IsFinite(channel.Y) && float.IsFinite(channel.Z) && float.IsFinite(channel.W));
        Assert.True(MathF.Abs(channel.Length() - 1f) <= 1e-5f, $"Channel length {channel.Length()} is not unit.");
        AssertQuaternionClose(
            Quaternion.Conjugate(new Quaternion(expectedX, expectedY, expectedZ, expectedW)),
            channel);
    }

    [Theory]
    [InlineData(1e-20f, 0f, 0f, 0f)]
    [InlineData(0f, 0f, 0f, 0f)]
    public void DegenerateRotation_ClassifiedWithoutChannels(float x, float y, float z, float w)
    {
        var degenerate = new[] { new KeySpec(1f, new Quaternion(x, y, z, w), Vector3.Zero) };
        var clip = BhaFile.Read(Clip(Track(degenerate, Track(ChildKeys))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(clip, model, "synthetic", 1f));
        Assert.Equal(RonAnimationConverter.KeyRotationInvalidReason, exception.Reason);
    }

    [Theory]
    [InlineData(float.NaN, 0f, 0f, 1f)]
    [InlineData(0f, float.PositiveInfinity, 0f, 0f)]
    [InlineData(0f, 0f, float.NegativeInfinity, 1f)]
    public void NonFiniteRotation_RejectedByReaderBeforeConversion(float x, float y, float z, float w)
    {
        // BhaFile.Read rejects non-finite key values (reason non_finite_value), so the converter's own
        // non-finite check is a second line of defence that the public reader path never reaches.
        var nonFinite = new[] { new KeySpec(1f, new Quaternion(x, y, z, w), Vector3.Zero) };

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => BhaFile.Read(Clip(Track(nonFinite, Track(ChildKeys))), ClipPath));
        Assert.Equal("non_finite_value", exception.Reason);
    }

    [Fact]
    public void UnrepresentableSingleKeyTime_ThrowsBeforeAnyChannel()
    {
        // A finite key time of 1e20 s needs 1e27 ticks: not a TimeSpan. Root and child carry matching
        // sums, so the BHA reader accepts the clip and only the converter's tick check can reject it.
        var huge = new[] { new KeySpec(1e20f, new Quaternion(0f, 0f, 0f, 1f), Vector3.Zero) };
        var clip = BhaFile.Read(Clip(Track(huge, Track(huge))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(clip, model, "synthetic", 1f));
        Assert.Equal(RonAnimationConverter.TimeUnrepresentableReason, exception.Reason);
    }

    [Fact]
    public void UnrepresentableCumulativeTime_ThrowsEvenWhenEachKeyFits()
    {
        // Each 9e11 s key fits in ticks (9e18 < 2^63), but the second cumulative end time (1.8e12 s,
        // 1.8e19 ticks) does not. Root and child sums match, so the reader accepts the clip.
        var rootKeys = new[]
        {
            new KeySpec(9e11f, new Quaternion(0f, 0f, 0f, 1f), Vector3.Zero),
            new KeySpec(9e11f, new Quaternion(0f, 0f, 0f, 1f), Vector3.Zero),
        };
        var childKeys = new[] { new KeySpec(1.8e12f, new Quaternion(0f, 0f, 0f, 1f), Vector3.Zero) };
        var clip = BhaFile.Read(Clip(Track(rootKeys, Track(childKeys))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(clip, model, "synthetic", 1f));
        Assert.Equal(RonAnimationConverter.TimeUnrepresentableReason, exception.Reason);
    }

    [Fact]
    public void RepresentableLargeTime_ConvertsWithExactTickDuration()
    {
        // 1e11 s is 1e18 ticks, comfortably representable: the check must not reject valid large clips.
        var large = new[] { new KeySpec(1e11f, new Quaternion(0f, 0f, 0f, 1f), Vector3.Zero) };
        var animation = ConvertClip(large, large, unitScale: 1f);

        var expectedTicks = (long)Math.Round((double)1e11f * TimeSpan.TicksPerSecond);
        Assert.Equal(TimeSpan.FromTicks(expectedTicks), animation.Duration);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void InvalidUnitScale_Throws(float unitScale)
    {
        var clip = BhaFile.Read(Clip(Track(RootKeys, Track(ChildKeys))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(() => RonAnimationConverter.Convert(clip, model, "synthetic", unitScale));
        Assert.Equal(RonAnimationConverter.UnitScaleInvalidReason, exception.Reason);
    }

    [Fact]
    public void NullOrEmptyArguments_Throw()
    {
        var clip = BhaFile.Read(Clip(Track(RootKeys, Track(ChildKeys))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);

        Assert.Throws<ArgumentNullException>(() => RonAnimationConverter.Convert(null!, model, "synthetic", 1f));
        Assert.Throws<ArgumentNullException>(() => RonAnimationConverter.Convert(clip, null!, "synthetic", 1f));
        Assert.Throws<ArgumentException>(() => RonAnimationConverter.Convert(clip, model, "", 1f));
    }

    // ---- derived expectations ----------------------------------------------------------------

    /// <summary>
    /// Local pose derived from the stored source values under the chosen convention:
    /// bind rotation is the inverse of the stored rotation; the bind translation is premultiplied by the
    /// scale on the root only; the offset rotation is the inverse of the normalized stored key; the
    /// offset translation is raw, rotated by the bind rotation and scaled by the root scale; the local
    /// rotation is bind * offset (offset applied first). Returned as scale, rotate, translate.
    /// </summary>
    private static Matrix4x4 ExpectedLocal(
        Quaternion storedBind, Vector3 bindTranslation, bool isRoot, float rootScale,
        Quaternion storedKey, Vector3 keyTranslation)
    {
        var bindRotation = Quaternion.Conjugate(storedBind);
        var scale = isRoot ? rootScale : 1f;
        var boundTranslation = isRoot ? bindTranslation * rootScale : bindTranslation;
        var offsetRotation = Quaternion.Conjugate(Quaternion.Normalize(storedKey));

        var localRotation = bindRotation * offsetRotation;
        var localTranslation = scale * Vector3.Transform(keyTranslation, bindRotation) + boundTranslation;
        return Matrix4x4.CreateScale(scale)
            * Matrix4x4.CreateFromQuaternion(localRotation)
            * Matrix4x4.CreateTranslation(localTranslation);
    }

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

    /// <summary>
    /// For every key of one track, asserts that the channel quaternion is the inverse of the normalized
    /// stored key, that the channel translation is the raw stored key, and that the composed matrix
    /// equals the derived local pose.
    /// </summary>
    private static void AssertTrackPose(
        ImportedAnimation animation, int bone, Quaternion storedBind, Vector3 bindTranslation,
        bool isRoot, float rootScale, KeySpec[] keys)
    {
        var boundTranslation = isRoot ? bindTranslation * rootScale : bindTranslation;
        var boundRotation = Quaternion.Conjugate(storedBind);
        var boundScale = isRoot ? rootScale : 1f;

        for (var k = 0; k < keys.Length; k++)
        {
            var key = keys[k];
            var channelRotation = Channel(animation, bone, ImportedAnimationChannelType.Quaternion).Keyframes[k].QuaternionValue;
            AssertQuaternionClose(Quaternion.Conjugate(Quaternion.Normalize(key.Rotation)), channelRotation);

            Assert.Equal(key.Translation.X, Channel(animation, bone, ImportedAnimationChannelType.TranslationX).Keyframes[k].FloatValue);
            Assert.Equal(key.Translation.Y, Channel(animation, bone, ImportedAnimationChannelType.TranslationY).Keyframes[k].FloatValue);
            Assert.Equal(key.Translation.Z, Channel(animation, bone, ImportedAnimationChannelType.TranslationZ).Keyframes[k].FloatValue);

            var expected = ExpectedLocal(storedBind, bindTranslation, isRoot, rootScale, key.Rotation, key.Translation);
            var composed = ComposeChannels(animation, bone, k, boundTranslation, boundRotation, boundScale);
            AssertMatrixClose(expected, composed);
        }
    }

    private static void AssertMatrixClose(Matrix4x4 expected, Matrix4x4 actual)
    {
        var e = Flatten(expected);
        var a = Flatten(actual);
        for (var i = 0; i < 16; i++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(e[i]));
            Assert.True(
                MathF.Abs(e[i] - a[i]) <= tolerance,
                $"Matrix element {i}: expected {e[i]} but was {a[i]}.");
        }
    }

    private static void AssertVectorClose(Vector3 expected, Vector3 actual)
    {
        Assert.True(MathF.Abs(expected.X - actual.X) <= 1e-4f * MathF.Max(1f, MathF.Abs(expected.X)), $"X expected {expected.X} but was {actual.X}.");
        Assert.True(MathF.Abs(expected.Y - actual.Y) <= 1e-4f * MathF.Max(1f, MathF.Abs(expected.Y)), $"Y expected {expected.Y} but was {actual.Y}.");
        Assert.True(MathF.Abs(expected.Z - actual.Z) <= 1e-4f * MathF.Max(1f, MathF.Abs(expected.Z)), $"Z expected {expected.Z} but was {actual.Z}.");
    }

    private static void AssertQuaternionClose(Quaternion expected, Quaternion actual)
    {
        Assert.True(MathF.Abs(expected.X - actual.X) <= 1e-5f, $"X expected {expected.X} but was {actual.X}.");
        Assert.True(MathF.Abs(expected.Y - actual.Y) <= 1e-5f, $"Y expected {expected.Y} but was {actual.Y}.");
        Assert.True(MathF.Abs(expected.Z - actual.Z) <= 1e-5f, $"Z expected {expected.Z} but was {actual.Z}.");
        Assert.True(MathF.Abs(expected.W - actual.W) <= 1e-5f, $"W expected {expected.W} but was {actual.W}.");
    }

    private static float[] Flatten(Matrix4x4 m) => new[]
    {
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44,
    };

    private static ImportedAnimationChannel Channel(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => animation.Channels.Single(channel =>
            channel.Target.Kind == ImportedAnimationTargetKind.DirectIndex
            && channel.Target.DirectIndex == bone
            && channel.ChannelType == type);

    private static ImportedAnimation ConvertClip(KeySpec[] rootKeys, KeySpec[] childKeys, float unitScale)
    {
        var clip = BhaFile.Read(Clip(Track(rootKeys, Track(childKeys))), ClipPath);
        var model = Bh3File.Read(TwoBoneModel(), ModelPath);
        return RonAnimationConverter.Convert(clip, model, "synthetic", unitScale);
    }

    // ---- synthetic BHA framing ---------------------------------------------------------------

    private readonly record struct KeySpec(float Duration, Quaternion Rotation, Vector3 Translation);

    private const ushort BhaRootId = 0;
    private const ushort BhaTrackId = 8;
    private const ushort BhaKeysId = 7;

    private static byte[] Clip(params byte[][] rootChildren)
        => SyntheticBh3Builder.Chunk(BhaRootId, Array.Empty<byte>(), rootChildren);

    /// <summary>A track: its keys chunk first, then child track chunks in preorder.</summary>
    private static byte[] Track(KeySpec[] keys, params byte[][] childTracks)
    {
        var children = new byte[childTracks.Length + 1][];
        children[0] = KeysChunk(keys);
        Array.Copy(childTracks, 0, children, 1, childTracks.Length);
        return SyntheticBh3Builder.Chunk(BhaTrackId, Array.Empty<byte>(), children);
    }

    private static byte[] KeysChunk(KeySpec[] keys)
    {
        var parts = new byte[keys.Length + 1][];
        parts[0] = SyntheticBh3Builder.I32(keys.Length);
        for (var i = 0; i < keys.Length; i++)
        {
            parts[i + 1] = KeyRecord(keys[i]);
        }

        return SyntheticBh3Builder.Chunk(BhaKeysId, SyntheticBh3Builder.Concat(parts));
    }

    /// <summary>36 bytes: f32 time, quaternion x y z w, vec3 translation, f32 repeat of quaternion x.</summary>
    private static byte[] KeyRecord(KeySpec key)
    {
        return SyntheticBh3Builder.Concat(
            SyntheticBh3Builder.F32(key.Duration),
            SyntheticBh3Builder.F32(key.Rotation.X),
            SyntheticBh3Builder.F32(key.Rotation.Y),
            SyntheticBh3Builder.F32(key.Rotation.Z),
            SyntheticBh3Builder.F32(key.Rotation.W),
            SyntheticBh3Builder.F32(key.Translation.X),
            SyntheticBh3Builder.F32(key.Translation.Y),
            SyntheticBh3Builder.F32(key.Translation.Z),
            SyntheticBh3Builder.F32(key.Rotation.X));
    }

    // ---- synthetic BH3 framing ---------------------------------------------------------------

    /// <summary>Two-bone chain: a rotated, translated root with one rotated, translated child.</summary>
    private static byte[] TwoBoneModel()
    {
        return SyntheticBh3Builder.Model(
            Mesh(4),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("root", 0, 2, RootBindStored, RootBindTranslation),
                SyntheticBh3Builder.BoneNode(
                    SyntheticBh3Builder.BoneRecord("child", 2, 2, ChildBindStored, ChildBindTranslation))));
    }

    /// <summary>Three bones with a branching root: preorder child counts 2, 0, 0.</summary>
    private static byte[] ThreeBoneBranchingModel()
    {
        return SyntheticBh3Builder.Model(
            Mesh(4),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("root", 0, 2, RootBindStored, RootBindTranslation),
                SyntheticBh3Builder.BoneNode(SyntheticBh3Builder.BoneRecord("a", 2, 1, ChildBindStored, ChildBindTranslation)),
                SyntheticBh3Builder.BoneNode(SyntheticBh3Builder.BoneRecord("b", 3, 1, ChildBindStored, ChildBindTranslation))));
    }

    private static byte[] Mesh(int vertexCount)
    {
        var positions = new Vector4[vertexCount];
        var normals = new Vector3[vertexCount];
        var textureCoordinates = new Vector2[vertexCount];
        for (var i = 0; i < vertexCount; i++)
        {
            positions[i] = new Vector4(i + 0.5f, -i - 1.5f, 2f * i - 3f, 1f);
            normals[i] = new Vector3(0f, 0f, 1f);
            textureCoordinates[i] = new Vector2(i * 0.25f, 1f - i * 0.125f);
        }

        return SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(positions),
            SyntheticBh3Builder.NormalsChunk(normals),
            SyntheticBh3Builder.UvChunk(textureCoordinates),
            SyntheticBh3Builder.IndexChunk(0, 1, 2, 0, 2, 1));
    }
}
