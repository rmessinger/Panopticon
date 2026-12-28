using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Tests.Content.Importing.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Install-free tests of <see cref="WarscapeUnitResolver"/> for EMPIRE: synthetic PFH0 packs in a temp directory.
/// </summary>
public sealed class WarscapeUnitResolverSyntheticTests
{
    private const string Unit = WarscapeSyntheticContent.EmpireUnitKey;
    private const string MusketWalk = "animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim";

    [Fact]
    public void EmpireResolvesSyntheticUnitEndToEnd()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(Unit);

            Assert.True(result.IsBound, result.Reason);
            var binding = result.Value!;
            Assert.Equal("infantry_line", binding.UnitClass);
            Assert.Null(binding.Faction);
            Assert.Null(binding.Variant);
            Assert.Equal("euroline", binding.SoldierModel);
            Assert.Equal("infantry_euro_medium", binding.ManEntity);
            Assert.Equal("man_musket", binding.ManAnimationTable);
            Assert.Equal("man", binding.SkeletonType);
            Assert.Equal(new[] { "man_common_fragment", "musket_fragment" }, binding.Fragments);

            Assert.Equal(4, binding.Lods.Count);
            for (var i = 0; i < 4; i++)
            {
                WarscapeTestHelpers.AssertFile(
                    $"unitmodels/euro_line_infantry_lod{i + 1}.variant_weighted_mesh",
                    WarscapeBindingSource.Data,
                    binding.Lods[i].File);
            }

            Assert.Equal(new[] { 5f, 10f, 15f, 0f }, binding.Lods.Select(lod => lod.Range));

            Assert.Equal(3, binding.Textures.Count);
            WarscapeTestHelpers.AssertFile("UnitModels/Textures/Euro_line_Infantry_diffuse.dds", WarscapeBindingSource.Inferred, binding.Textures[0]);
            WarscapeTestHelpers.AssertFile("UnitModels/Textures/Euro_line_Infantry_normal.dds", WarscapeBindingSource.Inferred, binding.Textures[1]);
            WarscapeTestHelpers.AssertFile("UnitModels/Textures/Euro_line_Infantry_gloss_map.dds", WarscapeBindingSource.Inferred, binding.Textures[2]);

            var equipment = Assert.Single(binding.Equipment);
            Assert.Equal("primary_weapon", equipment.Slot);
            Assert.Equal("x_euro_musket_primary", equipment.EquipmentKey);
            Assert.Equal(new[] { "x_euro_musket_rifle" }, equipment.ItemNames);

            Assert.NotNull(binding.ReferencePose);
            WarscapeTestHelpers.AssertFile("animations/reference/tpose.anim", WarscapeBindingSource.Inferred, binding.ReferencePose!.File);
            Assert.Equal("Hips", binding.ReferencePose.RootNode);

            Assert.Equal("STAND_TRAINED_IDLE_1", binding.Idle.Slot);
            Assert.Equal("musket_fragment", binding.Idle.WinningFragment);
            var idle = Assert.Single(binding.Idle.Variants);
            Assert.Equal(0.5f, idle.BlendInTime);
            WarscapeTestHelpers.AssertFile("animations/men/musket/mus_stand_trained/mus_t_idle_1.anim", WarscapeBindingSource.Data, idle.File);

