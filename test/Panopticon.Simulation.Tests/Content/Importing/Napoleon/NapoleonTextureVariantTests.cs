using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Content.Importing.Empire;
using Panopticon.Tests.Content.Importing.Shogun2;
using Xunit;
using static Panopticon.Tests.Content.Importing.Napoleon.NapoleonSoldierSynthetic;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Diffuse choice for stems that only have indexed diffuse files (<c>stem[NN]_diffuse.dds</c>). Two parts on one skin
/// stem share the index; a plain <c>stem_diffuse.dds</c> wins over the indexed files.
/// </summary>
public sealed class NapoleonTextureVariantTests
{
    private const int Seed = 1;
    private const int SquadSize = 8;
    private const string SkinStem = "unitmodels/parts/textures/skin";
    private const string HandsMesh = "unitmodels/parts/hands_a";

    [Fact]
    public void PartsSharingAnIndexedSkinStemGetTheSameIndexThatVariesBySoldier()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composer = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics());
            var soldiers = Enumerable.Range(0, SquadSize).Select(i => composer.Compose(UnitKey, Faction, i, Seed)).ToList();

            foreach (var soldier in soldiers)
            {
                Assert.Equal(new[] { "Heads", "Hands" }, soldier.Picks.Select(p => p.Slot));
                Assert.Equal(soldier.Picks[0].DiffusePath, soldier.Picks[1].DiffusePath);
                Assert.Contains("skin[0", soldier.Picks[0].DiffusePath);
            }

            Assert.True(
                soldiers.Select(s => s.Picks[0].DiffusePath).Distinct().Count() > 1,
                "the indexed skin choice did not vary across eight soldiers");
        }, SkinContent(plainDiffuse: false));
    }

    [Fact]
    public void PlainDiffuseWinsOverIndexedFiles()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var composer = new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics());
            for (var i = 0; i < SquadSize; i++)
            {
                var soldier = composer.Compose(UnitKey, Faction, i, Seed);
                Assert.Equal("unitmodels/parts/textures/skin_diffuse.dds", soldier.Picks[0].DiffusePath, ignoreCase: true);
            }
        }, SkinContent(plainDiffuse: true));
    }

    /// <summary>A variant whose Heads and Hands parts both use <see cref="SkinStem"/>, with three indexed diffuse files.</summary>
    private static WarscapeSyntheticContent SkinContent(bool plainDiffuse)
    {
        return SoldierContent(edit: c =>
        {
            c.AddBytes(VariantPath, SyntheticVrntBuilder.Build(0, new[]
            {
                new SyntheticVrntCategory("Heads", new[] { new SyntheticVrntChoice("unitmodels/parts/head_b", SkinStem) }),
                new SyntheticVrntCategory("Hands", new[] { new SyntheticVrntChoice(HandsMesh, SkinStem) }),
            }));
            c.AddBytes(HandsMesh + ".variant_part_mesh", HeadBytes());
            for (var level = 1; level <= 3; level++)
            {
                c.AddBytes($"{SkinStem}[{level:D2}]_diffuse.dds", Dds());
            }

            if (plainDiffuse)
            {
                c.AddBytes(SkinStem + "_diffuse.dds", Dds());
            }
        });
    }
}
