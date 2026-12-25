#nullable enable

using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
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
/// and Walk clips are target-exact against the LOD 2 and LOD 3 models; the Jaguar LOD 1 model is
/// refused by the production model importer under skin_influence_limit (render vertex 468 blends
/// six distinct bones); Imp_Musk_walk_2's exact source imp_musk_lod_3.bh3 animates BONE05, which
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
    public void JaguarKnight_LodOneModel_IsUnsupportedWithSixInfluences()
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var binding = ResolveBinding(catalog, JaguarKey);

        var lodOne = binding.SelectLod(1);
        Assert.Equal(JaguarLodOneModelPath, lodOne.ModelPath);

        // The LOD 1 mesh blends six bones on a render vertex; the production model importer
        // refuses it instead of truncating, which is why the binding tests use LOD 2 and LOD 3.
        var diagnostics = new ExternalImportDiagnostics();
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(
            () => new RiseOfLegendsModelImporter(diagnostics).ImportUnit(lodOne, new AssetImportContext(fileSystem, null)));

        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluenceLimitReason, exception.Reason);
        Assert.Contains("6 distinct bones", exception.Message, StringComparison.Ordinal);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Unsupported, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluenceLimitReason, entry.Reason);
        Assert.Equal(JaguarLodOneModelPath, entry.Path);
        Assert.Equal(JaguarKey, entry.UnitKey);
        Assert.Equal("render vertex 468 bones 6", entry.Slot);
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
}
