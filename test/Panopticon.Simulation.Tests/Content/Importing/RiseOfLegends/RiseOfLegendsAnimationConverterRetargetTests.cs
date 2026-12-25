#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Re-parented retarget tests over a nontrivial wholly synthetic fixture: a
/// root-parented grip0 node against a hand-child target grip0, a rotating and
/// translating hand under a rotated parent chain, non-identity stored node
/// quaternions on both skeletons, and different target bone lengths; no
/// installed game file participates. The converted grip0 track, composed
/// through the runtime product AnimatedOffset * bind and the parent chain of
/// the converted channels, must equal the independent hand-written
/// expectation K^-1 * K_src * (source grip relative to the source hand) *
/// target hand world at every union key time; the same-parent hand and spine
/// tracks must stay byte-identical to the raw stored keys the converter has
/// always emitted; and a target parent that names no source bone fails
/// classified with no fallback.
/// </summary>
public sealed class RiseOfLegendsAnimationConverterRetargetTests
{
    private const string ClipPath = "synthetic/clip.bha-legends";
    private const string ModelPath = "synthetic/model.bh3-legends";
    private const float UnitScale = 1.15f;

    // Hand-written literal of RiseOfLegendsModelImporter.LegendsToEngineScale.
    private const float Calibration = 0.012571f;

    private static readonly Quaternion StoredIdentity = new(0f, 0f, 0f, 1f);

    // The measured root-parented grip0 stored quaternion: a cyclic axis permutation.
    private static readonly Quaternion StoredGripPermutation = new(-0.5f, -0.5f, -0.5f, 0.5f);

    // Target grip0 stored quaternion: 45 degrees about Z, exercising the R(qt)^-1 factor.
    private static readonly Quaternion StoredGripTarget = new(0f, 0f, 0.38268343f, 0.92387953f);

    // Hand and grip key rotation: 0.6/0.8 normalizes exactly, so the same-parent passthrough
    // is exact to the stored float.
    private static readonly Quaternion StoredHandKey = new(0f, 0.6f, 0f, 0.8f);

    private static readonly KeySpec[] RootKeys = { new(1f, StoredIdentity, new Vector3(1f, -2f, 0.5f), 1f) };
    private static readonly KeySpec[] SpineKeys = { new(1f, StoredIdentity, Vector3.Zero, 1f) };
    private static readonly KeySpec[] HandKeys =
    {
        new(0.5f, StoredHandKey, Vector3.Zero, 1f),
        new(0.5f, StoredHandKey, new Vector3(3f, -1f, 2f), 1f),
    };
    private static readonly KeySpec[] GripKeys =
    {
        new(0.5f, StoredIdentity, new Vector3(2f, 0f, -1f), 1f),
        new(0.5f, StoredHandKey, new Vector3(-1f, 4f, 0f), 1f),
    };

    // Source binds: root at the origin, spine rotated 90 degrees about Y with a 5 unit length,
    // hand 4 units further, grip0 a root child at 1 unit.
    private static readonly Quaternion StoredSpine = new(0f, 0.70710678f, 0f, 0.70710678f);
    private static readonly Vector3[] SourceTranslations = { new(0f, 0f, 0f), new(0f, 0f, 5f), new(0f, 0f, 4f), new(0f, 0f, 1f) };

    // Target binds: same names and parents for root, spine, and hand, different bone lengths,
    // and grip0 re-parented under the hand with a non-identity stored rotation.
    private static readonly Vector3[] TargetTranslations = { new(0f, 0f, 2f), new(0f, 0f, 7f), new(0f, 0f, 3f), new(0.5f, -0.25f, 0.75f) };

    private static readonly TimeSpan HalfSecond = TimeSpan.FromTicks(5_000_000);

    // Midpoint composition carries the keyframe discretization of the re-derived trajectory
    // between two emitted union keys; the bounds pin the measured deviation (0.0016 units and
    // 9.2e-05 rotation on this fixture).
    private const float MidpointTranslationTolerance = 0.002f;
    private const float MidpointRotationTolerance = 0.0002f;

