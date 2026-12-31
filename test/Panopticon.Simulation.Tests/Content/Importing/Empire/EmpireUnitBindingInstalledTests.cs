using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Reads the installed EMPIRE: Total War packs through the Warscape binder. Interactive: requires EMPIRE_TOTAL_WAR_PATH.
/// Expected values are the measured install values; a mismatch is reported, not adjusted.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireUnitBindingInstalledTests
{
    private const string UnitKey = "euro_line_infantry";
    private const string TablesPath = "animations/animation_tables/animation_tables.txt";
    private const string FragmentDirectory = @"animations\battleconfiguration";
    private const string CorruptFragment = "sword_and_shield_movement_fragment.txt";

    [EmpireFact]
    public void EveryEmpireSchemaTableDecodesItsEffectiveFileToTheExactEnd()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();

        foreach (var schema in EmpireDbSchema.Tables.Values)
        {
            var table = WarscapeTestHelpers.ReadEffectiveTable(fileSystem, schema);
            Assert.Equal(schema.Version, table.Version);
        }

        Assert.Equal(10, EmpireDbSchema.Tables.Count);
    }

    [EmpireFact]
    public void ProofUnitEuroLineInfantryBindsToTheExpectedFiles()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();

        var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(UnitKey);

        Assert.True(result.IsBound, result.Reason);
        var binding = result.Value!;
        Assert.Equal("infantry_line", binding.UnitClass);
        Assert.Equal("euroline", binding.SoldierModel);
        Assert.Equal("infantry_euro_medium", binding.ManEntity);
        Assert.Equal("man_musket", binding.ManAnimationTable);
        Assert.Equal("man", binding.SkeletonType);
        Assert.Equal(
            new[] { "man_common_fragment", "musket_death_fragment", "climb_fragment", "musket_fragment" },
            binding.Fragments);
        Assert.Equal("x_euro_musket", binding.EquipmentTheme);

        var expectedLods = new[]
        {
            ("unitmodels/euro_line_infantry_lod1.variant_weighted_mesh", 5f),
            ("unitmodels/euro_line_infantry_lod2.variant_weighted_mesh", 10f),
            ("unitmodels/euro_line_infantry_lod3.variant_weighted_mesh", 15f),
            ("unitmodels/euro_line_infantry_lod4.variant_weighted_mesh", 0f),
        };
        Assert.Equal(expectedLods.Length, binding.Lods.Count);
        for (var i = 0; i < expectedLods.Length; i++)
        {
            WarscapeTestHelpers.AssertFile(expectedLods[i].Item1, WarscapeBindingSource.Data, binding.Lods[i].File);
            Assert.Equal(expectedLods[i].Item2, binding.Lods[i].Range);
        }

        Assert.Equal(3, binding.Textures.Count);
        WarscapeTestHelpers.AssertFile("unitmodels/textures/euro_line_infantry_diffuse.dds", WarscapeBindingSource.Inferred, binding.Textures[0]);
        WarscapeTestHelpers.AssertFile("unitmodels/textures/euro_line_infantry_normal.dds", WarscapeBindingSource.Inferred, binding.Textures[1]);
        WarscapeTestHelpers.AssertFile("unitmodels/textures/euro_line_infantry_gloss_map.dds", WarscapeBindingSource.Inferred, binding.Textures[2]);

        Assert.NotNull(binding.ReferencePose);
        WarscapeTestHelpers.AssertFile("animations/reference/tpose.anim", WarscapeBindingSource.Inferred, binding.ReferencePose!.File);
        Assert.Equal("Hips", binding.ReferencePose.RootNode);

        Assert.Equal("STAND_TRAINED_IDLE_1", binding.Idle.Slot);
        WarscapeTestHelpers.AssertFile(
            "animations/men/musket/mus_stand_trained/mus_t_idle_1.anim",
            WarscapeBindingSource.Data,
            binding.Idle.Variants[0].File);
        Assert.Equal(0.5f, binding.Idle.Variants[0].BlendInTime);

        Assert.Equal("WALK_TRAINED_1", binding.March.Slot);
        WarscapeTestHelpers.AssertFile(
            "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim",
            WarscapeBindingSource.Data,
            binding.March.Variants[0].File);
        Assert.Equal(0.25f, binding.March.Variants[0].BlendInTime);
    }

    [EmpireFact]
    public void AnimationTablesFileParsesAndOnlyTheCorruptFragmentFails()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();

        var tables = AnimationTableSet.Parse(WarscapePaths.ReadText(fileSystem, TablesPath), TablesPath, AnimationTextDialect.Empire);
        Assert.Equal(49, tables.Tables.Count);

        var failures = new List<string>();
        var missingClips = new List<string>();
        foreach (var entry in fileSystem.GetFilesInDirectory(FragmentDirectory, "*_fragment.txt"))
        {
            var path = WarscapePaths.Normalize(entry.FilePath);
            try
            {
                var fragment = FragmentFile.Parse(WarscapePaths.ReadText(fileSystem, path), path, AnimationTextDialect.Empire);
                missingClips.AddRange(fragment.Slots.Values
                    .SelectMany(slot => slot.Clips)
                    .Where(clip => !WarscapePaths.Exists(fileSystem, clip.PackPath))
                    .Select(clip => clip.PackPath));
            }
            catch (InvalidDataException)
            {
                failures.Add(Path.GetFileName(path));
            }
        }

        Assert.Equal(new[] { CorruptFragment }, failures);
        Assert.Empty(missingClips);
    }
}
