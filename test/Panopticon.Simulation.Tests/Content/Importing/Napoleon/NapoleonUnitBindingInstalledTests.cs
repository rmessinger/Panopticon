using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Tests.Content.Importing.Empire;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Reads the installed NAPOLEON: Total War packs through the Warscape binder. Interactive: requires NAPOLEON_TOTAL_WAR_PATH.
/// Expected values are the measured install values; a mismatch is reported, not adjusted.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonUnitBindingInstalledTests
{
    private const string UnitKey = "Inf_Line_French_Fusiliers";
    private const string Faction = "france";
    private const string TablesPath = "animations/animation_tables/animation_tables.txt";
    private const string FragmentDirectory = @"animations\battleconfiguration";
    private const string VariantPath = "variantmodels/units/france_inf_line_french_fusiliers.soldier.unit_variant";

    [NapoleonFact]
    public void EveryNapoleonSchemaTableDecodesItsEffectiveFileToTheExactEnd()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();

        foreach (var schema in NapoleonDbSchema.Tables.Values)
        {
            var table = WarscapeTestHelpers.ReadEffectiveTable(fileSystem, schema);
            Assert.Equal(schema.Version, table.Version);
        }

        Assert.Equal(11, NapoleonDbSchema.Tables.Count);
    }

    [NapoleonFact]
    public void ProofUnitInfLineFrenchFusiliersBindsToTheExpectedFiles()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();

        var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Napoleon).Resolve(UnitKey, Faction);

        Assert.True(result.IsBound, result.Reason);
        var binding = result.Value!;
        Assert.Equal(Faction, binding.Faction);
        Assert.Equal("euroline", binding.SoldierModel);
        Assert.Equal("france_musket", binding.EquipmentTheme);
        Assert.Equal("man_musket", binding.ManAnimationTable);
        Assert.Equal("man", binding.SkeletonType);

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

        var variant = binding.Variant!;
        WarscapeTestHelpers.AssertFile(VariantPath, WarscapeBindingSource.Inferred, variant.File);

        var parts = variant.Slots
            .SelectMany(slot => slot.Choices.Where(choice => choice.Mesh is not null).Select(_ => slot.Name))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(
            new[] { "belts", "belts", "hands", "Hats", "Hats", "Heads", "Legs", "Torsos" },
            parts);

        var equipmentChoices = variant.Slots.SelectMany(slot => slot.Choices).Count(choice => choice.Mesh is null);
        Assert.Equal(26, equipmentChoices);
    }

    [NapoleonFact]
    public void AnimationTablesFileParsesAndNoFragmentFails()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();

        var tables = AnimationTableSet.Parse(WarscapePaths.ReadText(fileSystem, TablesPath), TablesPath, AnimationTextDialect.Empire);
        Assert.Equal(50, tables.Tables.Count);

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

        Assert.Empty(failures);
        Assert.Empty(missingClips);
    }
}
