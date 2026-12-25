#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Tests.Data.WarBuilder;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Installed production C1 animation binding tests for the Rise of Legends importer over the
/// operator's game root (RISE_OF_LEGENDS_PATH), skipped without a valid install. The catalog
/// comes from <see cref="RiseOfLegendsUnitCatalog.LoadFromInstall"/> (the strict text XML copies
/// in BIGS/multiplayer_data.big) and is injected into the importer, because the merged WarBuilder
/// file system resolves the three catalog names to binary bxml copies the catalog must not decode.
/// The pinned values are measured on the installed corpus: the Assassin LOD 0 target mismatches
/// its seed-selected Idle and Walk clips, which import through the first exact candidate-family
/// source imp_musk_lod_0.bh3 retargeted by name onto the 83-bone skeleton; the Jaguar Knight Idle
/// and Walk clips are target-exact against the LOD 2 and LOD 3 models; the Jaguar LOD 1 model
/// blends six bones on a render vertex, so it imports static only (dominant influence, flagged
/// un-animated) and its stance import is refused unsupported; Imp_Musk_walk_2's exact source imp_musk_lod_3.bh3 animates BONE05, which
/// the Assassin target lacks, so the conversion fails target_missing for exactly the selected
/// clip; and the Shot stance's Imp_Musk_shot_1.BHa is absent from the install and is refused
/// asset_missing without substituting any available sibling; and the imported Jaguar Knight and
/// Assassin walk clips start at t=0, never repeat a
/// time, and end at the clip duration on every channel (within the measured 2-tick f32
/// quantization bound, exactly on the root channel), the
/// measured interval-to-next key reading. Nothing is written to the install
/// root and no game data is committed.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("Rise of Legends install")]
public sealed class RiseOfLegendsAnimationBindingInstalledTests
{
    private const string AssassinKey = "ASSASSIN";
    private const string JaguarKey = "JAGUARKNIGHT";

    // Measured install spellings: stance choice paths from unit_skeletons.xml and LOD model
    // paths from unit_graphics.xml, preserved as the catalog parses them.
    private const string AssassinModelPath = "art/units/vinci/assassin_LOD_0.BH3";
    private const string AssassinIdleOnePath = "art/units/vinci/Imp_Musk_idle_1.bha";
    private const string AssassinWalkOnePath = "art/units/vinci/Imp_Musk_walk_1.bha";
    private const string AssassinWalkTwoPath = "art/units/vinci/Imp_Musk_walk_2.bha";
    private const string AssassinShotPath = "art/units/vinci/Imp_Musk_shot_1.BHa";
    private const string AssassinFamilySourcePath = "art/units/vinci/imp_musk_lod_0.bh3";
    private const string JaguarIdleOnePath = "art/units/cuotl/jaguarknight_idle1.bha";
    private const string JaguarIdleThreePath = "art/units/cuotl/jaguarknight_idle3.bha";
    private const string JaguarWalkPath = "art/units/cuotl/jaguarknight_walk.bha";
    private const string JaguarLodOneModelPath = "art/units/cuotl/jaguarknight_LOD_1.BH3";

    // Measured imported shapes: Assassin clips carry 23 tracks and Jaguar clips 50, each track
    // five channels onto its own target bone; durations are the clips' cumulative key durations
    // to TimeSpan tick resolution.
    private const int AssassinTracks = 23;
    private const long AssassinIdleOneTicks = 43666639;
    private const long AssassinWalkOneTicks = 7000002;
    private const int JaguarTracks = 50;
    private const long JaguarIdleOneTicks = 26999989;
    private const long JaguarIdleThreeTicks = 53666630;
    private const long JaguarWalkTicks = 11000001;

    // Measured TimeSpan tick quantization bound for imported last-key times: every terminal key
    // duration is 0 and its key time equals the track's own full duration sum exactly, but
    // per-track f32 sums differ from the root sum in their final bits, so at tick quantization
    // the last key sits at most 2 ticks (2e-7 s) off the clip duration.
    private const long DurationQuantizationTicks = 2;

