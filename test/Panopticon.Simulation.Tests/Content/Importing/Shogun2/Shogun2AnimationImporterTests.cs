using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.Shogun2;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Logic.Object;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Synthetic checks for the ANIM importer and the shared skeleton conversion. Channels are offsets on the bind:
/// the runtime applies AnimatedOffset * bind (ModelBoneInstance.Matrix), and the tests compose that chain.
/// Conversion rules: deep dive section 5 and <see cref="Shogun2SkeletonImporter"/>. The installed-pack checks are
/// in <c>Shogun2AnimTests</c>.
/// </summary>
public sealed class Shogun2AnimationImporterTests
{
    private const string ClipPath = "animations/test/chain.anim";
    private const string DeerReferencePath = "animations/shogun_animation/battle/animals/deer/reference/deer_ref_skel.anim";
    private const float Tolerance = 1e-4f;

    private static readonly (string Name, int Parent)[] ChainBones =
    {
        ("root", -1),
        ("child", 0),
        ("grandchild", 1),
    };

    [Fact]
    public void StoredNonUnitRotationsImportAsUnitQuaternions()
    {
        var bytes = SyntheticAnimBuilder.Build(
            ChainBones,
            new[]
            {
                new[]
                {
                    (new Vector3(1, 0, 0), Scaled(Euler(0.3f, 0.2f, 0.1f), 1.2f)),
                    (new Vector3(0, 2, 0), Scaled(Euler(-0.5f, 0.4f, 0.0f), 1.2f)),
                    (new Vector3(0, 0, 3), Scaled(Euler(0.9f, -0.2f, 0.6f), 1.2f)),
                },
                new[]
                {
                    (new Vector3(1, 1, 0), Scaled(Euler(0.4f, 0.2f, 0.3f), 1.2f)),
                    (new Vector3(0, 2, 1), Scaled(Euler(-0.2f, 0.7f, 0.1f), 1.2f)),
                    (new Vector3(0, 1, 3), Scaled(Euler(1.0f, -0.4f, 0.5f), 1.2f)),
                },
            });

        var animation = Import(bytes);

        var rotations = animation.Channels
            .Where(channel => channel.ChannelType == ImportedAnimationChannelType.Quaternion)
            .SelectMany(channel => channel.Keyframes)
            .ToList();
        Assert.Equal(6, rotations.Count);
        foreach (var keyframe in rotations)
        {
            Assert.InRange(keyframe.QuaternionValue.Length(), 1.0f - Tolerance, 1.0f + Tolerance);
        }
    }

    [Fact]
    public void SignFlippedRotationsStayContinuousAndKeepTheirRotations()
    {
        var q1 = Euler(0.3f, 0.2f, 0.1f);
        var q2 = Euler(0.5f, -0.1f, 0.4f);
        var plain = SingleBoneClip(new[] { q1, q1, q2 });
        var flipped = SingleBoneClip(new[] { q1, -q1, -q2 });

        var plainRotations = RotationKeyframes(Import(plain), "root");
        var flippedRotations = RotationKeyframes(Import(flipped), "root");

        Assert.Equal(3, flippedRotations.Count);
        for (var f = 1; f < flippedRotations.Count; f++)
        {
            Assert.True(
                Quaternion.Dot(flippedRotations[f - 1], flippedRotations[f]) >= 0.0f,
                $"keyframes {f - 1} and {f} flip hemisphere");
        }

        for (var f = 0; f < flippedRotations.Count; f++)
        {
            Assert.InRange(
                MathF.Abs(Quaternion.Dot(flippedRotations[f], plainRotations[f])),
                1.0f - Tolerance,
                1.0f + Tolerance);
        }
    }

    [Fact]
    public void EngineWorldPositionsComposedFromOffsetsMatchAxisSystemAtFrameZeroAndLaterFrames()
    {
        var bytes = FourBoneClip();
        var clip = AnimFile.Read(new MemoryStream(bytes), ClipPath);
        var animation = Import(bytes);
        var bind = Shogun2SkeletonImporter.CreateSkeleton("test", clip);

        foreach (var f in new[] { 0, 1, 2 })
        {
            var engineWorlds = ComposeRuntimeWorlds(animation, bind, f);
            var sourceWorlds = clip.ComputeWorldTransforms(f);
            for (var b = 0; b < bind.Bones.Count; b++)
            {
                AssertAtAxisSystem(sourceWorlds[b], engineWorlds[b]);
            }
        }
    }

