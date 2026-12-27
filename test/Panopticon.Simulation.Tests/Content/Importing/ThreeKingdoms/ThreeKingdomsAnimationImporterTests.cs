#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.Pack;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Logic.Object;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Synthetic tests for <see cref="ThreeKingdomsAnimationImporter"/>. Expected engine transforms are literal values
/// derived by hand from the source-to-engine mapping (translation (x, y, z) -> (z, -x, y); quaternion
/// (x, y, z, w) -> (-z, x, -y, w)). Expected values are composed only with framework Matrix4x4 and Quaternion
/// operations, never with the importer's conversion helpers.
/// </summary>
public sealed class ThreeKingdomsAnimationImporterTests
{
    private const string ClipPath = "animations/synthetic/clip.anim";
    private const string ChainSkeletonName = "chain_skel";
    private const float Tolerance = 1e-4f;

    // 1/sqrt(2): engine quaternion components of a 90 degree rotation about X (or about Y for the static pose).
    private const float Half = 0.70710678f;

    // sin and cos of 22.5 degrees: the half-way slerp of a 45 degree rotation about X.
    private const float SinQuarter = 0.38268343f;
    private const float CosQuarter = 0.92387953f;

    [Theory]
    [InlineData(20f)]
    [InlineData(30f)]
    [InlineData(60f)]
    public void MixedStaticAnimatedAndAbsentTracksProduceExpectedChannelsAndKeys(float fps)
    {
        const int frameCount = 7;
        const float duration = 0.35f;
        byte[] reference = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(
            ("root", -1, new Vector3(1, 0, 0), Raw(0, 0, 23170, 23170)),
            ("child", 0, new Vector3(0, 0, 2), Raw(0, 0, 0, 32767)),
            ("grand", 1, new Vector3(0, 1, 0), Raw(0, 0, 0, 32767)),
            ("leaf", 2, Vector3.Zero, Raw(0, 0, 0, 32767)));
        byte[] clip = BuildClip(ChainSkeletonName, fps, duration, frameCount, new[]
        {
            // Static translation, animated rotation.
            new ClipBone("root", -1)
            {
                StaticTranslation = new Vector3(3, 2, 1),
                AnimatedRotation = Enumerable.Range(0, frameCount).Select(k => Raw(0, 0, 100 * k, 32767)).ToArray(),
            },

            // Animated translation, absent rotation.
            new ClipBone("child", 0)
            {
                AnimatedTranslation = Enumerable.Range(0, frameCount).Select(k => new Vector3(k, 0, 1)).ToArray(),
            },

            // Absent translation, static rotation.
            new ClipBone("grand", 1)
            {
                StaticRotation = Raw(0, 0, 0, 32767),
            },

            // Absent in both tracks: no channels.
            new ClipBone("leaf", 2),
        });

        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ThreeKingdomsSkeletonImporter.SkeletonPath(ChainSkeletonName), reference);
        fileSystem.AddFile(ClipPath, clip);
        ImportedAnimation? imported = new ThreeKingdomsAnimationImporter().ImportAnimation(ClipPath, Context(fileSystem));