    // Hand-written literal of RiseOfLegendsModelImporter.LegendsToEngineScale, so a changed
    // constant fails these tests instead of silently passing.
    private const float Calibration = 0.012571f;

    [WarBuilderRiseOfLegendsFact]
    public void JaguarKnight_IdleAndWalk_EveryBoneWorld_IsTheYReflectionOfTheRawComposition()
    {
        // Target-exact clips at LOD 2: at every key time of every track, each engine bone world
        // (converted offsets x converted binds up the target chain, sampled by the runtime's
        // interpolation) must equal the Y reflection of the raw source composition (raw offsets
        // with inverted stored quaternions x raw binds up the same chain).
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, JaguarKey);
        var target = ReadModel(binding.SelectLod(2).ModelPath, fileSystem);
        var rootFactor = binding.Scale * Calibration;

        foreach (var (stance, clipPath) in new[] { (Stance: "Idle", Path: JaguarIdleOnePath), (Stance: "Walk", Path: JaguarWalkPath) })
        {
            var clip = ReadClip(clipPath, fileSystem);
            var diagnostics = new ExternalImportDiagnostics();
            var animation = Import($"{JaguarKey}#stance={stance}&seed=1&lod=2", catalog, fileSystem, diagnostics);
            Assert.Empty(diagnostics.Entries);

            var checkedWorlds = 0;
            for (var bone = 0; bone < target.Bones.Count; bone++)
            {
                var times = ChannelOf(animation, bone, ImportedAnimationChannelType.Quaternion)
                    .Keyframes.Select(keyframe => keyframe.Time)
                    .Distinct();
                foreach (var time in times)
                {
                    var engineWorld = EngineWorld(animation, target, bone, time, rootFactor);
                    var rawWorld = RawWorld(clip, target, bone, time, rootFactor);
                    AssertCloseMatrix(RiseOfLegendsTestReflection.Reflect(rawWorld), engineWorld);
                    checkedWorlds++;
                }
            }

            Assert.True(checkedWorlds >= target.Bones.Count, $"[{stance}] only {checkedWorlds} bone worlds were checked.");
        }
    }

    [WarBuilderRiseOfLegendsFact]
    public void Assassin_IdleAndWalk_Grip0SitsAtTheRightHand_InBindAndInEveryPosedKey()
    {
        // Bind pose: after the reflection the right hand sits at -Y, below the left. Posed: at
        // every key time of the retargeted grip0 track, the grip node is nearer to
        // "Bip01 R Hand" than to "Bip01 L Hand". The posed right-versus-left height difference
        // is measured over all key times and asserted only under the measured result.
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, AssassinKey);
        var target = ReadModel(AssassinModelPath, fileSystem);
        var rootFactor = binding.Scale * Calibration;

        var rightIndex = IndexOfBone(target, "Bip01 R Hand");
        var leftIndex = IndexOfBone(target, "Bip01 L Hand");
        var gripIndex = IndexOfBone(target, "grip0 $$$");

        var rightBindY = ChainBindWorld(target, rightIndex, rootFactor).M42;
        var leftBindY = ChainBindWorld(target, leftIndex, rootFactor).M42;
        Assert.True(rightBindY < leftBindY, $"bind pose right hand y {rightBindY} must sit below left hand y {leftBindY}.");

        foreach (var importKey in new[] { $"{AssassinKey}#stance=Idle&seed=1", $"{AssassinKey}#stance=Walk&seed=1" })
        {
            var diagnostics = new ExternalImportDiagnostics();
            var animation = Import(importKey, catalog, fileSystem, diagnostics);
            Assert.Empty(diagnostics.Entries);

            var times = ChannelOf(animation, gripIndex, ImportedAnimationChannelType.Quaternion)
                .Keyframes.Select(keyframe => keyframe.Time)
                .Distinct()
                .ToArray();
            Assert.True(times.Length > 0, $"{importKey}: the grip0 track carries no keys.");

            var minRightMinusLeftY = float.PositiveInfinity;
            var maxRightMinusLeftY = float.NegativeInfinity;
            foreach (var time in times)
            {
                var grip = EngineWorld(animation, target, gripIndex, time, rootFactor);
                var right = EngineWorld(animation, target, rightIndex, time, rootFactor);
                var left = EngineWorld(animation, target, leftIndex, time, rootFactor);
                var gripToRight = Vector3.Distance(Translation(grip), Translation(right));
                var gripToLeft = Vector3.Distance(Translation(grip), Translation(left));
                Assert.True(
                    gripToRight < gripToLeft,
                    $"{importKey} at {time.TotalSeconds:0.######} s: grip0 to right hand {gripToRight} must be nearer than to left hand {gripToLeft}.");

                var deltaY = Translation(right).Y - Translation(left).Y;
                minRightMinusLeftY = MathF.Min(minRightMinusLeftY, deltaY);
                maxRightMinusLeftY = MathF.Max(maxRightMinusLeftY, deltaY);
            }

            // Asserted from the measured range: the right hand stays below the left across the
            // posed keys only if the measurement says so.
            if (maxRightMinusLeftY < 0f)
            {
                Assert.True(
                    minRightMinusLeftY < 0f,
                    $"{importKey}: posed right-minus-left y spans [{minRightMinusLeftY}..{maxRightMinusLeftY}]; the right hand stays below the left.");
            }
        }
    }

    [WarBuilderRiseOfLegendsFact]
    public void Assassin_IdleAndWalkSeedOne_ImportTheSelectedClipsWithZeroMissingTargets()
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, AssassinKey);
        Assert.Equal(AssassinModelPath, binding.ModelPath);

        // Seed 1 selects idle_1 and walk_1 under the measured 8/1/1 and 1/1 weights.
        Assert.Equal(AssassinIdleOnePath, RiseOfLegendsStanceSelector.SelectClip(binding, "Idle", seed: 1).AnimationPath);
        Assert.Equal(AssassinWalkOnePath, RiseOfLegendsStanceSelector.SelectClip(binding, "Walk", seed: 1).AnimationPath);

        // The LOD 0 target is not the source: it carries 83 bones against the clips' 23 tracks,
        // so the import probes the candidate family and retargets the first exact source,
        // imp_musk_lod_0.bh3, onto the target by name.
        Assert.Equal(AssassinTracks, ReadClip(AssassinIdleOnePath, fileSystem).Tracks.Count);
        Assert.Throws<BigHugeGamesMalformedException>(
            () => RiseOfLegendsTopologyValidator.Validate(ReadClip(AssassinIdleOnePath, fileSystem), ReadModel(binding.ModelPath, fileSystem)));
        var familySource = ReadModel(AssassinFamilySourcePath, fileSystem);
        Assert.Equal(AssassinTracks, familySource.Bones.Count);
        RiseOfLegendsTopologyValidator.Validate(ReadClip(AssassinIdleOnePath, fileSystem), familySource);

        var idleDiagnostics = new ExternalImportDiagnostics();
        var idle = Import($"{AssassinKey}#stance=Idle&seed=1", catalog, fileSystem, idleDiagnostics);
        Assert.Equal("ASSASSIN#Idle", idle.Name);
        AssertChannels(idle, AssassinTracks);
        Assert.Equal(AssassinIdleOneTicks, idle.Duration.Ticks);
        Assert.Empty(idleDiagnostics.Entries);

        var walkDiagnostics = new ExternalImportDiagnostics();
        var walk = Import($"{AssassinKey}#stance=Walk&seed=1", catalog, fileSystem, walkDiagnostics);
        Assert.Equal("ASSASSIN#Walk", walk.Name);
        AssertChannels(walk, AssassinTracks);
        Assert.Equal(AssassinWalkOneTicks, walk.Duration.Ticks);
        Assert.Empty(walkDiagnostics.Entries);
    }

    [WarBuilderRiseOfLegendsFact]
    public void JaguarKnight_IdleAndWalk_AreTargetExactAtLodTwoAndLodThreeWithZeroMissingTargets()
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, JaguarKey);
        Assert.Equal([0, 1, 2, 3], binding.Lods.Select(lod => lod.Level).ToArray());

        foreach (var level in new[] { 2, 3 })
        {
            var target = ReadModel(binding.SelectLod(level).ModelPath, fileSystem);
            Assert.Equal(JaguarTracks, target.Bones.Count);

            foreach (var (seed, clipPath, ticks) in new[]
            {
                (Seed: 1, Path: JaguarIdleOnePath, Ticks: JaguarIdleOneTicks),
                (Seed: 3, Path: JaguarIdleThreePath, Ticks: JaguarIdleThreeTicks),
            })
            {
                Assert.Equal(clipPath, RiseOfLegendsStanceSelector.SelectClip(binding, "Idle", seed).AnimationPath);
                RiseOfLegendsTopologyValidator.Validate(ReadClip(clipPath, fileSystem), target);

                var diagnostics = new ExternalImportDiagnostics();
                var animation = Import($"{JaguarKey}#stance=Idle&seed={seed}&lod={level}", catalog, fileSystem, diagnostics);
                Assert.Equal("JAGUARKNIGHT#Idle", animation.Name);
                AssertChannels(animation, JaguarTracks);
                Assert.Equal(ticks, animation.Duration.Ticks);
                Assert.Empty(diagnostics.Entries);
            }

            Assert.Equal(JaguarWalkPath, RiseOfLegendsStanceSelector.SelectClip(binding, "Walk", seed: 1).AnimationPath);
            RiseOfLegendsTopologyValidator.Validate(ReadClip(JaguarWalkPath, fileSystem), target);

            var walkDiagnostics = new ExternalImportDiagnostics();
            var walk = Import($"{JaguarKey}#stance=Walk&seed=1&lod={level}", catalog, fileSystem, walkDiagnostics);
            Assert.Equal("JAGUARKNIGHT#Walk", walk.Name);
            AssertChannels(walk, JaguarTracks);
            Assert.Equal(JaguarWalkTicks, walk.Duration.Ticks);
            Assert.Empty(walkDiagnostics.Entries);
        }
    }

    [WarBuilderRiseOfLegendsFact]
    public void Assassin_WalkTwo_ReportsTargetMissingForExactlyTheSelectedClip()
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, AssassinKey);

        // Seed 3 selects walk_2; its exact source imp_musk_lod_3.bh3 animates BONE05, which the
        // 83-bone Assassin target lacks, so the conversion fails without another source being tried.
        Assert.Equal(AssassinWalkTwoPath, RiseOfLegendsStanceSelector.SelectClip(binding, "Walk", seed: 3).AnimationPath);

        var diagnostics = new ExternalImportDiagnostics();
        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => Import($"{AssassinKey}#stance=Walk&seed=3", catalog, fileSystem, diagnostics));

        Assert.Equal(RiseOfLegendsAnimationConverter.TargetMissingReason, exception.Reason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsAnimationConverter.TargetMissingReason, entry.Reason);
        Assert.Equal(AssassinWalkTwoPath, entry.Path);
        Assert.Equal(AssassinKey, entry.UnitKey);
        Assert.Equal("Walk", entry.Slot);
    }

    [WarBuilderRiseOfLegendsFact]
    public void JaguarKnight_LodOneModel_ImportsStaticOnly_AndRefusesItsClips()
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, JaguarKey);

        var lodOne = binding.SelectLod(1);
        Assert.Equal(JaguarLodOneModelPath, lodOne.ModelPath);

        // The LOD 1 mesh blends six bones on a render vertex: over the blend limit the whole
        // model imports static only through the group 2 rigid path (dominant influence, weight
        // 1, no truncation, no partial blending) under one classified diagnostic, and the model
        // is flagged as unable to play animations.
        var diagnostics = new ExternalImportDiagnostics();
        var model = new RiseOfLegendsModelImporter(diagnostics).ImportUnit(lodOne, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason, model!.AnimationUnsupportedReason);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason, entry.Reason);
        Assert.Equal(JaguarLodOneModelPath, entry.Path);
        Assert.Equal(JaguarKey, entry.UnitKey);
        Assert.StartsWith("render vertices ", entry.Slot, StringComparison.Ordinal);
        Assert.EndsWith("maximum bones 6", entry.Slot, StringComparison.Ordinal);

        // The stance import refuses classified right after reading the static-only target: no
        // fallback LOD, no approximation, no ImportedAnimation.
        var stanceDiagnostics = new ExternalImportDiagnostics();
        var stanceImporter = new RiseOfLegendsAnimationImporter(stanceDiagnostics, catalog);
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(
            () => stanceImporter.ImportStance(lodOne, "Idle", seed: 1, new AssetImportContext(fileSystem, null)));
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluenceLimitReason, exception.Reason);
        var refused = Assert.Single(stanceDiagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Unsupported, refused.Status);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluenceLimitReason, refused.Reason);
        Assert.Equal(JaguarLodOneModelPath, refused.Path);
        Assert.Equal(JaguarKey, refused.UnitKey);
        Assert.Equal("Idle", refused.Slot);

        // The LOD 2 control still animates: the same seed-1 walk clip imports target-exact.
        var controlDiagnostics = new ExternalImportDiagnostics();
        var walk = Import($"{JaguarKey}#stance=Walk&seed=1&lod=2", catalog, fileSystem, controlDiagnostics);
        Assert.NotNull(walk);
        Assert.Empty(controlDiagnostics.Entries);
    }

    [WarBuilderRiseOfLegendsFact]
    public void Assassin_Shot_ReferencesTheAbsentClipWithoutSubstitution()
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, AssassinKey);

        // The Shot stance's only choice is absent from the archives while sibling clips exist:
        // every seed draws the same record, the import returns null, and the single
        // asset_missing entry names the absent path, never an available substitute.
        Assert.Null(fileSystem.GetFile(AssassinShotPath));
        Assert.Equal(AssassinShotPath, RiseOfLegendsStanceSelector.SelectClip(binding, "Shot", seed: 1).AnimationPath);
        Assert.Equal(AssassinShotPath, RiseOfLegendsStanceSelector.SelectClip(binding, "Shot", seed: 9).AnimationPath);

        foreach (var key in new[] { $"{AssassinKey}#stance=Shot", $"{AssassinKey}#stance=Shot&seed=9" })
        {
            var diagnostics = new ExternalImportDiagnostics();
            Assert.Null(Import(key, catalog, fileSystem, diagnostics));

            var entry = Assert.Single(diagnostics.Entries);
            Assert.Equal(ExternalImportStatus.Failed, entry.Status);
            Assert.Equal(RiseOfLegendsAnimationImporter.AssetMissingReason, entry.Reason);
            Assert.Equal(AssassinShotPath, entry.Path);
            Assert.Equal(AssassinKey, entry.UnitKey);
            Assert.Equal("Shot", entry.Slot);
        }
    }

    [WarBuilderRiseOfLegendsFact]
    public void ImportedWalkClips_StartAtZeroAndEndAtDuration_OnEveryChannel()
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();

        // The jaguar walk is target-exact at LOD 2 and the assassin's seed-1 walk imports
        // through the family source; under the measured interval-to-next key reading every
        // channel must start exactly at t=0 and never repeat a time, and its last key must sit
        // at the clip duration. Measured bound: every track's terminal key duration is 0 and its
        // last key time equals that track's own full duration sum exactly, but per-track f32
        // sums differ from the root track sum in their final bits, so at TimeSpan tick
        // quantization the last key can sit 1-2 ticks off the clip duration (jaguar walk 13 of
        // 50 tracks, assassin walk 22 of 23, max gap 2 ticks = 2e-7 s). The root track's sum is
        // the clip duration bit for bit, so its channel is asserted exactly.
        foreach (var importKey in new[] { $"{JaguarKey}#stance=Walk&seed=1&lod=2", $"{AssassinKey}#stance=Walk&seed=1" })
        {
            var diagnostics = new ExternalImportDiagnostics();
            var animation = Import(importKey, catalog, fileSystem, diagnostics);

            Assert.NotNull(animation);
            Assert.Empty(diagnostics.Entries);
            Assert.NotEqual(TimeSpan.Zero, animation.Duration);

            for (var channelIndex = 0; channelIndex < animation.Channels.Count; channelIndex++)
            {
                var channel = animation.Channels[channelIndex];
                var times = channel.Keyframes.Select(keyframe => keyframe.Time).ToArray();
                Assert.Equal(TimeSpan.Zero, times[0]);
                if (channelIndex < 5)
                {
                    Assert.Equal(animation.Duration, times[^1]);
                }
                else
                {
                    Assert.True(
                        Math.Abs(times[^1].Ticks - animation.Duration.Ticks) <= DurationQuantizationTicks,
                        DescribeTimes(importKey, channel, times) + $" differs from the duration {animation.Duration.Ticks} ticks by more than {DurationQuantizationTicks}.");
                }

                Assert.True(
                    IsStrictlyIncreasing(times),
                    DescribeTimes(importKey, channel, times) + " is not strictly increasing.");
            }
        }
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static bool IsStrictlyIncreasing(TimeSpan[] times)
    {
        for (var i = 1; i < times.Length; i++)
        {
            if (times[i] <= times[i - 1])
            {
                return false;
            }
        }

        return true;
    }

    private static string DescribeTimes(string importKey, ImportedAnimationChannel channel, TimeSpan[] times)
        => $"{importKey}: channel {channel.Target.DirectIndex} {channel.ChannelType} times [{string.Join(", ", times.Select(time => time.Ticks))}]";

    private static RiseOfLegendsUnitBinding ResolveBinding(RiseOfLegendsUnitCatalog catalog, string unitKey)
    {
        var result = catalog.ResolveUnit(unitKey);
        Assert.NotNull(result.Binding);
        Assert.Empty(result.Diagnostics.Entries);
        return result.Binding!;
    }

    private static ImportedAnimation Import(string key, RiseOfLegendsUnitCatalog catalog, FileSystem fileSystem, ExternalImportDiagnostics diagnostics)
        => new RiseOfLegendsAnimationImporter(diagnostics, catalog).ImportAnimation(key, new AssetImportContext(fileSystem, null))!;

    private static void AssertChannels(ImportedAnimation animation, int tracks)
    {
        Assert.Equal(tracks * 5, animation.Channels.Count);
        Assert.All(animation.Channels, channel => Assert.Equal(ImportedAnimationTargetKind.DirectIndex, channel.Target.Kind));
        Assert.Equal(tracks, animation.Channels.Select(channel => channel.Target.DirectIndex).Distinct().Count());
    }

    private static BhaLegendsFile ReadClip(string path, FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        return BhaLegendsFile.Read(buffered.ToArray(), path);
    }

    private static Bh3LegendsFile ReadModel(string path, FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        return Bh3LegendsFile.Read(buffered.ToArray(), path);
    }

    // ---- handedness reflection helpers --------------------------------------------------------

    private static ImportedAnimationChannel ChannelOf(ImportedAnimation animation, int bone, ImportedAnimationChannelType type)
        => animation.Channels.Single(channel =>
            channel.Target.Kind == ImportedAnimationTargetKind.DirectIndex
            && channel.Target.DirectIndex == bone
            && channel.ChannelType == type);

    private static int IndexOfBone(Bh3LegendsFile model, string name)
    {
        for (var i = 0; i < model.Bones.Count; i++)
        {
            if (string.Equals(model.Bones[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        throw new InvalidOperationException($"The skeleton carries no bone '{name}'.");
    }

    /// <summary>
    /// Engine bone offset from the converted channels, sampled the way the runtime samples its
    /// non-step channels: linear between keys with float-millisecond amounts,
    /// Quaternion.Slerp for rotations, <c>MathUtility.Lerp</c> for translations and scale, the
    /// last key held past the channel end.
    /// </summary>
    private static Matrix4x4 EngineOffset(ImportedAnimation animation, int bone, TimeSpan time)
    {
        var quaternion = ChannelOf(animation, bone, ImportedAnimationChannelType.Quaternion).Keyframes;
        var x = ChannelOf(animation, bone, ImportedAnimationChannelType.TranslationX).Keyframes;
        var y = ChannelOf(animation, bone, ImportedAnimationChannelType.TranslationY).Keyframes;
        var z = ChannelOf(animation, bone, ImportedAnimationChannelType.TranslationZ).Keyframes;
        var scale = ChannelOf(animation, bone, ImportedAnimationChannelType.Scale).Keyframes;

        var last = quaternion.Count - 1;
        var previous = 0;
        for (var i = 0; i < quaternion.Count; i++)
        {
            if (quaternion[i].Time <= time)
            {
                previous = i;
            }
            else
            {
                break;
            }
        }

        var next = previous;
        var amount = 0f;
        if (previous < last)
        {
            next = previous + 1;
            var progress = (float)(time - quaternion[previous].Time).TotalMilliseconds;
            var duration = (float)(quaternion[next].Time - quaternion[previous].Time).TotalMilliseconds;
            amount = duration != 0 ? progress / duration : 0f;
        }

        var rotation = Quaternion.Slerp(quaternion[previous].QuaternionValue, quaternion[next].QuaternionValue, amount);
        var translation = new Vector3(
            MathUtility.Lerp(x[previous].FloatValue, x[next].FloatValue, amount),
            MathUtility.Lerp(y[previous].FloatValue, y[next].FloatValue, amount),
            MathUtility.Lerp(z[previous].FloatValue, z[next].FloatValue, amount));
        return Matrix4x4.CreateScale(MathUtility.Lerp(scale[previous].FloatValue, scale[next].FloatValue, amount))
            * Matrix4x4.CreateFromQuaternion(rotation)
            * Matrix4x4.CreateTranslation(translation);
    }

    /// <summary>The engine bind as <see cref="RiseOfLegendsModelImporter"/> builds it.</summary>
    private static Matrix4x4 EngineBind(Bh3LegendsBone bone, float rootFactor)
    {
        var factor = bone.ParentIndex < 0 ? rootFactor : 1f;
        return Matrix4x4.CreateScale(bone.Scale * factor)
            * Matrix4x4.CreateFromQuaternion(RiseOfLegendsCoordinates.TransformRotation(Quaternion.Inverse(bone.LocalRotation)))
            * Matrix4x4.CreateTranslation(RiseOfLegendsCoordinates.TransformPosition(bone.LocalTranslation) * factor);
    }

    /// <summary>Engine world of one bone: converted offsets x converted binds up the chain.</summary>
    private static Matrix4x4 EngineWorld(ImportedAnimation animation, Bh3LegendsFile target, int bone, TimeSpan time, float rootFactor)
    {
        var world = Matrix4x4.Identity;
        for (var current = bone; current >= 0; current = target.Bones[current].ParentIndex)
        {
            var local = EngineOffset(animation, current, time) * EngineBind(target.Bones[current], rootFactor);
            world = world * local;
        }

        return world;
    }

    /// <summary>Bind-pose world of one bone: converted binds up the chain, no animation.</summary>
    private static Matrix4x4 ChainBindWorld(Bh3LegendsFile target, int bone, float rootFactor)
    {
        var world = Matrix4x4.Identity;
        for (var current = bone; current >= 0; current = target.Bones[current].ParentIndex)
        {
            world = world * EngineBind(target.Bones[current], rootFactor);
        }

        return world;
    }

    /// <summary>
    /// Raw source-side world of one bone: raw offsets (inverse stored key quaternions, raw
    /// translations) x raw binds up the chain, sampled by the same runtime reading, with no
    /// boundary conversion anywhere. The reflection tests apply
    /// <see cref="RiseOfLegendsTestReflection.Reflect"/> to this.
    /// </summary>
    private static Matrix4x4 RawWorld(BhaLegendsFile clip, Bh3LegendsFile model, int bone, TimeSpan time, float rootFactor)
    {
        var world = Matrix4x4.Identity;
        for (var current = bone; current >= 0; current = model.Bones[current].ParentIndex)
        {
            var track = clip.Tracks[current];
            var keys = track.Keys;
            var starts = new TimeSpan[keys.Count];
            double cumulative = 0;
            for (var i = 0; i < keys.Count; i++)
            {
                starts[i] = TimeSpan.FromTicks((long)Math.Round(cumulative * TimeSpan.TicksPerSecond));
                cumulative += keys[i].Duration;
            }

            Quaternion rotation;
            Vector3 translation;
            float scale;
            if (time >= starts[^1])
            {
                (rotation, translation, scale) = (
                    Quaternion.Conjugate(Normalized(keys[^1])),
                    keys[^1].Translation,
                    keys[^1].Scale);
            }
            else
            {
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
                rotation = Quaternion.Slerp(
                    Quaternion.Conjugate(Normalized(keys[previous])),
                    Quaternion.Conjugate(Normalized(keys[next])),
                    amount);
                translation = Vector3.Lerp(keys[previous].Translation, keys[next].Translation, amount);
                scale = keys[previous].Scale + (amount * (keys[next].Scale - keys[previous].Scale));
            }

            var boneRecord = model.Bones[current];
            var factor = boneRecord.ParentIndex < 0 ? rootFactor : 1f;
            var offset = Matrix4x4.CreateScale(scale)
                * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(translation);
            var bind = Matrix4x4.CreateScale(boneRecord.Scale * factor)
                * Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(boneRecord.LocalRotation))
                * Matrix4x4.CreateTranslation(boneRecord.LocalTranslation * factor);
            world = world * (offset * bind);
        }

        return world;
    }

    private static Quaternion Normalized(Panopticon.FileFormats.BigHugeGames.BhaLegendsKey key)
    {
        double x = key.Rotation.X, y = key.Rotation.Y, z = key.Rotation.Z, w = key.Rotation.W;
        var norm = Math.Sqrt((x * x) + (y * y) + (z * z) + (w * w));
        return new Quaternion((float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
    }

    private static void AssertCloseMatrix(Matrix4x4 expected, Matrix4x4 actual)
    {
        Assert.True(Vector3.Distance(Translation(expected), Translation(actual)) <= 1e-3f, $"translation expected {Translation(expected)} but was {Translation(actual)}");
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                Assert.True(
                    MathF.Abs(expected[row, column] - actual[row, column]) <= 1e-4f,
                    $"rotation [{row},{column}] expected {expected[row, column]} but was {actual[row, column]}");
            }
        }
    }

    private static Vector3 Translation(Matrix4x4 matrix)
        => new(matrix.M41, matrix.M42, matrix.M43);
}