    [Fact]
    public void ReferenceBindIsUsedWhenBoneTableMatches()
    {
        // The reference is a clip with the same bone table at the deer path, with a different frame 0.
        var reference = SyntheticAnimBuilder.Build(
            new[] { ("hips", -1), ("spine", 0), ("arm", 1), ("hand", 2) },
            new[]
            {
                new[]
                {
                    (new Vector3(0, 0, 5), Euler(1.1f, 0.0f, 0.2f)),
                    (new Vector3(2, 0, 0), Euler(0.0f, 0.8f, 0.0f)),
                    (new Vector3(0, 1, 0), Euler(0.0f, 0.0f, -0.6f)),
                    (new Vector3(1, 1, 1), Euler(0.3f, 0.3f, 0.0f)),
                },
            });
        var bytes = FourBoneClip();
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(DeerReferencePath, reference);
        fileSystem.AddFile(ClipPath, bytes);
        var importer = new Shogun2AnimationImporter();
        var animation = importer.ImportAnimation(ClipPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(animation);

        var clip = AnimFile.Read(new MemoryStream(bytes), ClipPath);
        var referenceSkeleton = Shogun2SkeletonImporter.CreateSkeleton(DeerReferencePath, AnimFile.Read(new MemoryStream(reference), DeerReferencePath));
        Assert.Empty(importer.Diagnostics.Notes);

        for (var f = 0; f < clip.FrameCount; f++)
        {
            var engineWorlds = ComposeRuntimeWorlds(animation!, referenceSkeleton, f);
            var sourceWorlds = clip.ComputeWorldTransforms(f);
            for (var b = 0; b < referenceSkeleton.Bones.Count; b++)
            {
                AssertAtAxisSystem(sourceWorlds[b], engineWorlds[b]);
            }
        }
    }

    [Fact]
    public void ClipWithoutMatchingReferenceBindsToItsOwnFrameZeroAndSaysSo()
    {
        var bytes = FourBoneClip();
        var importer = new Shogun2AnimationImporter();
        var context = new AssetImportContext(MemoryWith(bytes), null);

        var animation = importer.ImportAnimation(ClipPath, context);

        Assert.NotNull(animation);
        var note = Assert.Single(importer.Diagnostics.Notes);
        Assert.Contains("no reference skeleton", note);
        Assert.Contains(ClipPath, note);
        var frameZero = animation!.Channels
            .Where(channel => channel.Keyframes.Count > 0)
            .Select(channel => channel.Keyframes[0]);
        foreach (var keyframe in frameZero.Where(k => k.Kind == ImportedKeyframeKind.Quaternion))
        {
            Assert.InRange(MathF.Abs(keyframe.QuaternionValue.W), 1.0f - Tolerance, 1.0f + Tolerance);
        }
    }

    [Fact]
    public void ForearmRollNamesCanonicalizeInSkeletonAndChannels()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("Hips", -1), ("LeftForearmRoll", 0), ("RightForearmRoll", 0) },
            new[] { new[] { (Vector3.Zero, Quaternion.Identity), (Vector3.UnitX, Quaternion.Identity), (Vector3.UnitY, Quaternion.Identity) } });
        var clip = AnimFile.Read(new MemoryStream(bytes), ClipPath);

        var skeleton = Shogun2SkeletonImporter.CreateSkeleton("test", clip);
        var animation = Import(bytes);

        var expected = new[] { "Hips", "LeftForeArmRoll", "RightForeArmRoll" };
        Assert.Equal(expected, skeleton.Bones.Select(bone => bone.Name));
        Assert.Equal(expected, animation.Channels.Select(channel => channel.Target.BoneName).Distinct());
    }

    [Fact]
    public void EveryChannelTargetsASkeletonBoneWithFrameRateTimesAndDuration()
    {
        var frames = new[]
        {
            new[] { (Vector3.Zero, Euler(0.1f, 0.0f, 0.0f)), (Vector3.UnitX, Euler(0.2f, 0.0f, 0.0f)), (Vector3.UnitY, Euler(0.3f, 0.0f, 0.0f)) },
            new[] { (Vector3.Zero, Euler(0.4f, 0.0f, 0.0f)), (Vector3.UnitX, Euler(0.5f, 0.0f, 0.0f)), (Vector3.UnitY, Euler(0.6f, 0.0f, 0.0f)) },
            new[] { (Vector3.Zero, Euler(0.7f, 0.0f, 0.0f)), (Vector3.UnitX, Euler(0.8f, 0.0f, 0.0f)), (Vector3.UnitY, Euler(0.9f, 0.0f, 0.0f)) },
            new[] { (Vector3.Zero, Euler(1.0f, 0.0f, 0.0f)), (Vector3.UnitX, Euler(1.1f, 0.0f, 0.0f)), (Vector3.UnitY, Euler(1.2f, 0.0f, 0.0f)) },
        };
        var bytes = SyntheticAnimBuilder.Build(ChainBones, frames);
        var skeleton = Shogun2SkeletonImporter.CreateSkeleton("test", AnimFile.Read(new MemoryStream(bytes), ClipPath));

        var animation = Import(bytes);

        var boneNames = skeleton.Bones.Select(bone => bone.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(ChainBones.Length * 4, animation.Channels.Count);
        foreach (var channel in animation.Channels)
        {
            Assert.Contains(channel.Target.BoneName, boneNames);
            for (var f = 0; f < channel.Keyframes.Count; f++)
            {
                Assert.InRange(channel.Keyframes[f].Time.TotalSeconds, f / 20.0 - 1e-3, f / 20.0 + 1e-3);
            }
        }

        Assert.Equal(0.15, animation.Duration.TotalSeconds, 3);
        Assert.Equal("chain", animation.Name);
    }

    [Fact]
    public void ImportedAnimationSamplesThroughRuntimeBindToAxisSystemWorlds()
    {
        // Runtime path, no GPU: ModelBoneHierarchy from the imported skeleton, ModelAnimation bound to it, and
        // AnimationInstance sampled at each keyframe time. Bone world = ModelBoneInstance.Matrix * parent world.
        var bytes = FourBoneClip();
        var clip = AnimFile.Read(new MemoryStream(bytes), ClipPath);
        var animation = Import(bytes);
        var hierarchy = new ModelBoneHierarchy(Shogun2SkeletonImporter.CreateSkeleton("test", clip));
        var runtime = ImportedAnimationMaterializer.Materialize(animation);
        var bound = runtime.Bind(hierarchy);

        for (var f = 0; f < clip.FrameCount; f++)
        {
            var sampleTime = animation.Channels[0].Keyframes[f].Time;
            var instances = hierarchy.Bones.Select(bone => new ModelBoneInstance(bone)).ToArray();
            var player = new AnimationInstance(instances, bound, AnimationMode.Once, AnimationFlags.None, null!, null!);
            player.Play();
            player.Update(new TimeInterval(sampleTime, sampleTime));

            var worlds = new Matrix4x4[instances.Length];
            for (var b = 0; b < instances.Length; b++)
            {
                var parent = hierarchy.Bones[b].Parent;
                worlds[b] = instances[b].Matrix * (parent is null ? Matrix4x4.Identity : worlds[parent.Index]);
                AssertAtAxisSystem(clip.ComputeWorldTransforms(f)[b], worlds[b]);
            }
        }
    }

    [Fact]
    public void DuplicateBoneNamesFailWithTheNamedReason()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("Hips", -1), ("Hips", 0) },
            new[] { new[] { (Vector3.Zero, Quaternion.Identity), (Vector3.UnitX, Quaternion.Identity) } });

        var ex = Assert.Throws<InvalidDataException>(() => Import(bytes));

        Assert.Contains(Shogun2SkeletonImporter.DuplicateBoneNamesReason, ex.Message);
        Assert.Contains(ClipPath, ex.Message);
    }

    [Fact]
    public void NonFiniteTranslationFailsWithTheNamedReason()
    {
        var bytes = SyntheticAnimBuilder.Build(
            ChainBones,
            new[] { new[] { (Vector3.Zero, Quaternion.Identity), (new Vector3(float.NaN, 0, 0), Quaternion.Identity), (Vector3.Zero, Quaternion.Identity) } });

        var ex = Assert.Throws<InvalidDataException>(() => Import(bytes));

        Assert.Contains(Shogun2SkeletonImporter.NonFiniteTranslationReason, ex.Message);
        Assert.Contains("bone 1", ex.Message);
    }

    [Fact]
    public void ZeroBoneClipImportsAnimationWithNoChannelsAndNoSkeleton()
    {
        var bytes = SyntheticAnimBuilder.Build(Array.Empty<(string Name, int Parent)>(), new[] { Array.Empty<(Vector3 Translation, Quaternion Rotation)>() });

        var animation = Import(bytes);

        Assert.Empty(animation.Channels);
        var clip = AnimFile.Read(new MemoryStream(bytes), ClipPath);
        var ex = Assert.Throws<InvalidDataException>(() => Shogun2SkeletonImporter.CreateSkeleton("test", clip));
        Assert.Contains(Shogun2SkeletonImporter.NoBonesReason, ex.Message);
    }

    [Fact]
    public void ExternalFormatFactoryRoutesAnimFormatAndKeepsGltf()
    {
        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter(
            Shogun2AnimationImporter.FormatId,
            new ExternalImporterOptions(new GltfImportOptions(), null, null),
            out var animationImporter));
        var anim = Assert.IsType<Shogun2AnimationImporter>(animationImporter);
        Assert.Equal("ANIM", anim.Id);

        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter(
            ExternalAssetInspection.GltfFormatId,
            new ExternalImporterOptions(new GltfImportOptions(), null, null),
            out var gltfImporter));
        Assert.IsType<GltfAnimationImporter>(gltfImporter);

        Assert.False(ExternalFormatFactory.TryCreateAnimationImporter(
            "NOT_A_FORMAT",
            new ExternalImporterOptions(new GltfImportOptions(), null, null),
            out var unknown));
        Assert.Null(unknown);
    }

    [Fact]
    public void MissingClipReturnsNull()
    {
        var context = new AssetImportContext(new MemoryFileSystem(), null);

        Assert.Null(new Shogun2AnimationImporter().ImportAnimation(ClipPath, context));
    }

    [Fact]
    public void ParentAfterChildThrowsWithPathAndBoneName()
    {
        var bytes = SyntheticAnimBuilder.Build(
            new[] { ("a", 1), ("b", -1) },
            new[] { new[] { (Vector3.Zero, Quaternion.Identity), (Vector3.Zero, Quaternion.Identity) } });
        var clip = AnimFile.Read(new MemoryStream(bytes), ClipPath);

        var ex = Assert.Throws<InvalidDataException>(() => Shogun2SkeletonImporter.CreateSkeleton("test", clip));

        Assert.Contains(ClipPath, ex.Message);
        Assert.Contains("'a'", ex.Message);
    }

    [Fact]
    public void TruncatedClipThrowsWithPath()
    {
        var bytes = SyntheticAnimBuilder.Build(
            ChainBones,
            new[] { new[] { (Vector3.Zero, Quaternion.Identity), (Vector3.Zero, Quaternion.Identity), (Vector3.Zero, Quaternion.Identity) } });
        var context = new AssetImportContext(MemoryWith(SyntheticAnimBuilder.Truncate(bytes, bytes.Length - 8)), null);

        var ex = Assert.Throws<InvalidDataException>(() => new Shogun2AnimationImporter().ImportAnimation(ClipPath, context));

        Assert.Contains(ClipPath, ex.Message);
    }

    private static ImportedAnimation Import(byte[] bytes)
    {
        var animation = new Shogun2AnimationImporter().ImportAnimation(ClipPath, new AssetImportContext(MemoryWith(bytes), null));
        Assert.NotNull(animation);
        return animation!;
    }

    private static MemoryFileSystem MemoryWith(byte[] bytes)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, bytes);
        return fileSystem;
    }

    /// <summary>Four bones in a chain with non-trivial poses over three frames; the chain names match the deer test reference.</summary>
    private static byte[] FourBoneClip()
    {
        var bones = new[] { ("hips", -1), ("spine", 0), ("arm", 1), ("hand", 2) };
        var frames = new List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>>();
        for (var f = 0; f < 3; f++)
        {
            var frame = new List<(Vector3 Translation, Quaternion Rotation)>();
            for (var b = 0; b < bones.Length; b++)
            {
                var rotation = Euler(0.37f * (b + 1) + 0.5f * f, 0.21f * b - 0.3f * f, 0.45f * (b + 2) - 0.2f * f);
                var translation = new Vector3(0.5f * b + 0.1f * f, 1.0f + 0.25f * b, -0.75f * b + 0.3f * f);
                frame.Add((translation, rotation));
            }

            frames.Add(frame);
        }

        return SyntheticAnimBuilder.Build(bones, frames);
    }

    /// <summary>
    /// World matrices composed as the runtime does: each bone's animated matrix is AnimatedOffset * bind (offset from
    /// the channels, bind from the skeleton), and each world is that matrix times the parent world.
    /// </summary>
    private static Matrix4x4[] ComposeRuntimeWorlds(ImportedAnimation animation, ImportedSkeleton bind, int frame)
    {
        var worlds = new Matrix4x4[bind.Bones.Count];
        for (var b = 0; b < bind.Bones.Count; b++)
        {
            var bone = bind.Bones[b];
            var translation = new Vector3(
                FloatKeyframe(animation, bone.Name, ImportedAnimationChannelType.TranslationX, frame),
                FloatKeyframe(animation, bone.Name, ImportedAnimationChannelType.TranslationY, frame),
                FloatKeyframe(animation, bone.Name, ImportedAnimationChannelType.TranslationZ, frame));
            var rotation = QuaternionKeyframe(animation, bone.Name, frame);
            var offset = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
            var animated = offset * bone.BindLocalMatrix;
            worlds[b] = bone.ParentIndex < 0 ? animated : animated * worlds[bone.ParentIndex];
        }

        return worlds;
    }

    private static byte[] SingleBoneClip(IReadOnlyList<Quaternion> rotations)
    {
        var frames = rotations
            .Select(rotation => (IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>)new[] { (Vector3.UnitY, rotation) })
            .ToList();
        return SyntheticAnimBuilder.Build(new[] { ("root", -1) }, frames);
    }

    private static List<Quaternion> RotationKeyframes(ImportedAnimation animation, string bone)
    {
        var channel = animation.Channels.Single(c => c.Target.BoneName == bone && c.ChannelType == ImportedAnimationChannelType.Quaternion);
        return channel.Keyframes.Select(keyframe => keyframe.QuaternionValue).ToList();
    }

    private static float FloatKeyframe(ImportedAnimation animation, string bone, ImportedAnimationChannelType type, int frame)
    {
        var channel = animation.Channels.Single(c => c.Target.BoneName == bone && c.ChannelType == type);
        return channel.Keyframes[frame].FloatValue;
    }

    private static Quaternion QuaternionKeyframe(ImportedAnimation animation, string bone, int frame)
    {
        var channel = animation.Channels.Single(c => c.Target.BoneName == bone && c.ChannelType == ImportedAnimationChannelType.Quaternion);
        return channel.Keyframes[frame].QuaternionValue;
    }

    private static void AssertAtAxisSystem(Matrix4x4 sourceWorld, Matrix4x4 engineWorld)
    {
        var expected = Shogun2AxisSystem.ToEnginePosition(sourceWorld.Translation);
        var actual = engineWorld.Translation;
        Assert.InRange(actual.X, expected.X - Tolerance, expected.X + Tolerance);
        Assert.InRange(actual.Y, expected.Y - Tolerance, expected.Y + Tolerance);
        Assert.InRange(actual.Z, expected.Z - Tolerance, expected.Z + Tolerance);
    }

    private static Quaternion Euler(float yaw, float pitch, float roll)
    {
        return Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll);
    }

    private static Quaternion Scaled(Quaternion value, float scale)
    {
        return new Quaternion(value.X * scale, value.Y * scale, value.Z * scale, value.W * scale);
    }
}
