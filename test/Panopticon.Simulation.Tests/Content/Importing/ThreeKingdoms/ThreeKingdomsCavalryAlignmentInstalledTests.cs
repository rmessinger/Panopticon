#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.Pack;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Measures the installed cavalry rider and horse charge pair at a shared world origin, on one clock. Read-only;
/// requires THREE_KINGDOMS_PATH. Both clips are resolved through <see cref="ThreeKingdomsAnimationResolver"/> and
/// sampled through the runtime (materialize, bind, one update per time). No placement offset is applied: each
/// skeleton's root sits at the identity origin. Values are printed, not compared against expected offsets.
/// </summary>
public sealed class ThreeKingdomsCavalryAlignmentInstalledTests
{
    private const string MaleBodyPath = "variantmeshes/_variantmodels/character/human/male/chinese/merged_vmd/unit_medium_iron_partial_1/unit_medium_iron_partial_1_2.wsmodel";
    private const string HorseBodyPath = "variantmeshes/_variantmodels/mount/horse/horse_body_bay_dark_socks_01.wsmodel";

    private const string CavalryTable = "cavalry_2h250";
    private const string RiderSlot = "RIDER_CHARGE";
    private const string HorseTable = "horse_2h250";
    private const string HorseSlot = "CHARGE";
    private const string RiderSkeletonName = "male01";
    private const string HorseSkeletonName = "horse01_3k";

    private const int VariantSeed = 1;
    private const string VariantUnitKey = "c9d-cavalry-measure";
    private const int VariantSoldierIndex = 0;

    // The rigs have no bone named "pelvis". Rider hip joint: "root", the parent of both upperleg bones and spine_0.
    // Horse spine reference: "spine_0", the first spine bone under "root", the parent of spine_1.
    private const string RiderPelvisName = "root";
    private const string RiderPelvisChildA = "upperleg_left";
    private const string RiderPelvisChildB = "upperleg_right";
    private const string HorseSpineName = "spine_0";
    private const string HorseSpineChild = "spine_1";

    private static readonly string[] Axes = { "X", "Y", "Z" };

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsCavalryAlignmentInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledCavalryChargePairSharedOriginAlignment()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var resolver = new ThreeKingdomsAnimationResolver(fileSystem);
        var models = new ThreeKingdomsModelImporter(new ExternalImportDiagnostics());
        var importer = new ThreeKingdomsAnimationImporter();

        // Resolve both slots through the resolver; no clip path is named in this test.
        var riderSlot = ResolveAvailable(resolver, CavalryTable, RiderSlot);
        var horseSlot = ResolveAvailable(resolver, HorseTable, HorseSlot);
        Assert.Equal(RiderSkeletonName, riderSlot.SkeletonName);
        Assert.Equal(HorseSkeletonName, horseSlot.SkeletonName);
        Assert.Empty(riderSlot.MissingClipReferences);
        Assert.Empty(horseSlot.MissingClipReferences);

        var riderVariant = ThreeKingdomsAnimationResolver.PickVariant(riderSlot, VariantSeed, VariantUnitKey, VariantSoldierIndex);
        var horseVariant = ThreeKingdomsAnimationResolver.PickVariant(horseSlot, VariantSeed, VariantUnitKey, VariantSoldierIndex);
        _output.WriteLine(
            $"rider slot {CavalryTable}/{RiderSlot}: fragment={riderSlot.WinningFragment} variants={riderSlot.Variants.Count} " +
            $"picked={riderVariant.Animation}");
        _output.WriteLine(
            $"horse slot {HorseTable}/{HorseSlot}: fragment={horseSlot.WinningFragment} variants={horseSlot.Variants.Count} " +
            $"picked={horseVariant.Animation}");

        ImportedAnimation riderClip = importer.ImportAnimation(riderVariant.Animation, context)!;
        ImportedAnimation horseClip = importer.ImportAnimation(horseVariant.Animation, context)!;
        ThreeKingdomsAnimFile riderFile = ReadClip(fileSystem, riderVariant.Animation);
        ThreeKingdomsAnimFile horseFile = ReadClip(fileSystem, horseVariant.Animation);
        Assert.NotNull(riderClip);
        Assert.NotNull(horseClip);

