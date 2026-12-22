using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Installed-pack ANIM checks. Requires SHOGUN2_PATH. Channels are offsets on the reference bind, so the world
/// checks compose offset * bind as the runtime does. Expected values: deep dive section 5 and the census in
/// <c>/tmp/opencode/c12c/out/anim_census.md</c> (4,249 <c>.anim</c> entries, 53 frame-rate-first).
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2AnimTests
{
    private const string ManReferenceClip = "animations/shogun_animation/battle/men/reference/shogun2_tpose.anim";
    private const string HorseReferenceClip = "animations/shogun_animation/battle/animals/horse/reference/horse_base.anim";
    private const int ExpectedClipEntries = 4249;
    private const int ExpectedFrameRateFirstClips = 53;
    private const int ExpectedDuplicateNameGaps = 56;
    private const int ExpectedNonFiniteGaps = 10;
    private const int ExpectedZeroBoneClips = 1;
    private const int ExpectedImportedClips = ExpectedClipEntries - ExpectedDuplicateNameGaps - ExpectedNonFiniteGaps - ExpectedZeroBoneClips;
    private const float PositionTolerance = 1e-4f;

    private static readonly (string Path, string Skeleton, int Bones)[] ProofClips =
    {
        ("animations/shogun_animation/battle/men/yari/yari_charge/yar_charge_599cm.anim", "man_shogun", 48),
        ("animations/shogun_animation/battle/men/yari/yari_combat_ready/yari_combat_idle1.anim", "man_shogun", 48),
        ("animations/shogun_animation/battle/animals/horse/horse_combat_idle_01.anim", "horse", 40),
        ("animations/shogun_animation/battle/animals/horse/horse_stand_idle_01.anim", "horse", 40),
    };

    private readonly ITestOutputHelper _output;

    public Shogun2AnimTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void ProofClipsImportWithEveryBoneTargetInTheReferenceSkeleton()
    {
        var context = new AssetImportContext(Shogun2Install.CreateFileSystem(), null);
        var importer = new Shogun2AnimationImporter();
        var models = new Rmv2ModelImporter();

        foreach (var (clipPath, skeletonName, boneCount) in ProofClips)
        {
            var skeleton = models.ImportSkeleton(skeletonName, context);
            Assert.NotNull(skeleton);
            var animation = importer.ImportAnimation(clipPath, context);
            Assert.NotNull(animation);
            Assert.Empty(importer.Diagnostics.Notes);

            var boneNames = skeleton!.Bones.Select(bone => bone.Name).ToHashSet(StringComparer.Ordinal);
            var targets = animation!.Channels.Select(channel => channel.Target.BoneName).Distinct(StringComparer.Ordinal).ToList();
            var quaternionTargets = animation.Channels
                .Where(channel => channel.ChannelType == ImportedAnimationChannelType.Quaternion)
                .Select(channel => channel.Target.BoneName)
                .Distinct(StringComparer.Ordinal)
                .Count();
            var missing = targets.Where(target => !boneNames.Contains(target)).ToList();

            _output.WriteLine(
                $"{clipPath}: {targets.Count} bone targets, {quaternionTargets} with a quaternion channel, " +
                $"{missing.Count} missing from '{skeletonName}' ({boneNames.Count} bones).");
            Assert.Equal(boneCount, targets.Count);
            Assert.Equal(boneCount, quaternionTargets);
            Assert.Empty(missing);
        }
    }

    [Shogun2Fact]
    public void ImportsEveryClipOrNamesItsGap()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);
        var entries = fileSystem.GetFilesInDirectory(string.Empty, "*.anim", SearchOption.AllDirectories).ToList();
        Assert.Equal(ExpectedClipEntries, entries.Count);

        var stopwatch = Stopwatch.StartNew();
        var importer = new Shogun2AnimationImporter();
        var imported = 0;
        var matchedReference = 0;
        var ownBind = 0;
        var frameRateFirst = 0;
        var zeroBone = new List<string>();
        var gaps = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            [Shogun2SkeletonImporter.DuplicateBoneNamesReason] = new(),
            [Shogun2SkeletonImporter.NonFiniteTranslationReason] = new(),
        };
        var unnamed = new List<(string Path, string Message)>();
        foreach (var entry in entries)
        {
            try
            {
                var animation = importer.ImportAnimation(entry.FilePath, context);
                if (animation is null)
                {
                    unnamed.Add((entry.FilePath, "ImportAnimation returned null"));
                    continue;
                }

                if (animation.Channels.Count == 0)
                {
                    zeroBone.Add(entry.FilePath);
                    continue;
                }

                imported++;
                if (importer.Diagnostics.Notes.Count > 0)
                {
                    ownBind++;
                }
                else
                {
                    matchedReference++;
                }

                if (Shogun2AnimationImporter.TryReadClip(entry.FilePath, context)!.IsFrameRateFirst)
                {
                    frameRateFirst++;
                }
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
            {
                var reason = gaps.Keys.FirstOrDefault(key => ex.Message.Contains(key, StringComparison.Ordinal));
                if (reason is null)
                {
                    unnamed.Add((entry.FilePath, ex.Message));
                }
                else
                {
                    gaps[reason].Add(entry.FilePath);
                }
            }
        }

        _output.WriteLine($"Imported {imported} clips with channels: {matchedReference} on a reference bind, {ownBind} on their own frame 0 ({frameRateFirst} frame-rate-first).");
        foreach (var (reason, paths) in gaps)
        {
            _output.WriteLine($"Named gap '{reason}': {paths.Count}.");
            foreach (var path in paths.Take(3))
            {
                _output.WriteLine($"  e.g. {path}");
            }
        }

        _output.WriteLine($"Named gap 'no bones' (zero-bone clip, animation with no channels): {zeroBone.Count}.");
        foreach (var path in zeroBone)
        {
            _output.WriteLine($"  {path}");
        }

        _output.WriteLine($"Unnamed failures: {unnamed.Count}.");
        foreach (var (path, message) in unnamed)
        {
            _output.WriteLine($"  FAIL {path}: {message}");
        }

        _output.WriteLine($"Elapsed: {stopwatch.Elapsed.TotalSeconds:F1} s.");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(5), $"census took {stopwatch.Elapsed}");
        Assert.Empty(unnamed);
        Assert.Equal(ExpectedDuplicateNameGaps, gaps[Shogun2SkeletonImporter.DuplicateBoneNamesReason].Count);
        Assert.Equal(ExpectedNonFiniteGaps, gaps[Shogun2SkeletonImporter.NonFiniteTranslationReason].Count);
        Assert.Single(zeroBone);
        Assert.Contains("bear_ref_skel", zeroBone[0], StringComparison.Ordinal);
        Assert.Equal(ExpectedImportedClips, imported);
        Assert.Equal(ExpectedFrameRateFirstClips, frameRateFirst);
    }

    [Shogun2Fact]
    public void ReferenceSkeletonsHaveManAndHorseBoneCounts()
    {
        var context = new AssetImportContext(Shogun2Install.CreateFileSystem(), null);
        var models = new Rmv2ModelImporter();

        var man = models.ImportSkeleton("man_shogun", context);
        var horse = models.ImportSkeleton("horse", context);

        Assert.NotNull(man);
        Assert.NotNull(horse);
        Assert.Equal(48, man!.Bones.Count);
        Assert.Equal(40, horse!.Bones.Count);
    }

    [Shogun2Fact]
    public void ReferenceAndProofChannelsMatchAxisSystemAtEveryFrame()
    {
        var context = new AssetImportContext(Shogun2Install.CreateFileSystem(), null);
        var models = new Rmv2ModelImporter();
        var clips = new List<(string Path, string Skeleton)>
        {
            (ManReferenceClip, "man_shogun"),
            (HorseReferenceClip, "horse"),
        };
        clips.AddRange(ProofClips.Select(proof => (proof.Path, proof.Skeleton)));

        foreach (var (clipPath, skeletonName) in clips)
        {
            var importer = new Shogun2AnimationImporter();
            var animation = importer.ImportAnimation(clipPath, context);
            Assert.NotNull(animation);
            Assert.Empty(importer.Diagnostics.Notes);
            var clip = Shogun2AnimationImporter.TryReadClip(clipPath, context);
            Assert.NotNull(clip);
            var bind = models.ImportSkeleton(skeletonName, context);
            Assert.NotNull(bind);
            var names = Shogun2SkeletonImporter.CanonicalBoneNamesOf(clip!);

            var maxError = 0.0f;
            for (var f = 0; f < clip!.FrameCount; f++)
            {
                var sourceWorlds = clip.ComputeWorldTransforms(f);
                var engineWorlds = new Matrix4x4[clip.Bones.Count];
                for (var b = 0; b < engineWorlds.Length; b++)
                {
                    var translation = new Vector3(
                        FloatKeyframe(animation!, names[b], ImportedAnimationChannelType.TranslationX, f),
                        FloatKeyframe(animation!, names[b], ImportedAnimationChannelType.TranslationY, f),
                        FloatKeyframe(animation!, names[b], ImportedAnimationChannelType.TranslationZ, f));
                    var rotation = QuaternionKeyframe(animation!, names[b], f);
                    var offset = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
                    var animated = offset * bind!.Bones[b].BindLocalMatrix;
                    var parent = clip.Bones[b].ParentIndex;
                    engineWorlds[b] = parent < 0 ? animated : animated * engineWorlds[parent];
                    var expected = Shogun2AxisSystem.ToEnginePosition(sourceWorlds[b].Translation);
                    maxError = MathF.Max(maxError, Vector3.Distance(expected, engineWorlds[b].Translation));
                }
            }

            _output.WriteLine($"{clipPath}: {clip.FrameCount} frames on '{skeletonName}', max position error {maxError:E2} m.");
            Assert.True(maxError < PositionTolerance, $"{clipPath}: max position error {maxError}");
        }
    }

    [Shogun2Fact]
    public void ManTposeSkeletonEngineWorldMatchesAnimFileWorldAtFrameZero()
    {
        var context = new AssetImportContext(Shogun2Install.CreateFileSystem(), null);
        var skeleton = new Rmv2ModelImporter().ImportSkeleton("man_shogun", context);
        Assert.NotNull(skeleton);
        var clip = Shogun2AnimationImporter.TryReadClip(ManReferenceClip, context);
        Assert.NotNull(clip);

        var sourceWorlds = clip!.ComputeWorldTransforms(0);
        var engineWorlds = new Matrix4x4[skeleton!.Bones.Count];
        var maxError = 0.0f;
        for (var b = 0; b < engineWorlds.Length; b++)
        {
            var bone = skeleton.Bones[b];
            var local = bone.BindLocalMatrix;
            engineWorlds[b] = bone.ParentIndex < 0 ? local : local * engineWorlds[bone.ParentIndex];
            var expected = Shogun2AxisSystem.ToEnginePosition(sourceWorlds[b].Translation);
            maxError = MathF.Max(maxError, Vector3.Distance(expected, engineWorlds[b].Translation));
        }

        _output.WriteLine($"Man tpose frame 0: {engineWorlds.Length} bones, max position error {maxError:E2} m.");
        Assert.True(maxError < PositionTolerance, $"max position error {maxError}");
    }

    private static float FloatKeyframe(ImportedAnimation animation, string bone, ImportedAnimationChannelType type, int frame)
    {
        return animation.Channels.Single(c => c.Target.BoneName == bone && c.ChannelType == type).Keyframes[frame].FloatValue;
    }

    private static Quaternion QuaternionKeyframe(ImportedAnimation animation, string bone, int frame)
    {
        return animation.Channels
            .Single(c => c.Target.BoneName == bone && c.ChannelType == ImportedAnimationChannelType.Quaternion)
            .Keyframes[frame].QuaternionValue;
    }
}
