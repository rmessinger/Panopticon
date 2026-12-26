#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsAnimFileTests
{
    private const string TestPath = "synthetic/clip.anim";
    private const float Tolerance = 1e-5f;
    private const float HalfRoot2 = 0.70710678f;

    [Fact]
    public void HeaderMetadataAndBoneTableAreExposed()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1), ("spine", 0), ("head", 1));
        builder.Kind = 3;
        builder.SkeletonName = "male_skeleton";
        builder.ExtraNames.Add("extra_one");
        builder.ExtraNames.Add("extra_two");
        builder.DurationSeconds = 0.75f;
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        Assert.Equal(7u, clip.Version);
        Assert.Equal(3u, clip.Kind);
        Assert.Equal("male_skeleton", clip.SkeletonName);
        Assert.Equal(new[] { "extra_one", "extra_two" }, clip.ExtraNames);
        Assert.Equal(0.75f, clip.DurationSeconds);
        Assert.Equal(3, clip.BoneCount);
        Assert.Equal(new[] { "root", "spine", "head" }, clip.BoneNames);
        Assert.Equal(new[] { -1, 0, 1 }, clip.ParentIndices);
        Assert.Equal(1, clip.FrameCount);
    }

    [Fact]
    public void DecodesStaticAndAnimatedRemapsToHandComputedValues()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1), ("spine", 0), ("head", 0), ("tail", 0));
        builder.AnimatedTranslationCount = 2;
        builder.AnimatedRotationCount = 2;
        builder.StaticTranslations.Add(new Vector3(1.5f, -2f, 0.25f));
        builder.StaticTranslations.Add(new Vector3(3f, 4f, 5f));
        builder.StaticRotations.Add((0, 0, 0, -32767));
        builder.StaticRotations.Add((0, 0, 0, 16384));
        builder.TranslationRemaps[0] = 10000;
        builder.RotationRemaps[0] = 0;
        builder.TranslationRemaps[1] = 0;
        builder.RotationRemaps[1] = 10000;
        builder.TranslationRemaps[2] = 10001;
        builder.RotationRemaps[2] = 1;
        builder.RotationRemaps[3] = 10001;

        var frame0 = new ThreeKingdomsAnimBuilder.Frame();
        frame0.Translations.Add(new Vector3(0.5f, 0f, 0f));
        frame0.Translations.Add(new Vector3(0f, 0.25f, 0f));
        frame0.Rotations.Add((0, 0, 0, 32767));
        frame0.Rotations.Add((16384, 0, 0, 16384));
        builder.Frames.Add(frame0);

        var frame1 = new ThreeKingdomsAnimBuilder.Frame();
        frame1.Translations.Add(new Vector3(0f, 0f, 2f));
        frame1.Translations.Add(Vector3.Zero);
        frame1.Rotations.Add((0, 0, 0, 16384));
        frame1.Rotations.Add((-23170, 0, 0, 23170));
        builder.Frames.Add(frame1);

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        Assert.Equal(new[] { 10000, 0, 10001, -1 }, clip.TranslationRemaps);
        Assert.Equal(new[] { 0, 10000, 1, 10001 }, clip.RotationRemaps);
        Assert.Equal(2, clip.FrameCount);

        AssertTranslation(clip, 0, 0, new Vector3(1.5f, -2f, 0.25f));
        AssertTranslation(clip, 0, 1, new Vector3(1.5f, -2f, 0.25f));
        AssertRotation(clip, 0, 0, new Quaternion(0, 0, 0, 1));
        AssertRotation(clip, 0, 1, new Quaternion(0, 0, 0, 1));

        AssertTranslation(clip, 1, 0, new Vector3(0.5f, 0f, 0f));
        AssertTranslation(clip, 1, 1, new Vector3(0f, 0f, 2f));
        AssertRotation(clip, 1, 0, new Quaternion(0, 0, 0, -1));
        AssertRotation(clip, 1, 1, new Quaternion(0, 0, 0, -1));

        AssertTranslation(clip, 2, 0, new Vector3(3f, 4f, 5f));
        AssertTranslation(clip, 2, 1, new Vector3(3f, 4f, 5f));
        AssertRotation(clip, 2, 0, new Quaternion(HalfRoot2, 0, 0, HalfRoot2));
        AssertRotation(clip, 2, 1, new Quaternion(-HalfRoot2, 0, 0, HalfRoot2));

        Assert.False(clip.TryGetTranslation(3, 0, out _));
        AssertRotation(clip, 3, 0, new Quaternion(0, 0, 0, 1));
        AssertRotation(clip, 3, 1, new Quaternion(0, 0, 0, 1));
    }

    [Fact]
    public void AbsentTranslationAndRotationTracksAreReportedIndependently()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("translation_only", -1), ("rotation_only", -1), ("neither", -1));
        builder.TranslationRemaps[0] = 0;
        builder.RotationRemaps[1] = 0;
        builder.AnimatedTranslationCount = 1;
        builder.AnimatedRotationCount = 1;
        var frame = new ThreeKingdomsAnimBuilder.Frame();
        frame.Translations.Add(new Vector3(1f, 2f, 3f));
        frame.Rotations.Add((0, 0, 0, 32767));
        builder.Frames.Add(frame);

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        Assert.True(clip.TryGetTranslation(0, 0, out Vector3 translation));
        AssertNear(new Vector3(1f, 2f, 3f), translation);
        Assert.False(clip.TryGetRotation(0, 0, out _));

        Assert.False(clip.TryGetTranslation(1, 0, out _));
        Assert.True(clip.TryGetRotation(1, 0, out Quaternion rotation));
        AssertNear(new Quaternion(0, 0, 0, 1), rotation);

        Assert.False(clip.TryGetTranslation(2, 0, out _));
        Assert.False(clip.TryGetRotation(2, 0, out _));

        Assert.Throws<ArgumentOutOfRangeException>(() => clip.TryGetTranslation(3, 0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => clip.TryGetRotation(0, 1, out _));
    }

    [Theory]
    [InlineData("translation", -2, "below -1")]
    [InlineData("rotation", -2, "below -1")]
    [InlineData("translation", 0, "animated translation tracks")]
    [InlineData("rotation", 2, "animated rotation tracks")]
    [InlineData("translation", 10001, "static translation index 1")]
    [InlineData("rotation", 10005, "static rotation index 5")]
    public void InvalidRemapsFailWithChannelBoneAndOffsetContext(string channel, int remap, string fragment)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("probe", -1));
        builder.StaticTranslations.Add(Vector3.Zero);
        builder.AnimatedRotationCount = 1;
        var frame = new ThreeKingdomsAnimBuilder.Frame();
        frame.Rotations.Add((0, 0, 0, 32767));
        builder.Frames.Add(frame);
        if (channel == "translation")
        {
            builder.TranslationRemaps[0] = remap;
        }
        else
        {
            builder.RotationRemaps[0] = remap;
        }

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(builder.Build()));

        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("'probe'", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"{channel} remap {remap}", exception.Message, StringComparison.Ordinal);
        Assert.Contains("offset", exception.Message, StringComparison.Ordinal);
        Assert.Contains(fragment, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(20)]
    public void HeaderTruncationFailsWithPathAndOffset(int keepBytes)
    {
        byte[] full = BuildSampleClip();
        byte[] truncated = full.AsSpan(0, keepBytes).ToArray();

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(truncated));

        Assert.Contains("truncated", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("offset", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void TailTruncationFailsWithPathAndOffset(int droppedBytes)
    {
        byte[] full = BuildSampleClip();
        byte[] truncated = full.AsSpan(0, full.Length - droppedBytes).ToArray();

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(truncated));

        Assert.Contains("truncated", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("offset", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TrailingBytesFailWithPathAndOffset()
    {
        byte[] full = BuildSampleClip();
        byte[] padded = full.Concat(new byte[] { 0xAB }).ToArray();

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(padded));

        Assert.Contains("1 trailing bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"offset {full.Length}", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5u)]
    [InlineData(6u)]
    [InlineData(8u)]
    public void UnknownVersionFailsAsNotSupportedWithPathAndVersion(uint version)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        builder.Version = version;
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => Read(builder.Build()));

        Assert.Contains($"version {version}", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1, 2, "outside", "b")]
    [InlineData(-1, -2, "outside", "b")]
    [InlineData(-1, 1, "is itself", "b")]
    [InlineData(1, -1, "must precede", "a")]
    [InlineData(1, 0, "cycle", "a")]
    public void BadParentIndicesFailWithBoneContext(int parentOfA, int parentOfB, string fragment, string boneName)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("a", parentOfA), ("b", parentOfB));
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(builder.Build()));

        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains($"'{boneName}'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(fragment, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyBoneNameFailsWithBoneContext()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("", -1));
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(builder.Build()));

        Assert.Contains("bone 0 name", exception.Message, StringComparison.Ordinal);
        Assert.Contains("empty", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateBoneNamesReadLosslessly()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("dup", -1), ("root", 0), ("dup", 0));
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        Assert.Equal(new[] { "dup", "root", "dup" }, clip.BoneNames);
        Assert.Equal(new[] { -1, 0, 0 }, clip.ParentIndices);
        Assert.Equal(3, clip.BoneCount);
    }

    [Fact]
    public void ReferencedStaticZeroQuaternionReadsButAccessThrows()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        builder.StaticRotations.Add((0, 0, 0, 0));
        builder.RotationRemaps[0] = 10000;
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        Assert.Equal(1, clip.StaticRotationCount);
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => clip.TryGetRotation(0, 1, out _));
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("bone 0 'root'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("rotation at frame 1", exception.Message, StringComparison.Ordinal);
        Assert.Contains("static rotation 0", exception.Message, StringComparison.Ordinal);
        Assert.Contains("all-zero quaternion", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReferencedAnimatedZeroQuaternionReadsButAccessThrowsOnlyForThatFrame()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        builder.AnimatedRotationCount = 1;
        builder.RotationRemaps[0] = 0;
        var zeroFrame = new ThreeKingdomsAnimBuilder.Frame();
        zeroFrame.Rotations.Add((0, 0, 0, 0));
        builder.Frames.Add(zeroFrame);
        var goodFrame = new ThreeKingdomsAnimBuilder.Frame();
        goodFrame.Rotations.Add((0, 0, 0, 32767));
        builder.Frames.Add(goodFrame);

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => clip.TryGetRotation(0, 0, out _));
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("bone 0 'root'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("rotation at frame 0", exception.Message, StringComparison.Ordinal);
        Assert.Contains("animated rotation track 0", exception.Message, StringComparison.Ordinal);
        Assert.Contains("all-zero quaternion", exception.Message, StringComparison.Ordinal);
        AssertRotation(clip, 0, 1, new Quaternion(0, 0, 0, 1));
    }

    [Fact]
    public void UnreferencedZeroQuaternionsDoNotRejectTheFileOrAccess()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("used", -1), ("idle", -1));
        builder.StaticRotations.Add((0, 0, 0, 0));
        builder.AnimatedRotationCount = 2;
        builder.RotationRemaps[0] = 1;
        for (int frameIndex = 0; frameIndex < 2; frameIndex++)
        {
            var frame = new ThreeKingdomsAnimBuilder.Frame();
            frame.Rotations.Add((0, 0, 0, 0));
            frame.Rotations.Add((0, 0, 0, 32767));
            builder.Frames.Add(frame);
        }

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        Assert.Equal(1, clip.StaticRotationCount);
        Assert.Equal(2, clip.AnimatedRotationCount);
        Assert.Equal(2, clip.FrameCount);
        AssertRotation(clip, 0, 0, new Quaternion(0, 0, 0, 1));
        AssertRotation(clip, 0, 1, new Quaternion(0, 0, 0, 1));
        Assert.False(clip.TryGetRotation(1, 0, out _));
    }

    [Theory]
    [InlineData(false, float.NaN)]
    [InlineData(false, float.PositiveInfinity)]
    [InlineData(true, float.NaN)]
    [InlineData(true, float.NegativeInfinity)]
    public void NonFiniteTranslationFailsWithIndexContext(bool animated, float value)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        var frame = new ThreeKingdomsAnimBuilder.Frame();
        if (animated)
        {
            builder.AnimatedTranslationCount = 1;
            builder.TranslationRemaps[0] = 0;
            frame.Translations.Add(new Vector3(value, 0f, 0f));
        }
        else
        {
            builder.StaticTranslations.Add(new Vector3(value, 0f, 0f));
            builder.TranslationRemaps[0] = 10000;
        }

        builder.Frames.Add(frame);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(builder.Build()));

        string expected = animated ? "animated translation frame 0 track 0" : "static translation 0";
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
        Assert.Contains("not finite", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(0f)]
    [InlineData(-1f)]
    public void InvalidFramesPerSecondFailsWithContext(float fps)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        builder.FramesPerSecond = fps;
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(builder.Build()));

        Assert.Contains("frames per second", exception.Message, StringComparison.Ordinal);
        Assert.Contains("at offset", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(-0.5f)]
    public void InvalidDurationFailsWithContext(float duration)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        builder.DurationSeconds = duration;
        builder.Frames.Add(new ThreeKingdomsAnimBuilder.Frame());

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Read(builder.Build()));

        Assert.Contains("duration", exception.Message, StringComparison.Ordinal);
        Assert.Contains("at offset", exception.Message, StringComparison.Ordinal);
        Assert.Contains(TestPath, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(10, 5, 2.5f)]
    [InlineData(20, 10, 5f)]
    [InlineData(30, 15, 7.5f)]
    [InlineData(60, 30, 15f)]
    public void FrameRatesRetainTimingAndFixedTimePose(float fps, int frame, float expectedX)
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1));
        builder.FramesPerSecond = fps;
        builder.DurationSeconds = 1.5f;
        builder.AnimatedTranslationCount = 1;
        builder.AnimatedRotationCount = 1;
        builder.TranslationRemaps[0] = 0;
        builder.RotationRemaps[0] = 0;
        for (int index = 0; index < 31; index++)
        {
            var source = new ThreeKingdomsAnimBuilder.Frame();
            source.Translations.Add(new Vector3(0.5f * index, 1.25f, -0.5f));
            source.Rotations.Add((0, 0, 16384, 16384));
            builder.Frames.Add(source);
        }

        ThreeKingdomsAnimFile clip = Read(builder.Build());

        Assert.Equal(fps, clip.FramesPerSecond);
        Assert.Equal(1.5f, clip.DurationSeconds);
        Assert.Equal(31, clip.FrameCount);
        Assert.Equal(frame, (int)MathF.Round(0.5f * fps));
        AssertTranslation(clip, 0, frame, new Vector3(expectedX, 1.25f, -0.5f));
        AssertRotation(clip, 0, frame, new Quaternion(0, 0, HalfRoot2, HalfRoot2));
    }

    private static byte[] BuildSampleClip()
    {
        var builder = ThreeKingdomsAnimBuilder.WithBones(("root", -1), ("spine", 0));
        builder.StaticTranslations.Add(new Vector3(1f, 2f, 3f));
        builder.TranslationRemaps[0] = 10000;
        builder.StaticRotations.Add((0, 0, 0, 32767));
        builder.RotationRemaps[1] = 10000;
        builder.AnimatedTranslationCount = 1;
        builder.TranslationRemaps[1] = 0;
        var frame = new ThreeKingdomsAnimBuilder.Frame();
        frame.Translations.Add(new Vector3(0.5f, 0f, 0f));
        builder.Frames.Add(frame);
        return builder.Build();
    }

    private static ThreeKingdomsAnimFile Read(byte[] bytes)
    {
        return ThreeKingdomsAnimFile.Read(new MemoryStream(bytes), TestPath);
    }

    private static void AssertTranslation(ThreeKingdomsAnimFile clip, int bone, int frame, Vector3 expected)
    {
        Assert.True(clip.TryGetTranslation(bone, frame, out Vector3 actual));
        AssertNear(expected, actual);
    }

    private static void AssertRotation(ThreeKingdomsAnimFile clip, int bone, int frame, Quaternion expected)
    {
        Assert.True(clip.TryGetRotation(bone, frame, out Quaternion actual));
        AssertNear(expected, actual);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.True(
            MathF.Abs(expected.X - actual.X) <= Tolerance &&
            MathF.Abs(expected.Y - actual.Y) <= Tolerance &&
            MathF.Abs(expected.Z - actual.Z) <= Tolerance,
            $"Expected {expected} but was {actual}.");
    }

    private static void AssertNear(Quaternion expected, Quaternion actual)
    {
        Assert.True(
            MathF.Abs(expected.X - actual.X) <= Tolerance &&
            MathF.Abs(expected.Y - actual.Y) <= Tolerance &&
            MathF.Abs(expected.Z - actual.Z) <= Tolerance &&
            MathF.Abs(expected.W - actual.W) <= Tolerance,
            $"Expected {expected} but was {actual}.");
    }
}