        Assert.NotNull(imported);
        Assert.Equal("clip", imported!.Name);
        Assert.Equal(TimeSpan.FromSeconds(duration), imported.Duration);
        Assert.Equal(8, imported.Channels.Count);
        AssertChannel(imported.Channels[0], "root", ImportedAnimationChannelType.TranslationX, 1, true, fps);
        AssertChannel(imported.Channels[1], "root", ImportedAnimationChannelType.TranslationY, 1, true, fps);
        AssertChannel(imported.Channels[2], "root", ImportedAnimationChannelType.TranslationZ, 1, true, fps);
        AssertChannel(imported.Channels[3], "root", ImportedAnimationChannelType.Quaternion, frameCount, false, fps);
        AssertChannel(imported.Channels[4], "child", ImportedAnimationChannelType.TranslationX, frameCount, false, fps);
        AssertChannel(imported.Channels[5], "child", ImportedAnimationChannelType.TranslationY, frameCount, false, fps);
        AssertChannel(imported.Channels[6], "child", ImportedAnimationChannelType.TranslationZ, frameCount, false, fps);
        AssertChannel(imported.Channels[7], "grand", ImportedAnimationChannelType.Quaternion, 1, true, fps);
        Assert.DoesNotContain(imported.Channels, channel => channel.Target.BoneName == "leaf");
        Assert.DoesNotContain(imported.Channels, channel => channel.ChannelType == ImportedAnimationChannelType.Scale);
    }

    [Fact]
    public void ZeroBoneClipReturnsEmptyAnimationWithoutLoadingAReferenceSkeleton()
    {
        byte[] clip = new ThreeKingdomsAnimBuilder
        {
            SkeletonName = "nowhere",
            FramesPerSecond = 30,
            DurationSeconds = 0.5f,
            Frames = { new ThreeKingdomsAnimBuilder.Frame() },
        }.Build();
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, clip);

        ImportedAnimation? imported = new ThreeKingdomsAnimationImporter().ImportAnimation(ClipPath, Context(fileSystem));

        Assert.NotNull(imported);
        Assert.Equal("clip", imported!.Name);
        Assert.Equal(TimeSpan.FromSeconds(0.5f), imported.Duration);
        Assert.Empty(imported.Channels);
    }

    [Fact]
    public void FixedTimePlaybackMatchesHandComputedChainWithNonidentityBind()
    {
        // Bind, engine space: root translation (0, -1, 0), rotation (-s, 0, 0, s); child translation (2, 0, 0), identity.
        byte[] reference = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(
            ("root", -1, new Vector3(1, 0, 0), Raw(0, 0, 23170, 23170)),
            ("child", 0, new Vector3(0, 0, 2), Raw(0, 0, 0, 32767)));
        byte[] clip = BuildClip(ChainSkeletonName, 10f, 0.2f, 2, new[]
        {
            new ClipBone("root", -1)
            {
                // Frame 1 is engine translation (0, -1, 2) and identity rotation.
                AnimatedTranslation = new[] { new Vector3(1, 0, 0), new Vector3(1, 2, 0) },
                AnimatedRotation = new[] { Raw(0, 0, 23170, 23170), Raw(0, 0, 0, 32767) },
            },
            new ClipBone("child", 0)
            {
                // Frame 1 is engine translation (2, 0, 1) and rotation (-s, 0, 0, s).
                AnimatedTranslation = new[] { new Vector3(0, 0, 2), new Vector3(0, 1, 2) },
                AnimatedRotation = new[] { Raw(0, 0, 0, 32767), Raw(0, 0, 23170, 23170) },
            },
        });

        ImportedAnimation animation = ImportClip(clip, reference);
        var skeleton = ThreeKingdomsSkeletonImporter.CreateSkeleton(
            ChainSkeletonName,
            ThreeKingdomsAnimFile.Read(new MemoryStream(reference), ThreeKingdomsSkeletonImporter.SkeletonPath(ChainSkeletonName)));
        var hierarchy = new ModelBoneHierarchy(skeleton);

        // The bind is the literal hand-derived value, not a value read back from the importer.
        AssertMatrixNear(Local(new Quaternion(-Half, 0, 0, Half), new Vector3(0, -1, 0)), hierarchy.Bones[0].Transform.Matrix);
        AssertMatrixNear(Local(Quaternion.Identity, new Vector3(2, 0, 0)), hierarchy.Bones[1].Transform.Matrix);

        // Key times (0, 0.1 s) and the translation midpoint (0.05 s). Root and child rotations are about X, so the
        // half-way slerp of the offsets matches the half-way slerp of the local rotations.
        var rows = new[]
        {
            (Seconds: 0.0, RootQ: new Quaternion(-Half, 0, 0, Half), RootT: new Vector3(0, -1, 0),
                ChildQ: Quaternion.Identity, ChildT: new Vector3(2, 0, 0)),
            (Seconds: 0.05, RootQ: new Quaternion(-SinQuarter, 0, 0, CosQuarter), RootT: new Vector3(0, -1, 1),
                ChildQ: new Quaternion(-SinQuarter, 0, 0, CosQuarter), ChildT: new Vector3(2, 0, 0.5f)),
            (Seconds: 0.1, RootQ: Quaternion.Identity, RootT: new Vector3(0, -1, 2),
                ChildQ: new Quaternion(-Half, 0, 0, Half), ChildT: new Vector3(2, 0, 1)),
        };
        foreach (var row in rows)
        {
            ModelBoneInstance[] instances = Sample(animation, hierarchy, TimeSpan.FromSeconds(row.Seconds));
            Matrix4x4[] worlds = Worlds(instances, hierarchy);
            Matrix4x4 expectedRoot = Local(row.RootQ, row.RootT);
            Matrix4x4 expectedChild = Local(row.ChildQ, row.ChildT) * expectedRoot;

            AssertMatrixNear(expectedRoot, worlds[0]);
            AssertMatrixNear(expectedChild, worlds[1]);

            // The bind-relative offset is required: treating the clip local as an absolute local would compose it with
            // the bind a second time, which moves the root by the bind rotation applied to its own translation.
            Matrix4x4 absoluteLocalInterpretation = expectedRoot * Local(new Quaternion(-Half, 0, 0, Half), new Vector3(0, -1, 0));
            if (row.Seconds == 0.0)
            {
                Assert.True(
                    Vector3.Distance(Translation(absoluteLocalInterpretation), Translation(worlds[0])) > 0.5f,
                    "The absolute-local interpretation must differ from the bind-relative playback at frame 0.");
            }
        }
    }

    [Fact]
    public void StaticTracksHoldAtLaterTimesAbsentTracksKeepBindAndEmptyBonesHaveNoChannels()
    {
        // Bind, engine space: fixed t (0, -1, 0), q identity; stay t (0, 0, 2), q identity;
        // slide t (1, 0, 0), q (-s, 0, 0, s); idle t (0, -2, 0), q identity. All roots.
        byte[] reference = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(
            ("fixed", -1, new Vector3(1, 0, 0), Raw(0, 0, 0, 32767)),
            ("stay", -1, new Vector3(0, 2, 0), Raw(0, 0, 0, 32767)),
            ("slide", -1, new Vector3(0, 0, 1), Raw(0, 0, 23170, 23170)),
            ("idle", -1, new Vector3(2, 0, 0), Raw(0, 0, 0, 32767)));
        const int frameCount = 5;
        byte[] clip = BuildClip(ChainSkeletonName, 10f, 1.0f, frameCount, new[]
        {
            // Static translation source (0.5, -1, 2) -> engine (2, -0.5, -1); static rotation source (s, 0, 0, s) -> (0, s, 0, s).
            new ClipBone("fixed", -1)
            {
                StaticTranslation = new Vector3(0.5f, -1, 2),
                StaticRotation = Raw(23170, 0, 0, 23170),
            },

            // Animated rotation only; the translation track is absent.
            new ClipBone("stay", -1)
            {
                AnimatedRotation = Enumerable.Range(0, frameCount)
                    .Select(k => k % 2 == 0 ? Raw(0, 0, 0, 32767) : Raw(0, 0, 23170, 23170))
                    .ToArray(),
            },

            // Animated translation only; the rotation track is absent.
            new ClipBone("slide", -1)
            {
                AnimatedTranslation = Enumerable.Range(0, frameCount).Select(k => new Vector3(k * 0.25f, 1, 2)).ToArray(),
            },

            // Absent in both tracks.
            new ClipBone("idle", -1),
        });

        ImportedAnimation animation = ImportClip(clip, reference);
        var skeleton = ThreeKingdomsSkeletonImporter.CreateSkeleton(
            ChainSkeletonName,
            ThreeKingdomsAnimFile.Read(new MemoryStream(reference), ThreeKingdomsSkeletonImporter.SkeletonPath(ChainSkeletonName)));
        var hierarchy = new ModelBoneHierarchy(skeleton);

        Assert.Equal(8, animation.Channels.Count);
        Assert.DoesNotContain(animation.Channels, channel => channel.Target.BoneName == "idle");
        Assert.Single(animation.Channels.Single(c => c.Target.BoneName == "fixed" && c.ChannelType == ImportedAnimationChannelType.Quaternion).Keyframes);
        Assert.Equal(frameCount, animation.Channels.Single(c => c.Target.BoneName == "stay").Keyframes.Count);
        Assert.Equal(frameCount, animation.Channels.Single(c => c.Target.BoneName == "slide" && c.ChannelType == ImportedAnimationChannelType.TranslationX).Keyframes.Count);

        Quaternion slideBindRotation = new(-Half, 0, 0, Half);
        foreach (double seconds in new[] { 0.0, 0.2, 0.7, 0.95 })
        {
            ModelBoneInstance[] instances = Sample(animation, hierarchy, TimeSpan.FromSeconds(seconds));
            Matrix4x4[] worlds = Worlds(instances, hierarchy);
            int key = Math.Min((int)Math.Round(seconds * 10), frameCount - 1);

            // Static tracks hold their single key at any later time.
            AssertMatrixNear(Local(new Quaternion(0, Half, 0, Half), new Vector3(2, -0.5f, -1)), worlds[0]);

            // Absent translation keeps the bind translation (0, 0, 2).
            Assert.InRange(Vector3.Distance(Translation(worlds[1]), new Vector3(0, 0, 2)), 0, Tolerance);

            // Absent rotation keeps the bind rotation; the animated translation follows its frame, then holds.
            AssertQuaternionNear(slideBindRotation, Quaternion.CreateFromRotationMatrix(worlds[2]));
            Assert.InRange(Vector3.Distance(Translation(worlds[2]), new Vector3(2, -0.25f * key, 1)), 0, Tolerance);

            // A bone absent in both tracks is exactly its bind.
            AssertMatrixNear(Local(Quaternion.Identity, new Vector3(0, -2, 0)), worlds[3]);
        }
    }

    [Fact]
    public void PlainQuaternionLimbUsesEngineConversionNotItsInverseAndStaysShortArc()
    {
        // Stored (x, y, z, w) = (0.5, 0.5, 0.5, 0.5) -> engine (-0.5, 0.5, -0.5, 0.5). Its inverse is (0.5, -0.5, 0.5, 0.5).
        var expected = new Quaternion(-0.5f, 0.5f, -0.5f, 0.5f);
        var inverse = new Quaternion(0.5f, -0.5f, 0.5f, 0.5f);
        byte[] reference = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(("limb", -1, Vector3.Zero, Raw(0, 0, 0, 32767)));
        byte[] clip = BuildClip(ChainSkeletonName, 10f, 0.2f, 2, new[]
        {
            new ClipBone("limb", -1)
            {
                // Second frame stores the same rotation with the opposite sign.
                AnimatedRotation = new[] { Raw(16384, 16384, 16384, 16384), Raw(-16384, -16384, -16384, -16384) },
            },
        });

        ImportedAnimation animation = ImportClip(clip, reference);

        ImportedAnimationChannel channel = Assert.Single(animation.Channels);
        Assert.Equal(ImportedAnimationChannelType.Quaternion, channel.ChannelType);
        // The first key's sign is not canonical (CreateFromRotationMatrix picks it per branch), so compare rotations.
        Quaternion first = channel.Keyframes[0].QuaternionValue;
        Quaternion second = channel.Keyframes[1].QuaternionValue;
        AssertQuaternionNear(expected, first);
        Assert.True(MathF.Abs(Quaternion.Dot(first, inverse)) < 0.9f, "The conversion must not match the inverse.");

        // The second stored key has the opposite sign; the importer must flip it into the first key's hemisphere.
        Assert.True(Quaternion.Dot(first, second) > 0, "Successive keys must lie in one hemisphere.");
        AssertQuaternionNear(expected, second);

        var hierarchy = new ModelBoneHierarchy(ThreeKingdomsSkeletonImporter.CreateSkeleton(
            ChainSkeletonName,
            ThreeKingdomsAnimFile.Read(new MemoryStream(reference), ThreeKingdomsSkeletonImporter.SkeletonPath(ChainSkeletonName))));
        foreach (double seconds in new[] { 0.0, 0.05, 0.1 })
        {
            Matrix4x4[] worlds = Worlds(Sample(animation, hierarchy, TimeSpan.FromSeconds(seconds)), hierarchy);
            AssertMatrixNear(Matrix4x4.CreateFromQuaternion(expected), worlds[0]);
        }
    }

    [Fact]
    public void MissingReferenceSkeletonFailsNamingClipAndSkeleton()
    {
        byte[] clip = BuildClip("absent_skel", 10f, 0.1f, 1, new[] { new ClipBone("root", -1) { StaticTranslation = Vector3.Zero, StaticRotation = Raw(0, 0, 0, 32767) } });
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, clip);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsAnimationImporter().ImportAnimation(ClipPath, Context(fileSystem)));

        Assert.Contains(ClipPath, exception.Message);
        Assert.Contains("absent_skel", exception.Message);
        Assert.Contains("missing", exception.Message);
    }

    [Fact]
    public void WrongSkeletonNameWithDifferentBoneTableFailsAtFirstMismatch()
    {
        byte[] skeleton = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(
            ("hips", -1, Vector3.Zero, Raw(0, 0, 0, 32767)),
            ("spine", 0, Vector3.Zero, Raw(0, 0, 0, 32767)));
        byte[] clip = BuildClip("other_skel", 10f, 0.1f, 1, new[]
        {
            new ClipBone("root", -1) { StaticTranslation = Vector3.Zero, StaticRotation = Raw(0, 0, 0, 32767) },
            new ClipBone("spine", 0) { StaticTranslation = Vector3.Zero, StaticRotation = Raw(0, 0, 0, 32767) },
        });

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ImportClip(clip, skeleton, "other_skel"));

        Assert.Contains(ClipPath, exception.Message);
        Assert.Contains("other_skel", exception.Message);
        Assert.Contains("bone 0", exception.Message);
        Assert.Contains("'root'", exception.Message);
        Assert.Contains("'hips'", exception.Message);
    }

    [Fact]
    public void BoneCountMismatchFailsWithClipAndSkeletonContext()
    {
        byte[] skeleton = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(
            ("root", -1, Vector3.Zero, Raw(0, 0, 0, 32767)),
            ("spine", 0, Vector3.Zero, Raw(0, 0, 0, 32767)),
            ("head", 1, Vector3.Zero, Raw(0, 0, 0, 32767)));
        byte[] clip = BuildClip(ChainSkeletonName, 10f, 0.1f, 1, new[]
        {
            new ClipBone("root", -1) { StaticTranslation = Vector3.Zero, StaticRotation = Raw(0, 0, 0, 32767) },
            new ClipBone("spine", 0) { StaticTranslation = Vector3.Zero, StaticRotation = Raw(0, 0, 0, 32767) },
        });

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ImportClip(clip, skeleton));

        Assert.Contains(ClipPath, exception.Message);
        Assert.Contains(ChainSkeletonName, exception.Message);
        Assert.Contains("bone count is 2 in the clip and 3 in the skeleton", exception.Message);
    }

    [Fact]
    public void ParentMismatchFailsWithClipAndSkeletonContext()
    {
        byte[] skeleton = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(
            ("root", -1, Vector3.Zero, Raw(0, 0, 0, 32767)),
            ("spine", -1, Vector3.Zero, Raw(0, 0, 0, 32767)));
        byte[] clip = BuildClip(ChainSkeletonName, 10f, 0.1f, 1, new[]
        {
            new ClipBone("root", -1) { StaticTranslation = Vector3.Zero, StaticRotation = Raw(0, 0, 0, 32767) },
            new ClipBone("spine", 0) { StaticTranslation = Vector3.Zero, StaticRotation = Raw(0, 0, 0, 32767) },
        });

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ImportClip(clip, skeleton));

        Assert.Contains(ClipPath, exception.Message);
        Assert.Contains(ChainSkeletonName, exception.Message);
        Assert.Contains("bone 1 'spine' has parent 0 in the clip and -1 in the skeleton", exception.Message);
    }

    [Fact]
    public void ReferencedZeroAnimatedQuaternionFailsThroughImport()
    {
        byte[] reference = ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(("root", -1, Vector3.Zero, Raw(0, 0, 0, 32767)));
        byte[] clip = BuildClip(ChainSkeletonName, 10f, 0.1f, 2, new[]
        {
            new ClipBone("root", -1)
            {
                AnimatedRotation = new[] { Raw(0, 0, 0, 32767), Raw(0, 0, 0, 0) },
            },
        });

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ImportClip(clip, reference));

        Assert.Contains(ClipPath, exception.Message);
        Assert.Contains("all-zero quaternion", exception.Message);
    }

    [Fact]
    public void MissingClipsAndNonAnimNamesReturnNull()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("animations/synthetic/clip.txt", "not an animation");
        var importer = new ThreeKingdomsAnimationImporter();

        Assert.Null(importer.ImportAnimation(ClipPath, Context(fileSystem)));
        Assert.Null(importer.ImportAnimation(string.Empty, Context(fileSystem)));
        Assert.Null(importer.ImportAnimation("   ", Context(fileSystem)));
        Assert.Null(importer.ImportAnimation("animations/synthetic/clip.txt", Context(fileSystem)));
    }

    [Fact]
    public void TruncatedClipFailsWithPath()
    {
        byte[] clip = BuildClip(ChainSkeletonName, 10f, 0.1f, 2, new[]
        {
            new ClipBone("root", -1) { AnimatedRotation = new[] { Raw(0, 0, 0, 32767), Raw(0, 0, 0, 32767) } },
        });
        byte[] truncated = clip[..^4];

        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ClipPath, truncated);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsAnimationImporter().ImportAnimation(ClipPath, Context(fileSystem)));
        Assert.Contains(ClipPath, exception.Message);
    }

    [Fact]
    public void ExternalFormatFactoryRoutesAnim3KWithoutChangingShogun2OrGltf()
    {
        var options = new ExternalImporterOptions(GltfImportOptions.Default, null, null);

        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter(ThreeKingdomsAnimationImporter.FormatId, options, out IAnimationImporter? threeKingdoms));
        Assert.IsType<ThreeKingdomsAnimationImporter>(threeKingdoms);
        Assert.Equal("ANIM_3K", threeKingdoms!.Id);

        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter(Shogun2AnimationImporter.FormatId, options, out IAnimationImporter? shogun2));
        Assert.IsType<Shogun2AnimationImporter>(shogun2);
        Assert.Equal("ANIM", shogun2!.Id);

        Assert.True(ExternalFormatFactory.TryCreateAnimationImporter(ExternalAssetInspection.GltfFormatId, options, out IAnimationImporter? gltf));
        Assert.IsType<GltfAnimationImporter>(gltf);
    }

    private sealed class ClipBone
    {
        public ClipBone(string name, int parent)
        {
            Name = name;
            Parent = parent;
        }

        public string Name { get; }

        public int Parent { get; }

        public Vector3? StaticTranslation { get; init; }

        public Vector3[]? AnimatedTranslation { get; init; }

        public (short X, short Y, short Z, short W)? StaticRotation { get; init; }

        public (short X, short Y, short Z, short W)[]? AnimatedRotation { get; init; }
    }

    /// <summary>Builds a clip with a per-bone track kind. Animated arrays must hold <paramref name="frameCount"/> entries.</summary>
    private static byte[] BuildClip(string skeletonName, float fps, float duration, int frameCount, IReadOnlyList<ClipBone> bones)
    {
        var builder = new ThreeKingdomsAnimBuilder
        {
            SkeletonName = skeletonName,
            FramesPerSecond = fps,
            DurationSeconds = duration,
        };
        int animatedTranslations = 0;
        int animatedRotations = 0;
        foreach (ClipBone bone in bones)
        {
            builder.Bones.Add((bone.Name, bone.Parent));
            if (bone.StaticTranslation is { } staticTranslation)
            {
                builder.TranslationRemaps.Add(ThreeKingdomsAnimFile.StaticRemapBase + builder.StaticTranslations.Count);
                builder.StaticTranslations.Add(staticTranslation);
            }
            else if (bone.AnimatedTranslation is not null)
            {
                builder.TranslationRemaps.Add(animatedTranslations++);
            }
            else
            {
                builder.TranslationRemaps.Add(ThreeKingdomsAnimFile.AbsentRemap);
            }

            if (bone.StaticRotation is { } staticRotation)
            {
                builder.RotationRemaps.Add(ThreeKingdomsAnimFile.StaticRemapBase + builder.StaticRotations.Count);
                builder.StaticRotations.Add(staticRotation);
            }
            else if (bone.AnimatedRotation is not null)
            {
                builder.RotationRemaps.Add(animatedRotations++);
            }
            else
            {
                builder.RotationRemaps.Add(ThreeKingdomsAnimFile.AbsentRemap);
            }
        }

        builder.AnimatedTranslationCount = animatedTranslations;
        builder.AnimatedRotationCount = animatedRotations;
        for (int frame = 0; frame < frameCount; frame++)
        {
            var built = new ThreeKingdomsAnimBuilder.Frame();
            foreach (ClipBone bone in bones)
            {
                if (bone.AnimatedTranslation is { } translations)
                {
                    built.Translations.Add(translations[frame]);
                }
            }

            foreach (ClipBone bone in bones)
            {
                if (bone.AnimatedRotation is { } rotations)
                {
                    built.Rotations.Add(rotations[frame]);
                }
            }

            builder.Frames.Add(built);
        }

        return builder.Build();
    }

    private static (short X, short Y, short Z, short W) Raw(int x, int y, int z, int w)
    {
        return ((short)x, (short)y, (short)z, (short)w);
    }

    private static AssetImportContext Context(MemoryFileSystem fileSystem)
    {
        return new AssetImportContext(fileSystem, null);
    }

    /// <summary>Imports a clip with its reference skeleton placed at the path for <paramref name="skeletonName"/>.</summary>
    private static ImportedAnimation ImportClip(byte[] clip, byte[] skeleton, string skeletonName = ChainSkeletonName)
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ThreeKingdomsSkeletonImporter.SkeletonPath(skeletonName), skeleton);
        fileSystem.AddFile(ClipPath, clip);
        ImportedAnimation? imported = new ThreeKingdomsAnimationImporter().ImportAnimation(ClipPath, Context(fileSystem));
        Assert.NotNull(imported);
        return imported!;
    }

    private static void AssertChannel(
        ImportedAnimationChannel channel,
        string bone,
        ImportedAnimationChannelType type,
        int keyCount,
        bool isStatic,
        float fps)
    {
        Assert.Equal(bone, channel.Target.BoneName);
        Assert.Equal(type, channel.ChannelType);
        Assert.Equal(keyCount, channel.Keyframes.Count);
        for (int key = 0; key < keyCount; key++)
        {
            TimeSpan expected = isStatic ? TimeSpan.Zero : TimeSpan.FromSeconds(key / (double)fps);
            Assert.Equal(expected, channel.Keyframes[key].Time);
        }
    }

    /// <summary>Plays the animation at a fixed time through the runtime: materialize, bind, then one update to <paramref name="time"/>.</summary>
    private static ModelBoneInstance[] Sample(ImportedAnimation imported, ModelBoneHierarchy hierarchy, TimeSpan time)
    {
        BoundModelAnimation bound = ImportedAnimationMaterializer.Materialize(imported).Bind(hierarchy);
        ModelBoneInstance[] instances = hierarchy.Bones.Select(bone => new ModelBoneInstance(bone)).ToArray();
        var playback = new AnimationInstance(instances, bound, AnimationMode.Once, AnimationFlags.None, null, null);
        playback.Play();
        playback.Update(new TimeInterval(time, time));
        return instances;
    }

    /// <summary>Row-vector world transforms with parents first, as the runtime composes them.</summary>
    private static Matrix4x4[] Worlds(ModelBoneInstance[] instances, ModelBoneHierarchy hierarchy)
    {
        var worlds = new Matrix4x4[instances.Length];
        for (int index = 0; index < instances.Length; index++)
        {
            ModelBone? parent = hierarchy.Bones[index].Parent;
            worlds[index] = instances[index].Matrix * (parent is null ? Matrix4x4.Identity : worlds[parent.Index]);
        }

        return worlds;
    }

    /// <summary>Engine local transform, rotation then translation.</summary>
    private static Matrix4x4 Local(Quaternion rotation, Vector3 translation)
    {
        return Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    private static Vector3 Translation(Matrix4x4 matrix)
    {
        return new Vector3(matrix.M41, matrix.M42, matrix.M43);
    }

    private static void AssertMatrixNear(Matrix4x4 expected, Matrix4x4 actual)
    {
        float[] e = ToArray(expected);
        float[] a = ToArray(actual);
        for (int index = 0; index < e.Length; index++)
        {
            Assert.True(
                MathF.Abs(e[index] - a[index]) <= Tolerance,
                $"matrix element {index}: expected {e[index]} actual {a[index]}");
        }
    }

    /// <summary>Sign-insensitive: q and -q are the same rotation.</summary>
    private static void AssertQuaternionNear(Quaternion expected, Quaternion actual)
    {
        Quaternion normalizedExpected = Quaternion.Normalize(expected);
        Quaternion normalizedActual = Quaternion.Normalize(actual);
        float gap = 1 - MathF.Abs(Quaternion.Dot(normalizedExpected, normalizedActual));
        Assert.True(gap <= Tolerance, $"quaternion gap {gap} exceeds {Tolerance}: expected {expected} actual {actual}");
    }

    private static float[] ToArray(Matrix4x4 m)
    {
        return new[]
        {
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44,
        };
    }
}