            Assert.Equal("WALK_TRAINED_1", binding.March.Slot);
            var march = Assert.Single(binding.March.Variants);
            Assert.Equal(0.25f, march.BlendInTime);
            WarscapeTestHelpers.AssertFile(MusketWalk, WarscapeBindingSource.Data, march.File);
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Empire));
    }

    [Fact]
    public void EmpireIgnoresFactionAndResolvesTheSameUnit()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var resolver = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire);

            var plain = resolver.Resolve(Unit);
            var withFaction = resolver.Resolve(Unit, "france");

            Assert.Equal(WarscapeTestHelpers.Describe(plain), WarscapeTestHelpers.Describe(withFaction));
            Assert.Null(withFaction.Value!.Faction);
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Empire));
    }

    [Fact]
    public void PatchOverridingUnitStatsChangesTheIdleAndMarchSlots()
    {
        var patch = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        patch.AddStatsRow(Unit, "untrained", "euroline", WarscapeSyntheticContent.EmpireTheme);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(Unit);

            Assert.True(result.IsBound, result.Reason);
            Assert.Equal("untrained", result.Value!.TrainingLevel);
            Assert.Equal("STAND_IDLE_1", result.Value.Idle.Slot);
            Assert.Equal("man_common_fragment", result.Value.Idle.WinningFragment);
            Assert.Equal("WALK_1", result.Value.March.Slot);
            WarscapeTestHelpers.AssertFile("animations/men/common/walk_1.anim", WarscapeBindingSource.Data, result.Value.March.Variants.Single().File);
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Empire), patch);
    }

    [Fact]
    public void PatchFragmentOverrideChangesTheBoundClip()
    {
        const string patchedIdle = "animations/men/musket/patched/mus_t_idle_patched.anim";
        var patch = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        patch.AddText("animations/battleconfiguration/musket_fragment.txt", WarscapeSyntheticContent.Crlf(
            "version 1",
            $"STAND_TRAINED_IDLE_1 filename = \"{patchedIdle}\" blend_in_time = 0.75",
            "WALK_TRAINED_1 filename = \"animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim\" blend_in_time = 0.25"));
        patch.AddBinary(patchedIdle);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(Unit);

            Assert.True(result.IsBound, result.Reason);
            var idle = result.Value!.Idle.Variants.Single();
            WarscapeTestHelpers.AssertFile(patchedIdle, WarscapeBindingSource.Data, idle.File);
            Assert.Equal(0.75f, idle.BlendInTime);
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Empire), patch);
    }

    [Fact]
    public void UnknownUnitGivesAReasonNamingTheUnit()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve("no_such_unit");

            Assert.False(result.IsBound);
            Assert.Null(result.Value);
            Assert.Equal("unit 'no_such_unit' is not in units", result.Reason);
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Empire));
    }

    [Fact]
    public void UnitWithoutStatsRowGivesAReason()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddRow(content.Schemas.Units, ("key", "orphan_unit"), ("class", "infantry_line"));

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve("orphan_unit");

            Assert.Equal("unit 'orphan_unit' has no unit_stats_land row", result.Reason);
        }, content);
    }

    [Fact]
    public void SoldierModelWithoutAnimatedRowGivesAReason()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddRow(content.Schemas.Units, ("key", "orphan_unit"), ("class", "infantry_line"));
        content.AddStatsRow("orphan_unit", "trained", "ghost", WarscapeSyntheticContent.EmpireTheme);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve("orphan_unit");

            Assert.Equal("soldier model 'ghost' has no warscape_animated row", result.Reason);
        }, content);
    }

    [Fact]
    public void SoldierModelWithoutLodRowsGivesAReason()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddRow(content.Schemas.Units, ("key", "orphan_unit"), ("class", "infantry_line"));
        content.AddStatsRow("orphan_unit", "trained", "bare", WarscapeSyntheticContent.EmpireTheme);
        content.AddRow(content.Schemas.WarscapeAnimated, ("key", "bare"), ("texture_filename_base", "UnitModels/Textures/Euro_line_Infantry"));

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve("orphan_unit");

            Assert.Equal("soldier model 'bare' has no warscape_animated_lod rows", result.Reason);
        }, content);
    }

    [Fact]
    public void MissingClipFileGivesAReasonNamingThePath()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.RemoveFile(MusketWalk);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(Unit);

            Assert.False(result.IsBound);
            Assert.Equal($"file '{MusketWalk}' is not in the packs", result.Reason);
        }, content);
    }

    [Fact]
    public void MalformedAnimationTablesFileThrowsInvalidData()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddText("animations/animation_tables/animation_tables.txt", WarscapeSyntheticContent.Crlf(
            "version 1",
            "animation_table man_musket",
            "{",
            "\tskeleton_type\tman"));

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            Assert.Throws<InvalidDataException>(() => new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire));
        }, content);
    }

    [Fact]
    public void MalformedFragmentTextThrowsInvalidData()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddText("animations/battleconfiguration/musket_fragment.txt", WarscapeSyntheticContent.Crlf(
            "version 1",
            "STAND_TRAINED_IDLE_1 filename = \"animations/x.anim\" blend_in_time = nope"));

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var resolver = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire);

            Assert.Throws<InvalidDataException>(() => resolver.Resolve(Unit));
        }, content);
    }

    [Fact]
    public void MalformedUnitsTableThrowsInvalidData()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        var schema = content.Schemas.Units;
        var bytes = SyntheticDbTableBuilder.Build(schema, new[] { WarscapeSyntheticContent.Row(schema, ("key", Unit), ("class", "infantry_line")) });
        content.AddRawTable(schema, bytes[..^1]);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            Assert.Throws<InvalidDataException>(() => new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire));
        }, content);
    }

    [Fact]
    public void MissingEquipmentThemeRowGivesAReasonNamingTheTheme()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddRow(content.Schemas.Units, ("key", "orphan_unit"), ("class", "infantry_line"));
        content.AddStatsRow("orphan_unit", "trained", "euroline", "ghost_theme");

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve("orphan_unit");

            Assert.False(result.IsBound);
            Assert.Null(result.Value);
            Assert.Equal("equipment theme 'ghost_theme' has no warscape_equipment_themes row", result.Reason);
        }, content);
    }

    [Fact]
    public void EquipmentKeyWithoutItemRowGivesAReasonNamingTheKey()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddRow(content.Schemas.EquipmentThemes, ("theme", "orphan_theme"), ("primary_weapon", "orphan_primary"));
        content.AddRow(content.Schemas.Units, ("key", "orphan_unit"), ("class", "infantry_line"));
        content.AddStatsRow("orphan_unit", "trained", "euroline", "orphan_theme");

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve("orphan_unit");

            Assert.False(result.IsBound);
            Assert.Null(result.Value);
            Assert.Equal("equipment key 'orphan_primary' has no warscape_equipment_items row", result.Reason);
        }, content);
    }

    [Fact]
    public void SkeletonTypeOtherThanManBindsWithoutAReferencePose()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddText("animations/animation_tables/animation_tables.txt", WarscapeSyntheticContent.Crlf(
            "version 1",
            "animation_table man_musket",
            "{",
            "\tskeleton_type\thorse",
            "\tfragment\tman_common_fragment",
            "\tfragment\tmusket_fragment",
            "}"));

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(Unit);

            Assert.True(result.IsBound, result.Reason);
            Assert.Equal("horse", result.Value!.SkeletonType);
            Assert.Null(result.Value.ReferencePose);
            Assert.Equal("skeleton type 'horse' has no reference pose mapping", result.Value.ReferencePoseDiagnostic);
            Assert.Equal("STAND_TRAINED_IDLE_1", result.Value.Idle.Slot);
        }, content);
    }

    [Fact]
    public void TwoIndependentResolutionsAreEqual()
    {
        string first = string.Empty;
        string second = string.Empty;
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            first = WarscapeTestHelpers.Describe(new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(Unit));
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Empire));
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            second = WarscapeTestHelpers.Describe(new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire).Resolve(Unit));
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Empire));

        Assert.False(string.IsNullOrEmpty(first));
        Assert.Equal(first, second);
    }
}
