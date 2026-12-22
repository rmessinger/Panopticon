using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

public sealed class AnimFileTests
{
    private const string Path = "animations/test/chain.anim";
    private const float Tolerance = 1e-4f;

    private static readonly Quaternion Identity = Quaternion.Identity;
    private static readonly Quaternion RotZ90 = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2.0f);
    private static readonly Quaternion RotX90 = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2.0f);

    [Fact]
    public void ReadsHeaderBonesAndFrameCount()
    {
        var file = AnimFile.Read(new MemoryStream(ThreeBoneChain()), Path);

        Assert.Equal(20.0f, file.FrameRate);
        Assert.Equal(1, file.FrameCount);
        Assert.Equal(0, file.EventCount);
        Assert.Equal(3, file.Bones.Count);
        Assert.Equal(new AnimBone("root", -1), file.Bones[0]);
        Assert.Equal(new AnimBone("child", 0), file.Bones[1]);
        Assert.Equal(new AnimBone("grandchild", 1), file.Bones[2]);
    }

    [Fact]
    public void GetLocalPoseReturnsStoredTranslationAndRotation()
    {
        var file = AnimFile.Read(new MemoryStream(ThreeBoneChain()), Path);

        var child = file.GetLocalPose(0, 1);
        Assert.Equal(new Vector3(0, 2, 0), child.Translation);
        AssertQuaternion(Identity, child.Rotation);

        var root = file.GetLocalPose(0, 0);
        Assert.Equal(new Vector3(1, 0, 0), root.Translation);
        AssertQuaternion(RotZ90, root.Rotation);
    }

    [Fact]
    public void ComputeWorldTransformsMatchHandComputedChain()
    {
        // Row-vector convention: root = Rz(90) then T(1,0,0). child = T(0,2,0) then root, so the child origin
        // (0,2,0) rotates to (-2,0,0) and moves to (-1,0,0). grandchild = Rx(90) then T(0,0,3) in its parent:
        // its origin (0,0,3) is (0,2,3) in root space, rotates to (-2,0,3), and lands at (-1,0,3).
        var file = AnimFile.Read(new MemoryStream(ThreeBoneChain()), Path);

        var worlds = file.ComputeWorldTransforms(0);

        Assert.Equal(3, worlds.Count);
        AssertVector(new Vector3(1, 0, 0), worlds[0].Translation);
        AssertVector(new Vector3(-1, 0, 0), worlds[1].Translation);
        AssertVector(new Vector3(-1, 0, 3), worlds[2].Translation);

        // The root's +Y axis (0,1,0) rotates to -X under Rz(90).
        AssertVector(new Vector3(-1, 0, 0), Vector3.TransformNormal(new Vector3(0, 1, 0), worlds[0]));
    }

    [Fact]
    public void RejectsVersionOtherThanOneWithVersionAndOffsetZero()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("root", -1) },
            new[] { new[] { (Vector3.Zero, Identity) } },
            version: 2);

        var ex = Assert.Throws<NotSupportedException>(() => AnimFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("version 2", ex.Message);
        Assert.Contains(Path, ex.Message);
        Assert.Contains("offset 0", ex.Message);
    }

    [Fact]
    public void TruncatedStreamThrowsWithPathAndOffset()
    {
        var bytes = ThreeBoneChain();
        var truncated = SyntheticAnimBuilder.Truncate(bytes, bytes.Length - 40);

        var ex = Assert.Throws<InvalidDataException>(() => AnimFile.Read(new MemoryStream(truncated), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("offset", ex.Message);
    }

    [Fact]
    public void ParentCycleIsRejected()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("a", 1), ("b", 0) },
            new[] { new[] { (Vector3.Zero, Identity), (Vector3.Zero, Identity) } });

        var ex = Assert.Throws<InvalidDataException>(() => AnimFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("cycle", ex.Message);
    }

    [Fact]
    public void ParentIndexBeyondBoneCountIsRejected()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("a", -1), ("b", 5) },
            new[] { new[] { (Vector3.Zero, Identity), (Vector3.Zero, Identity) } });

        var ex = Assert.Throws<InvalidDataException>(() => AnimFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("parent index 5", ex.Message);
    }

    [Fact]
    public void EventsAreWalkedAndCounted()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("root", -1) },
            new[] { new[] { (Vector3.Zero, Identity) } },
            events: new[] { new[] { "hit", "left" }, new[] { "step" } });

        var file = AnimFile.Read(new MemoryStream(bytes), Path);

        Assert.Equal(2, file.EventCount);
    }

    [Fact]
    public void FrameRateFirstClipParsesAndSkipsUndecodedFloats()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("root", -1), ("child", 0) },
            new[]
            {
                new[] { (new Vector3(1, 2, 3), RotZ90), (new Vector3(0, 2, 0), Identity) },
                new[] { (new Vector3(4, 5, 6), RotX90), (new Vector3(7, 8, 9), RotZ90) },
            },
            frameRateFirst: true);

        var file = AnimFile.Read(new MemoryStream(bytes), Path);

        Assert.True(file.IsFrameRateFirst);
        Assert.Equal(40, file.RecordBytes);
        Assert.Equal(20.0f, file.FrameRate);
        Assert.Equal(0.05f, file.DurationSeconds);
        Assert.Equal(2, file.FrameCount);
        Assert.Equal(2, file.Bones.Count);
        Assert.Equal(0, file.EventCount);
        Assert.Equal(new AnimBone("child", 0), file.Bones[1]);

        // The last record of the last frame sits at the end of the frame block: an undecoded float misread
        // as a pose component would shift these values.
        Assert.Equal(new Vector3(7, 8, 9), file.GetLocalPose(1, 1).Translation);
        AssertQuaternion(RotZ90, file.GetLocalPose(1, 1).Rotation);
        Assert.Equal(new Vector3(4, 5, 6), file.GetLocalPose(1, 0).Translation);
        AssertQuaternion(RotX90, file.GetLocalPose(1, 0).Rotation);
    }

    [Fact]
    public void FrameRateFirstClipWithTrailingBytesIsNotSupported()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("root", -1) },
            new[] { new[] { (Vector3.Zero, Identity) } },
            frameRateFirst: true,
            trailing: new byte[] { 1, 2, 3, 4 });

        var ex = Assert.Throws<NotSupportedException>(() => AnimFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("offset 0", ex.Message);
    }

    [Fact]
    public void FourTrailingBytesAfterEventsAreAccepted()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("root", -1) },
            new[] { new[] { (Vector3.Zero, Identity) } },
            events: new[] { new[] { "hit" } },
            trailing: new byte[] { 1, 2, 3, 4 });

        var file = AnimFile.Read(new MemoryStream(bytes), Path);

        Assert.Equal(1, file.EventCount);
        Assert.Equal(new[] { "hit" }, file.Events[0]);
    }

    [Fact]
    public void EventsDecodeToTheirStrings()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("root", -1) },
            new[] { new[] { (Vector3.Zero, Identity) } },
            events: new[] { new[] { "hit", "left" }, new[] { "step" }, Array.Empty<string>() });

        var file = AnimFile.Read(new MemoryStream(bytes), Path);

        Assert.Equal(3, file.Events.Count);
        Assert.Equal(new[] { "hit", "left" }, file.Events[0]);
        Assert.Equal(new[] { "step" }, file.Events[1]);
        Assert.Empty(file.Events[2]);
    }

    [Fact]
    public void EventStringsDecodeAsUtf16()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("root", -1) },
            new[] { new[] { (Vector3.Zero, Identity) } },
            events: new[] { new[] { "FIRE_TIME", "fire\u00e9" } });

        var file = AnimFile.Read(new MemoryStream(bytes), Path);

        Assert.Equal(new[] { "FIRE_TIME", "fire\u00e9" }, file.Events[0]);
    }

    private static byte[] ThreeBoneChain()
    {
        return SyntheticAnimBuilder.Build(
            new[] { ("root", -1), ("child", 0), ("grandchild", 1) },
            new[]
            {
                new[]
                {
                    (new Vector3(1, 0, 0), RotZ90),
                    (new Vector3(0, 2, 0), Identity),
                    (new Vector3(0, 0, 3), RotX90),
                },
            });
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(actual.X, expected.X - Tolerance, expected.X + Tolerance);
        Assert.InRange(actual.Y, expected.Y - Tolerance, expected.Y + Tolerance);
        Assert.InRange(actual.Z, expected.Z - Tolerance, expected.Z + Tolerance);
    }

    private static void AssertQuaternion(Quaternion expected, Quaternion actual)
    {
        Assert.InRange(MathF.Abs(Quaternion.Dot(expected, actual)), 1.0f - Tolerance, 1.0f + Tolerance);
    }
}
