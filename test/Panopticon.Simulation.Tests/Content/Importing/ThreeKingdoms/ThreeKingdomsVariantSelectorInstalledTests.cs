#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsVariantSelectorInstalledTests
{
    private const string WoodSpearPath = @"variantmeshes\variantmeshdefinitions\unit_wood_spear_warriors.variantmeshdefinition";
    private const string UnitKey = "unit_wood_spear_warriors";
    private const int Seed = 1;
    private const int Soldiers = 16;

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsVariantSelectorInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    public void WoodSpearChainSelectsFullPartsAndSpearInEverySoldier()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());

        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var selection = ThreeKingdomsVariantSelector.Select(fileSystem, WoodSpearPath, UnitKey, Seed, soldier);

            Assert.Single(selection.Parts, part => part.SlotIdentity == "helmet#1");
            Assert.Single(selection.Parts, part => part.SlotIdentity == "shoulder_pads#1");
            Assert.Single(selection.Parts, part => part.SlotIdentity == "shoe#1");

            var body = Assert.Single(selection.Parts, part => part.SourceFile.Contains("set_skin_chinese_male_06", StringComparison.OrdinalIgnoreCase));
            Assert.EndsWith("> body#1", body.SlotIdentity, StringComparison.Ordinal);

            var spear = Assert.Single(selection.Parts, part => part.SlotIdentity.EndsWith("> weapon_1#1", StringComparison.Ordinal));
            Assert.Contains("set_melee_chinese_unit_2h_spear_1_base", spear.SourceFile, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("spear", spear.ModelPath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("weapon_1", spear.EffectiveAttachPoint);

            foreach (var part in selection.Parts)
            {
                Assert.NotNull(fileSystem.GetFile(part.ModelPath));
            }
        }
    }

    [ThreeKingdomsFact]
    public void WoodSpearChainVariesAcrossSoldiers()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());

        var signatures = Enumerable.Range(0, Soldiers)
            .Select(soldier => Signature(ThreeKingdomsVariantSelector.Select(fileSystem, WoodSpearPath, UnitKey, Seed, soldier)))
            .Distinct()
            .ToList();

        _output.WriteLine($"wood spear distinct soldier signatures over {Soldiers} soldiers: {signatures.Count}");
        Assert.True(signatures.Count >= 2, "soldiers should not all select the same parts");
    }

    [ThreeKingdomsFact]
    public void WoodSpearChainRepeatedSeedGivesIdenticalSelection()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());

        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var first = ThreeKingdomsVariantSelector.Select(fileSystem, WoodSpearPath, UnitKey, Seed, soldier);
            var second = ThreeKingdomsVariantSelector.Select(fileSystem, WoodSpearPath, UnitKey, Seed, soldier);
            Assert.Equal(first.Parts, second.Parts);
            Assert.Equal(first.Diagnostics, second.Diagnostics);
        }
    }

    [ThreeKingdomsFact]
    public void WoodSpearChainEveryReachableModelExists()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        var models = 0;

        Walk(fileSystem, WoodSpearPath, visited, missing, ref models);

        _output.WriteLine($"wood spear reachable models: {models}; missing: {missing.Count}");
        Assert.Empty(missing);
        Assert.True(models > 0);
    }

    private static string Signature(ThreeKingdomsVariantSelector.Selection selection)
    {
        return string.Join("|", selection.Parts.Select(part => $"{part.SlotIdentity}={part.ModelPath}"));
    }

    private static void Walk(
        FileSystem fileSystem,
        string definition,
        HashSet<string> visited,
        List<string> missing,
        ref int models)
    {
        if (!visited.Add(definition.Replace('\\', '/')))
        {
            return;
        }

        FileSystemEntry? entry = fileSystem.GetFile(definition);
        Assert.NotNull(entry);
        using Stream stream = entry!.Open();
        var file = ThreeKingdomsVariantMeshDefinitionFile.Read(stream, entry.FilePath);
        WalkNodes(fileSystem, file.Nodes, visited, missing, ref models);
    }

    private static void WalkNodes(
        FileSystem fileSystem,
        IReadOnlyList<ThreeKingdomsVariantMeshDefinitionFile.Node> nodes,
        HashSet<string> visited,
        List<string> missing,
        ref int models)
    {
        foreach (var slot in nodes.OfType<ThreeKingdomsVariantMeshDefinitionFile.Slot>())
        {
            foreach (var entry in slot.Entries)
            {
                switch (entry)
                {
                    case ThreeKingdomsVariantMeshDefinitionFile.Choice choice:
                        if (choice.Model is not null)
                        {
                            models++;
                            if (fileSystem.GetFile(choice.Model) is null)
                            {
                                missing.Add(choice.Model);
                            }
                        }

                        WalkNodes(fileSystem, choice.Nodes, visited, missing, ref models);
                        break;
                    case ThreeKingdomsVariantMeshDefinitionFile.Reference reference:
                        Walk(fileSystem, reference.Definition, visited, missing, ref models);
                        break;
                }
            }
        }
    }
}