        // Durations and frame counts must match so both slots share one clock.
        Assert.Equal(riderClip.Duration, horseClip.Duration);
        Assert.Equal(riderFile.FrameCount, horseFile.FrameCount);
        Assert.Equal(riderFile.FramesPerSecond, horseFile.FramesPerSecond);
        Assert.True(riderFile.FrameCount >= 2, $"rider clip has {riderFile.FrameCount} frames");
        Assert.True(Math.Abs(riderClip.Duration.TotalSeconds - riderFile.DurationSeconds) < 1e-3,
            $"rider imported duration {riderClip.Duration.TotalSeconds} s differs from file {riderFile.DurationSeconds} s");
        Assert.True(Math.Abs(horseClip.Duration.TotalSeconds - horseFile.DurationSeconds) < 1e-3,
            $"horse imported duration {horseClip.Duration.TotalSeconds} s differs from file {horseFile.DurationSeconds} s");

        ModelBoneHierarchy rider = new(models.ImportModel(MaleBodyPath, context)!.Skeleton);
        ModelBoneHierarchy horse = new(models.ImportModel(HorseBodyPath, context)!.Skeleton);
        LogSkeleton("rider", rider);
        LogSkeleton("horse", horse);

        BoundModelAnimation riderBound = BindChecked("rider", riderClip, rider);
        BoundModelAnimation horseBound = BindChecked("horse", horseClip, horse);

        int pelvis = SelectBone(rider, RiderPelvisName, "rider pelvis", RiderPelvisChildA, RiderPelvisChildB);
        int spine = SelectBone(horse, HorseSpineName, "horse spine", HorseSpineChild);
        int riderRoot = RootIndex(rider, "rider");
        int horseRoot = RootIndex(horse, "horse");

        _output.WriteLine(
            $"clock: duration={riderClip.Duration.TotalSeconds.ToString("F4", CultureInfo.InvariantCulture)} s " +
            $"frames={riderFile.FrameCount} fps={riderFile.FramesPerSecond} " +
            $"sampleStep={(riderClip.Duration.TotalSeconds / (riderFile.FrameCount - 1)).ToString("F4", CultureInfo.InvariantCulture)} s " +
            "AnimationMode.Once: the end sample is exactly Duration; the runtime clamps any later time to Duration");

        int frames = riderFile.FrameCount;
        var riderTicks = new long[frames];
        var horseTicks = new long[frames];
        var pelvisPositions = new Vector3[frames];
        var spinePositions = new Vector3[frames];
        var relative = new Vector3[frames];
        var riderRootPositions = new Vector3[frames];
        var horseRootPositions = new Vector3[frames];
        bool allFinite = true;

        for (int index = 0; index < frames; index++)
        {
            // Identical timestamp for both slots: one TimeSpan value fed to both samplers.
            TimeSpan time = TimeSpan.FromTicks(riderClip.Duration.Ticks * index / (frames - 1));
            riderTicks[index] = time.Ticks;
            horseTicks[index] = time.Ticks;

            Matrix4x4[] riderWorlds = Sample(riderBound, rider, time);
            Matrix4x4[] horseWorlds = Sample(horseBound, horse, time);
            allFinite &= riderWorlds.All(IsFiniteMatrix) && horseWorlds.All(IsFiniteMatrix);

            pelvisPositions[index] = Translation(riderWorlds[pelvis]);
            spinePositions[index] = Translation(horseWorlds[spine]);
            relative[index] = pelvisPositions[index] - spinePositions[index];
            riderRootPositions[index] = Translation(riderWorlds[riderRoot]);
            horseRootPositions[index] = Translation(horseWorlds[horseRoot]);

            _output.WriteLine(
                $"frame {index,2}/{frames - 1} t={time.TotalSeconds.ToString("F4", CultureInfo.InvariantCulture)} " +
                $"riderPelvis={Format(pelvisPositions[index])} horseSpine={Format(spinePositions[index])} " +
                $"pelvisMinusSpine={Format(relative[index])} " +
                $"riderRoot={Format(riderRootPositions[index])} horseRoot={Format(horseRootPositions[index])}");
        }

