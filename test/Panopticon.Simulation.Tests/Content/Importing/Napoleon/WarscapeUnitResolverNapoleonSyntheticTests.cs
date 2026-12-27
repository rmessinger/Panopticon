using System;
using System.Linq;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Content.Importing.Empire;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Install-free tests of <see cref="WarscapeUnitResolver"/> for NAPOLEON: synthetic PFH0 packs with a uniform row and a
/// version 0 VRNT variant file.
/// </summary>
public sealed class WarscapeUnitResolverNapoleonSyntheticTests
{
    private const string Unit = WarscapeSyntheticContent.NapoleonUnitKey;

    [Fact]
    public void NapoleonResolvesVariantWithIndexedTextureAndEquipmentChoice()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Napoleon).Resolve(Unit, WarscapeSyntheticContent.NapoleonFaction);

            Assert.True(result.IsBound, result.Reason);
            var binding = result.Value!;
            Assert.Equal(WarscapeSyntheticContent.NapoleonFaction, binding.Faction);
            Assert.Equal("euroline", binding.SoldierModel);
            Assert.Equal("france_musket", binding.EquipmentTheme);
            Assert.Equal("man_musket", binding.ManAnimationTable);
            Assert.Equal(4, binding.Lods.Count);
            Assert.Equal("STAND_TRAINED_IDLE_1", binding.Idle.Slot);

            var variant = binding.Variant!;
            WarscapeTestHelpers.AssertFile(WarscapeSyntheticContent.NapoleonVariantPath, WarscapeBindingSource.Inferred, variant.File);
            Assert.Equal(new[] { "Heads", "Hats", "Muskets" }, variant.Slots.Select(slot => slot.Name));

            var heads = variant.Slots[0].Choices.Single();
            WarscapeTestHelpers.AssertFile("unitmodels/parts/head_b.variant_part_mesh", WarscapeBindingSource.Inferred, heads.Mesh!);
            Assert.Equal(2, heads.Textures.Count);
            WarscapeTestHelpers.AssertFile("unitmodels/parts/textures/head_b[01]_diffuse.dds", WarscapeBindingSource.Inferred, heads.Textures[0]);
            WarscapeTestHelpers.AssertFile("unitmodels/parts/textures/head_b[01]_normal.dds", WarscapeBindingSource.Inferred, heads.Textures[1]);

            var hats = variant.Slots[1].Choices.Single();
            WarscapeTestHelpers.AssertFile("unitmodels/parts/hat_a.variant_part_mesh", WarscapeBindingSource.Inferred, hats.Mesh!);
            WarscapeTestHelpers.AssertFile("unitmodels/parts/textures/hat_a_diffuse.dds", WarscapeBindingSource.Inferred, Assert.Single(hats.Textures));

            var musket = variant.Slots[2].Choices.Single();
            Assert.Equal("musket_01", musket.Name);
            Assert.Null(musket.Mesh);
            Assert.Empty(musket.Textures);
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon));
    }

    [Fact]
    public void MissingUniformForFactionGivesAReasonNamingTheFaction()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Napoleon).Resolve(Unit, "spain");

            Assert.False(result.IsBound);
            Assert.Equal($"unit '{Unit}' has no uniforms row for faction 'spain'", result.Reason);
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon));
    }

    [Fact]
    public void NapoleonRequiresAFaction()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var resolver = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Napoleon);

            Assert.Throws<ArgumentNullException>(() => resolver.Resolve(Unit));
        }, WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon));
    }

    [Fact]
    public void MissingVariantFileGivesAReasonNamingThePath()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon);
        content.RemoveFile(WarscapeSyntheticContent.NapoleonVariantPath);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var result = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Napoleon).Resolve(Unit, WarscapeSyntheticContent.NapoleonFaction);

            Assert.Equal($"file '{WarscapeSyntheticContent.NapoleonVariantPath}' is not in the packs", result.Reason);
        }, content);
    }
}