    [Fact]
    public void ReparentedGrip_ComposesToKInverseTimesKSourceTimesSourceRelativeTimesHand()
    {
        var animation = ConvertFixture();

        var target = TargetModel();
        var gripBind = Bind(target.Bones[3], rootFactor: 1f);

        // Runtime composition of the converted grip0 channels at its two union key times.
        var gripWorlds = new[]
        {
            OffsetAt(animation, 3, TimeSpan.Zero) * gripBind * TargetChainWorld(animation, target, 2, TimeSpan.Zero),
            OffsetAt(animation, 3, HalfSecond) * gripBind * TargetChainWorld(animation, target, 2, HalfSecond),
        };

        // Independent expectation from the fixture literals: K^-1 * K_src * (srcGrip rel srcHand)
        // * target hand world, posed at each union key time.
        var source = SourceModel();
        var clip = Clip();
        var kSource = Matrix4x4.CreateFromQuaternion(NormalizeStored(StoredGripPermutation));
        var kTargetInverse = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(NormalizeStored(StoredGripTarget)));
        foreach (var time in new[] { TimeSpan.Zero, HalfSecond })
        {
            var posed = PoseSource(source, clip, time);
            var relative = posed[3] * Invert(posed[2]);
            var expected = kTargetInverse * kSource * relative * TargetChainWorld(animation, target, 2, time);
            AssertCloseMatrix(expected, gripWorlds[time == TimeSpan.Zero ? 0 : 1]);
        }
    }

    [Fact]
    public void ReparentedGrip_ChannelTimes_AreTheUnionOfTheChainKeyTimes()
    {
        var animation = ConvertFixture();

        Assert.Equal(new[] { TimeSpan.Zero, HalfSecond }, Times(animation, 3, ImportedAnimationChannelType.TranslationX));
        Assert.Equal(new[] { TimeSpan.Zero, HalfSecond }, Times(animation, 3, ImportedAnimationChannelType.Quaternion));
    }

    [Fact]
    public void SameParentTracks_StayByteIdenticalToTheRawStoredKeys()
    {
        var animation = ConvertFixture();

        // The root, spine, and hand tracks keep their source parent names on the target, so they
        // must carry the raw stored keys exactly as the converter always emitted them.
        Assert.Equal(new[] { TimeSpan.Zero }, Times(animation, 0, ImportedAnimationChannelType.TranslationX));
        Assert.Equal(1f, Channel(animation, 0, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(-2f, Channel(animation, 0, ImportedAnimationChannelType.TranslationY).Keyframes[0].FloatValue);
        Assert.Equal(0.5f, Channel(animation, 0, ImportedAnimationChannelType.TranslationZ).Keyframes[0].FloatValue);
        Assert.Equal(1f, Channel(animation, 0, ImportedAnimationChannelType.Scale).Keyframes[0].FloatValue);

        Assert.Equal(new[] { TimeSpan.Zero }, Times(animation, 1, ImportedAnimationChannelType.TranslationX));
        Assert.Equal(0f, Channel(animation, 1, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);

        Assert.Equal(new[] { TimeSpan.Zero, HalfSecond }, Times(animation, 2, ImportedAnimationChannelType.TranslationX));
        Assert.Equal(0f, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes[0].FloatValue);
        Assert.Equal(3f, Channel(animation, 2, ImportedAnimationChannelType.TranslationX).Keyframes[1].FloatValue);
        Assert.Equal(-1f, Channel(animation, 2, ImportedAnimationChannelType.TranslationY).Keyframes[1].FloatValue);
        Assert.Equal(2f, Channel(animation, 2, ImportedAnimationChannelType.TranslationZ).Keyframes[1].FloatValue);
        Assert.Equal(1f, Channel(animation, 2, ImportedAnimationChannelType.Scale).Keyframes[0].FloatValue);

        // The stored 0.6/0.8 key rotation normalizes to itself, so the conjugate is exact.
        Assert.Equal(Quaternion.Conjugate(StoredHandKey), Channel(animation, 2, ImportedAnimationChannelType.Quaternion).Keyframes[0].QuaternionValue);
        Assert.Equal(Quaternion.Conjugate(StoredHandKey), Channel(animation, 2, ImportedAnimationChannelType.Quaternion).Keyframes[1].QuaternionValue);
    }

    [Fact]
    public void StaggeredKeyTimes_SampleSourceByRuntimeInterpolation()
    {
        // Hand keys at 0/0.5/1.0 s against grip keys at 0/0.4/1.0 s: at the union times 0.4 and
        // 0.5 one of the two chains has no key of its own and must be sampled by the runtime's
        // interpolation, never by holding a foreign key.
        var source = SourceModel();
        var target = TargetModel();
        var animation = RiseOfLegendsAnimationConverter.Convert(StaggeredClip(), source, target, "synthetic", UnitScale);

        var gripBind = Bind(target.Bones[3], rootFactor: 1f);
        var kSource = Matrix4x4.CreateFromQuaternion(NormalizeStored(StoredGripPermutation));
        var kTargetInverse = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(NormalizeStored(StoredGripTarget)));
        var exact = new[]
        {
            TimeSpan.Zero,
            TimeSpan.FromTicks(4_000_000),
            TimeSpan.FromTicks(5_000_000),
            TimeSpan.FromSeconds(1),
        };
        foreach (var time in exact)
        {
            var posed = PoseSourceInterpolated(source, StaggeredClip(), time);
            var relative = posed[3] * Invert(posed[2]);
            var expected = kTargetInverse * kSource * relative * SampleChainWorld(animation, target, 2, time);
            var composed = SampleOffset(animation, 3, time) * gripBind * SampleChainWorld(animation, target, 2, time);
            AssertCloseMatrix(expected, composed);
        }

        // The midpoint composes through interpolated emitted keys, so it carries the keyframe
        // discretization of the re-derived trajectory; the bound pins the measured deviation.
        var midpoint = TimeSpan.FromTicks(4_500_000);
        var posedMid = PoseSourceInterpolated(source, StaggeredClip(), midpoint);
        var relativeMid = posedMid[3] * Invert(posedMid[2]);
        var expectedMid = kTargetInverse * kSource * relativeMid * SampleChainWorld(animation, target, 2, midpoint);
        var composedMid = SampleOffset(animation, 3, midpoint) * gripBind * SampleChainWorld(animation, target, 2, midpoint);
        var deviation = Vector3.Distance(Translation(expectedMid), Translation(composedMid));
        Assert.True(
            deviation <= MidpointTranslationTolerance,
            $"midpoint translation deviates {deviation}, bound {MidpointTranslationTolerance}.");
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                var rotationDeviation = MathF.Abs(expectedMid[row, column] - composedMid[row, column]);
                Assert.True(
                    rotationDeviation <= MidpointRotationTolerance,
                    $"midpoint rotation [{row},{column}] deviates {rotationDeviation}, bound {MidpointRotationTolerance}.");
            }
        }
    }

    [Fact]
    public void TargetParentWithoutSourceBone_ThrowsSourceParentMissingWithoutFallback()
    {
        // The target parents grip0 under "mitten", a name no source bone carries; the hand itself
        // still maps, so the failure is exactly the missing X, never a target_missing.
        var source = SourceModel();
        var target = Bh3LegendsFile.Read(BoneModel(
            new[] { "root $$$", "spine", "hand", "mitten", "grip0 $$$" },
            new[] { -1, 0, 1, 2, 3 },
            new[] { new Vector3(0f, 0f, 2f), new(0f, 0f, 7f), new(0f, 0f, 3f), Vector3.Zero, new(0.5f, -0.25f, 0.75f) },
            new[] { StoredIdentity, StoredIdentity, StoredIdentity, StoredIdentity, StoredGripTarget }),
            ModelPath);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => RiseOfLegendsAnimationConverter.Convert(Clip(), source, target, "synthetic", UnitScale));

        Assert.Equal(RiseOfLegendsAnimationConverter.SourceParentMissingReason, exception.Reason);
    }

    // ---- fixture composition ------------------------------------------------------------------

    private static ImportedAnimation ConvertFixture()
    {
        var source = SourceModel();
        var target = TargetModel();
        return RiseOfLegendsAnimationConverter.Convert(Clip(), source, target, "synthetic", UnitScale);
    }

    private static BhaLegendsFile Clip()
        // One root tree in preorder: root, then spine with its hand child, then the root-child
        // grip0, giving the parent sequence (-1, 0, 1, 0) of the source skeleton.
        => BhaLegendsFile.Read(SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(new[] { Key(RootKeys[0]) }),
                SyntheticBhaLegendsBuilder.Track(
                    SyntheticBhaLegendsBuilder.Keys(new[] { Key(SpineKeys[0]) }),
                    SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(HandKeys.Select(Key).ToArray()))),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(GripKeys.Select(Key).ToArray())))), ClipPath);

    private static byte[] Key(KeySpec key)
        => SyntheticBhaLegendsBuilder.Key(key.Duration, key.Rotation, key.Translation, key.Scale);

    /// <summary>
    /// Staggered keys over the same tree and skeletons: hand keys at 0/0.5/1.0 s, grip keys at
    /// 0/0.4/1.0 s, so the union 0.4 and 0.5 each find one chain off its own key grid.
    /// </summary>
    private static BhaLegendsFile StaggeredClip()
    {
        var handKeys = new KeySpec[]
        {
            new(0.5f, StoredIdentity, Vector3.Zero, 1f),
            new(0.5f, StoredHandKey, new Vector3(3f, -1f, 2f), 1f),
            new(0f, StoredIdentity, new Vector3(1f, 1f, 1f), 1f),
        };
        var gripKeys = new KeySpec[]
        {
            new(0.4f, StoredIdentity, new Vector3(2f, 0f, -1f), 1f),
            new(0.6f, StoredHandKey, new Vector3(-1f, 4f, 0f), 1f),
            new(0f, StoredIdentity, new Vector3(0f, 2f, 1f), 1f),
        };
        return BhaLegendsFile.Read(SyntheticBhaLegendsBuilder.Clip(
            SyntheticBhaLegendsBuilder.Track(
                SyntheticBhaLegendsBuilder.Keys(new[] { Key(RootKeys[0]) }),
                SyntheticBhaLegendsBuilder.Track(
                    SyntheticBhaLegendsBuilder.Keys(new[] { Key(SpineKeys[0]) }),
                    SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(handKeys.Select(Key).ToArray()))),
                SyntheticBhaLegendsBuilder.Track(SyntheticBhaLegendsBuilder.Keys(gripKeys.Select(Key).ToArray())))), ClipPath);
    }

    private static Bh3LegendsFile SourceModel()
        => Bh3LegendsFile.Read(BoneModel(
            new[] { "root$$$", "spine", "hand", "grip0 $$$" },
            new[] { -1, 0, 1, 0 },
            SourceTranslations,
            new[] { StoredIdentity, StoredSpine, StoredIdentity, StoredGripPermutation }), ModelPath);

    private static Bh3LegendsFile TargetModel()
        => Bh3LegendsFile.Read(BoneModel(
            new[] { "root $$$", "spine", "hand", "grip0 $$$" },
            new[] { -1, 0, 1, 2 },
            TargetTranslations,
            new[] { StoredIdentity, StoredIdentity, StoredIdentity, StoredGripTarget }), ModelPath);

    /// <summary>A preorder bone tree with the given names, parent indices, translations, and stored rotations.</summary>
    private static byte[] BoneModel(string[] names, int[] parents, Vector3[] translations, Quaternion[] rotations)
    {
        var nodes = new byte[names.Length][];
        for (var i = names.Length - 1; i >= 0; i--)
        {
            var children = new List<byte[]> { SyntheticBh3LegendsBuilder.BoneRecord(names[i], 0, i == 0 ? 1 : 0, rotations[i], translations[i], 1f, 0) };
            for (var j = 0; j < names.Length; j++)
            {
                if (parents[j] == i)
                {
                    children.Add(nodes[j]);
                }
            }

            nodes[i] = SyntheticBh3LegendsBuilder.BoneNode(children.ToArray());
        }

        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(new[] { new Vector3(0.5f, 0f, 0f) }),
            SyntheticBh3LegendsBuilder.NormalsChunk(new[] { new Vector3(0f, 0f, 1f) }),
            SyntheticBh3LegendsBuilder.UvChunk(new[] { new Vector2(0f, 0f) }),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 0, 0));
        return SyntheticBh3LegendsBuilder.Model(mesh, nodes[0]);
    }

    // ---- independent expectation helpers ------------------------------------------------------

    /// <summary>
    /// Source pose by the runtime reading at one union key time: local =
    /// AnimatedOffset * bind, offset rotation the conjugated stored key, no
    /// calibration scale. Every chain track sits exactly on one of its own
    /// keys at a union time; a track with fewer keys holds its last one.
    /// </summary>
    private static Dictionary<int, Matrix4x4> PoseSource(Bh3LegendsFile model, BhaLegendsFile clip, TimeSpan time)
    {
        var world = new Dictionary<int, Matrix4x4>();
        for (var i = 0; i < model.Bones.Count; i++)
        {
            var key = KeyAtTime(clip.Tracks[i], time);
            var offset = Matrix4x4.CreateScale(key.Scale)
                * Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(NormalizeStored(key.Rotation)))
                * Matrix4x4.CreateTranslation(key.Translation);
            var local = offset * Bind(model.Bones[i], rootFactor: 1f);
            world[i] = model.Bones[i].ParentIndex < 0 ? local : local * world[model.Bones[i].ParentIndex];
        }

        return world;
    }

    /// <summary>The key whose interval contains the time under the interval-to-next reading.</summary>
    private static BhaLegendsKey KeyAtTime(BhaLegendsTrack track, TimeSpan time)
    {
        var cumulative = TimeSpan.Zero;
        var held = track.Keys[0];
        foreach (var key in track.Keys)
        {
            if (time < cumulative)
            {
                break;
            }

            held = key;
            cumulative += TimeSpan.FromTicks((long)Math.Round(key.Duration * TimeSpan.TicksPerSecond));
        }

        return held;
    }

    /// <summary>
    /// World of the target bone's chain composed from the converted channels
    /// at one union key time: runtime offset times the bind built with the
    /// unit factor on the root only.
    /// </summary>
    private static Matrix4x4 TargetChainWorld(ImportedAnimation animation, Bh3LegendsFile target, int bone, TimeSpan time)
    {
        var chain = new List<int>();
        for (var current = bone; current >= 0; current = target.Bones[current].ParentIndex)
        {
            chain.Add(current);
        }

        var world = Matrix4x4.Identity;
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var index = chain[i];
            var local = OffsetAt(animation, index, time) * Bind(target.Bones[index], index == 0 ? UnitScale * Calibration : 1f);
            world = local * world;
        }

        return world;
    }

    /// <summary>The runtime offset composed from the converted channels of one bone at a union key time.</summary>
    private static Matrix4x4 OffsetAt(ImportedAnimation animation, int bone, TimeSpan time)
    {
        var index = IndexAtTime(Channel(animation, bone, ImportedAnimationChannelType.Quaternion).Keyframes, time);
        var rotation = Channel(animation, bone, ImportedAnimationChannelType.Quaternion).Keyframes[index].QuaternionValue;
        var translation = new Vector3(
            Channel(animation, bone, ImportedAnimationChannelType.TranslationX).Keyframes[index].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationY).Keyframes[index].FloatValue,
            Channel(animation, bone, ImportedAnimationChannelType.TranslationZ).Keyframes[index].FloatValue);
        var scale = Channel(animation, bone, ImportedAnimationChannelType.Scale).Keyframes[index].FloatValue;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    /// <summary>Index of the keyframe at or before the time; union times land exactly on keys.</summary>
    private static int IndexAtTime(IReadOnlyList<ImportedKeyframe> keyframes, TimeSpan time)
    {
        var index = 0;
        for (var i = 0; i < keyframes.Count; i++)
        {
            if (keyframes[i].Time <= time)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    /// <summary>
    /// Samples one raw clip track the way the runtime samples its non-step channels: linear
    /// between keys with float-millisecond amounts, Quaternion.Slerp for rotations, the last key
    /// held past its own end. Union times of staggered tracks land between keys here.
    /// </summary>
    private static (Quaternion Rotation, Vector3 Translation, float Scale) SampleTrack(BhaLegendsTrack track, TimeSpan time)
    {
        var keys = track.Keys;
        var starts = new TimeSpan[keys.Count];
        double cumulative = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            starts[i] = TimeSpan.FromTicks((long)Math.Round(cumulative * TimeSpan.TicksPerSecond));
            cumulative += keys[i].Duration;
        }

        if (time >= starts[^1])
        {
            return (Conjugated(keys[^1]), keys[^1].Translation, keys[^1].Scale);
        }

        var previous = 0;
        for (var i = 0; i < keys.Count - 1; i++)
        {
            if (starts[i] <= time && time < starts[i + 1])
            {
                previous = i;
                break;
            }
        }

        var next = previous + 1;
        var progress = (float)(time - starts[previous]).TotalMilliseconds;
        var duration = (float)(starts[next] - starts[previous]).TotalMilliseconds;
        var amount = duration != 0 ? progress / duration : 0f;
        return (
            Quaternion.Slerp(Conjugated(keys[previous]), Conjugated(keys[next]), amount),
            Vector3.Lerp(keys[previous].Translation, keys[next].Translation, amount),
            keys[previous].Scale + (amount * (keys[next].Scale - keys[previous].Scale)));
    }

    private static Quaternion Conjugated(BhaLegendsKey key)
        => Quaternion.Conjugate(NormalizeStored(key.Rotation));

    /// <summary>
    /// Source pose by the runtime reading at any time: local = AnimatedOffset * bind with each
    /// track sampled by interpolation, no calibration scale.
    /// </summary>
    private static Dictionary<int, Matrix4x4> PoseSourceInterpolated(Bh3LegendsFile model, BhaLegendsFile clip, TimeSpan time)
    {
        var world = new Dictionary<int, Matrix4x4>();
        for (var i = 0; i < model.Bones.Count; i++)
        {
            var (rotation, translation, scale) = SampleTrack(clip.Tracks[i], time);
            var offset = Matrix4x4.CreateScale(scale)
                * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(translation);
            var local = offset * Bind(model.Bones[i], rootFactor: 1f);
            world[i] = model.Bones[i].ParentIndex < 0 ? local : local * world[model.Bones[i].ParentIndex];
        }

        return world;
    }

    /// <summary>
    /// The runtime offset composed from the converted channels at any time: linear between keys
    /// with float-millisecond amounts, Quaternion.Slerp for rotations, last key held past the
    /// channel end.
    /// </summary>
    private static Matrix4x4 SampleOffset(ImportedAnimation animation, int bone, TimeSpan time)
    {
        var keyframes = Channel(animation, bone, ImportedAnimationChannelType.Quaternion).Keyframes;
        var last = keyframes.Count - 1;
        var previous = IndexAtTime(keyframes, time);
        var next = previous;
        var amount = 0f;
        if (previous < last)
        {
            next = previous + 1;
            var progress = (float)(time - keyframes[previous].Time).TotalMilliseconds;
            var duration = (float)(keyframes[next].Time - keyframes[previous].Time).TotalMilliseconds;
            amount = duration != 0 ? progress / duration : 0f;
        }

        var rotation = Quaternion.Slerp(keyframes[previous].QuaternionValue, keyframes[next].QuaternionValue, amount);
        var x = Channel(animation, bone, ImportedAnimationChannelType.TranslationX).Keyframes;
        var y = Channel(animation, bone, ImportedAnimationChannelType.TranslationY).Keyframes;
        var z = Channel(animation, bone, ImportedAnimationChannelType.TranslationZ).Keyframes;
        var scale = Channel(animation, bone, ImportedAnimationChannelType.Scale).Keyframes;
        var translation = new Vector3(
            MathUtility.Lerp(x[previous].FloatValue, x[next].FloatValue, amount),
            MathUtility.Lerp(y[previous].FloatValue, y[next].FloatValue, amount),
            MathUtility.Lerp(z[previous].FloatValue, z[next].FloatValue, amount));
        return Matrix4x4.CreateScale(MathUtility.Lerp(scale[previous].FloatValue, scale[next].FloatValue, amount))
            * Matrix4x4.CreateFromQuaternion(rotation)
            * Matrix4x4.CreateTranslation(translation);
    }

    /// <summary>World of the target bone's chain from the converted channels sampled at any time.</summary>
    private static Matrix4x4 SampleChainWorld(ImportedAnimation animation, Bh3LegendsFile target, int bone, TimeSpan time)
    {
        var chain = new List<int>();
        for (var current = bone; current >= 0; current = target.Bones[current].ParentIndex)
        {
            chain.Add(current);
        }

        var world = Matrix4x4.Identity;
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var index = chain[i];
            var local = SampleOffset(animation, index, time) * Bind(target.Bones[index], index == 0 ? UnitScale * Calibration : 1f);
            world = local * world;
        }

        return world;
    }

    private static Matrix4x4 Bind(Bh3LegendsBone bone, float rootFactor)
    {
        return Matrix4x4.CreateScale(bone.Scale * rootFactor)
            * Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(bone.LocalRotation))
            * Matrix4x4.CreateTranslation(bone.LocalTranslation * rootFactor);
    }

    private static Quaternion NormalizeStored(Quaternion stored)
    {
        double x = stored.X, y = stored.Y, z = stored.Z, w = stored.W;
        var norm = Math.Sqrt((x * x) + (y * y) + (z * z) + (w * w));
        return new Quaternion((float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
    }

    private static Matrix4x4 Invert(Matrix4x4 matrix)
    {
        Matrix4x4.Invert(matrix, out var inverse);
        return inverse;
    }

    private static TimeSpan[] Times(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => Channel(animation, bone, type).Keyframes.Select(keyframe => keyframe.Time).ToArray();

    private static ImportedAnimationChannel Channel(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => animation.Channels.Single(channel =>
            channel.Target.Kind == ImportedAnimationTargetKind.DirectIndex
            && channel.Target.DirectIndex == bone
            && channel.ChannelType == type);

    private static void AssertCloseMatrix(Matrix4x4 expected, Matrix4x4 actual)
    {
        Assert.True(Vector3.Distance(Translation(expected), Translation(actual)) <= 1e-3f,
            $"translation expected {Translation(expected)} but was {Translation(actual)}");
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                var e = expected[row, column];
                var a = actual[row, column];
                Assert.True(MathF.Abs(e - a) <= 1e-4f, $"rotation [{row},{column}] expected {e} but was {a}");
            }
        }
    }

    private static Vector3 Translation(Matrix4x4 matrix) => new(matrix.M41, matrix.M42, matrix.M43);
}