        // Timestamps and finiteness are checked before any statistic is reported.
        for (int index = 0; index < frames; index++)
        {
            Assert.Equal(riderTicks[index], horseTicks[index]);
        }

        Assert.Equal(riderClip.Duration.Ticks, riderTicks[frames - 1]);
        Assert.True(allFinite, "a bone world matrix is not finite");
        Assert.True(relative.All(IsFiniteVector), "a pelvis-minus-spine vector is not finite");

        LogAxisStats("pelvis-minus-spine (shared origin, rider pelvis minus horse spine)", relative);
        LogAxisStats($"rider root '{rider.Bones[riderRoot].Name}' world position", riderRootPositions);
        LogAxisStats($"horse root '{horse.Bones[horseRoot].Name}' world position", horseRootPositions);

        Vector3 riderEnd = riderRootPositions[frames - 1] - riderRootPositions[0];
        Vector3 horseEnd = horseRootPositions[frames - 1] - horseRootPositions[0];
        _output.WriteLine(
            $"root endpoint displacement (sample {frames - 1} minus sample 0): " +
            $"rider={Format(riderEnd)} |rider|={riderEnd.Length().ToString("F6", CultureInfo.InvariantCulture)} m " +
            $"horse={Format(horseEnd)} |horse|={horseEnd.Length().ToString("F6", CultureInfo.InvariantCulture)} m " +
            $"riderMinusHorse={Format(riderEnd - horseEnd)} |diff|={(riderEnd - horseEnd).Length().ToString("F6", CultureInfo.InvariantCulture)} m");
        _output.WriteLine(
            $"possible root divergence: rider and horse root endpoint displacements differ by " +
            $"{(riderEnd - horseEnd).Length().ToString("F6", CultureInfo.InvariantCulture)} m; " +
            "no placement is chosen or applied by this test");
    }

    private ThreeKingdomsResolvedAnimationSlot ResolveAvailable(ThreeKingdomsAnimationResolver resolver, string table, string slot)
    {
        var result = resolver.ResolveSlot(table, slot);
        Assert.True(result.IsResolved, $"{table}/{slot}: {result.Reason}");
        return result.Slot!;
    }

    private BoundModelAnimation BindChecked(string label, ImportedAnimation clip, ModelBoneHierarchy hierarchy)
    {
        var names = clip.Channels.Select(channel => channel.Target.BoneName).ToArray();
        int missing = names.Count(name => !hierarchy.Bones.Any(bone => bone.Name == name));
        int ambiguous = names.Count(name => hierarchy.Bones.Count(bone => string.Equals(bone.Name, name, StringComparison.OrdinalIgnoreCase)) > 1);
        Assert.Equal(0, missing);
        Assert.Equal(0, ambiguous);

        BoundModelAnimation bound = ImportedAnimationMaterializer.Materialize(clip).Bind(hierarchy);
        Assert.Equal(clip.Channels.Count, bound.Clips.Length);
        _output.WriteLine($"{label} bind: channels={clip.Channels.Count} bound={bound.Clips.Length} missing={missing} ambiguous={ambiguous}");
        return bound;
    }

    private void LogSkeleton(string label, ModelBoneHierarchy hierarchy)
    {
        _output.WriteLine($"{label} skeleton: bones={hierarchy.Bones.Length} name<-parent=[{string.Join(", ", hierarchy.Bones.Select(bone => $"{bone.Name}<-{bone.Parent?.Name ?? "-"}"))}]");
    }

    /// <summary>Selects a bone by exact name and checks that it parents each named child.</summary>
    private int SelectBone(ModelBoneHierarchy hierarchy, string name, string label, params string[] requiredChildren)
    {
        ModelBone? chosen = hierarchy.Bones.SingleOrDefault(bone => string.Equals(bone.Name, name, StringComparison.Ordinal));
        Assert.NotNull(chosen);
        foreach (string child in requiredChildren)
        {
            Assert.Contains(hierarchy.Bones, bone => bone.Name == child && bone.Parent == chosen);
        }

        _output.WriteLine(
            $"{label} selected '{chosen!.Name}' index {chosen.Index}; children checked: [{string.Join(", ", requiredChildren)}]");
        return chosen.Index;
    }

    private int RootIndex(ModelBoneHierarchy hierarchy, string label)
    {
        var roots = hierarchy.Bones.Where(bone => bone.Parent is null).ToList();
        Assert.NotEmpty(roots);
        _output.WriteLine($"{label} roots (no parent): [{string.Join(", ", roots.Select(bone => $"{bone.Name}#{bone.Index}"))}]; using first");
        return roots[0].Index;
    }

    private void LogAxisStats(string label, Vector3[] samples)
    {
        var first = samples[0];
        var last = samples[^1];
        for (int axis = 0; axis < 3; axis++)
        {
            float[] values = samples.Select(sample => Component(sample, axis)).ToArray();
            float min = values.Min();
            float max = values.Max();
            float drift = Component(last, axis) - Component(first, axis);
            _output.WriteLine(
                $"{label} {Axes[axis]}: min={min.ToString("F6", CultureInfo.InvariantCulture)} " +
                $"max={max.ToString("F6", CultureInfo.InvariantCulture)} " +
                $"drift(last-first)={drift.ToString("F6", CultureInfo.InvariantCulture)}");
        }
    }

    /// <summary>Samples the clip at a fixed time through the runtime: fresh instances, one update to <paramref name="time"/>.</summary>
    private static Matrix4x4[] Sample(BoundModelAnimation bound, ModelBoneHierarchy hierarchy, TimeSpan time)
    {
        ModelBoneInstance[] instances = hierarchy.Bones.Select(bone => new ModelBoneInstance(bone)).ToArray();
        var playback = new AnimationInstance(instances, bound, AnimationMode.Once, AnimationFlags.None, null, null);
        playback.Play();
        playback.Update(new TimeInterval(time, time));
        return Worlds(instances, hierarchy);
    }

    /// <summary>Row-vector world transforms with parents first, as ModelInstance composes them.</summary>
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

    private static Vector3 Translation(Matrix4x4 world)
    {
        return new Vector3(world.M41, world.M42, world.M43);
    }

    private static float Component(Vector3 value, int axis)
    {
        return axis switch
        {
            0 => value.X,
            1 => value.Y,
            _ => value.Z,
        };
    }

    private static string Format(Vector3 value)
    {
        return $"({value.X.ToString("F6", CultureInfo.InvariantCulture)}, " +
            $"{value.Y.ToString("F6", CultureInfo.InvariantCulture)}, " +
            $"{value.Z.ToString("F6", CultureInfo.InvariantCulture)})";
    }

    private static bool IsFiniteMatrix(Matrix4x4 matrix)
    {
        return float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12) && float.IsFinite(matrix.M13) && float.IsFinite(matrix.M14)
            && float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22) && float.IsFinite(matrix.M23) && float.IsFinite(matrix.M24)
            && float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32) && float.IsFinite(matrix.M33) && float.IsFinite(matrix.M34)
            && float.IsFinite(matrix.M41) && float.IsFinite(matrix.M42) && float.IsFinite(matrix.M43) && float.IsFinite(matrix.M44);
    }

    private static bool IsFiniteVector(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static ThreeKingdomsAnimFile ReadClip(PackFileSystem fileSystem, string path)
    {
        FileSystemEntry entry = Assert.IsType<FileSystemEntry>(fileSystem.GetFile(path));
        using Stream stream = entry.Open();
        return ThreeKingdomsAnimFile.Read(stream, path);
    }
}
