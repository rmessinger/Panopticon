#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;
using Choice = Panopticon.FileFormats.Pack.ThreeKingdomsVariantMeshDefinitionFile.Choice;
using Metadata = Panopticon.FileFormats.Pack.ThreeKingdomsVariantMeshDefinitionFile.Metadata;
using Node = Panopticon.FileFormats.Pack.ThreeKingdomsVariantMeshDefinitionFile.Node;
using Reference = Panopticon.FileFormats.Pack.ThreeKingdomsVariantMeshDefinitionFile.Reference;
using Slot = Panopticon.FileFormats.Pack.ThreeKingdomsVariantMeshDefinitionFile.Slot;
using Tint = Panopticon.FileFormats.Pack.ThreeKingdomsVariantMeshDefinitionFile.Tint;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsVariantMeshDefinitionInstalledTests
{
    private const string WoodSpearPath = @"variantmeshes\variantmeshdefinitions\unit_wood_spear_warriors.variantmeshdefinition";

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsVariantMeshDefinitionInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    public void InstalledVariantMeshDefinitionsAllParseWithExpectedCensus()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var census = new Census();
        int files = 0;

        foreach (FileSystemEntry entry in fileSystem.GetFilesInDirectory(
                     string.Empty,
                     "*.variantmeshdefinition",
                     SearchOption.AllDirectories))
        {
            ThreeKingdomsVariantMeshDefinitionFile file = ReadFile(entry);
            files++;
            census.Add(file);
        }

        _output.WriteLine(
            $"VMD census: files={files}; slots={census.Slots}; choices={census.Choices}; references={census.References}; " +
            $"metadata={census.MetadataCount}; tints={census.Tints}; masks0/1/2={census.Mask0}/{census.Mask1}/{census.Mask2}; " +
            $"emptyChoices={census.EmptyChoices}; filesWithDuplicateSlotNames={census.FilesWithDuplicateSlotNames}; " +
            $"mixedSlots={census.MixedSlots}");

        Assert.Equal(1487, files);
        Assert.Equal(1487, census.Roots);
        Assert.Equal(1337, census.References);
        Assert.Equal(4, census.FilesWithDuplicateSlotNames);
        Assert.Equal(6, census.MixedSlots);
    }

    [ThreeKingdomsFact]
    public void InstalledReferencesAllResolveToFiles()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var unresolved = new List<string>();
        int resolved = 0;

        foreach (FileSystemEntry entry in fileSystem.GetFilesInDirectory(
                     string.Empty,
                     "*.variantmeshdefinition",
                     SearchOption.AllDirectories))
        {
            foreach (Reference reference in AllReferences(ReadFile(entry)))
            {
                if (fileSystem.GetFile(reference.Definition) is null)
                {
                    unresolved.Add($"{entry.FilePath} -> {reference.Definition}");
                }
                else
                {
                    resolved++;
                }
            }
        }

        _output.WriteLine($"VMD references: resolved={resolved}; unresolved={unresolved.Count}");
        Assert.Empty(unresolved);
        Assert.Equal(1337, resolved);
    }

    [ThreeKingdomsFact]
    public void InstalledWoodSpearProofParsesDirectSlotsAndReferences()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        FileSystemEntry? entry = fileSystem.GetFile(WoodSpearPath);
        Assert.NotNull(entry);

        ThreeKingdomsVariantMeshDefinitionFile file = ReadFile(entry!);
        var slots = file.Nodes.OfType<Slot>().ToList();
        Assert.Equal(36, slots.Count);
        Assert.Equal(36, file.Nodes.Count(node => node is Slot));
        Assert.Single(file.Nodes.OfType<Metadata>());

        Slot body = slots.Single(slot => slot.Name == "body");
        var bodyReference = Assert.IsType<Reference>(Assert.Single(body.Entries));
        Assert.Equal(
            "VariantMeshes/VariantMeshDefinitions/set_unit_skins/set_skin_chinese_male_06.VariantMeshDefinition",
            bodyReference.Definition);
        ThreeKingdomsVariantMeshDefinitionFile bodySkin = ReadFile(fileSystem.GetFile(bodyReference.Definition)!);
        Slot skinBody = bodySkin.Nodes.OfType<Slot>().Single(slot => slot.Name == "body");
        Assert.Equal(5, skinBody.Entries.Count(entry => entry is Choice));

        Slot melee = slots.Single(slot => slot.Name == "set_melee");
        var meleeReference = Assert.IsType<Reference>(Assert.Single(melee.Entries));
        Assert.Equal(
            "VariantMeshes/VariantMeshDefinitions/set_unit_melee/set_melee_chinese_unit_2h_spear_1_base.VariantMeshDefinition",
            meleeReference.Definition);
        ThreeKingdomsVariantMeshDefinitionFile meleeFile = ReadFile(fileSystem.GetFile(meleeReference.Definition)!);
        Assert.Equal(3, meleeFile.Nodes.OfType<Slot>().Count());
        Slot weapon = meleeFile.Nodes.OfType<Slot>().Single(slot => slot.Name == "weapon_1");
        Assert.Contains(
            weapon.Entries.OfType<Choice>(),
            choice => choice.Model is not null && choice.Model.Contains("spear", StringComparison.OrdinalIgnoreCase));
    }

    private static ThreeKingdomsVariantMeshDefinitionFile ReadFile(FileSystemEntry entry)
    {
        using Stream stream = entry.Open();
        return ThreeKingdomsVariantMeshDefinitionFile.Read(stream, entry.FilePath);
    }

    private static IEnumerable<Reference> AllReferences(ThreeKingdomsVariantMeshDefinitionFile file)
    {
        return ReferencesIn(file.Nodes);
    }

    private static IEnumerable<Reference> ReferencesIn(IEnumerable<Node> nodes)
    {
        foreach (Node node in nodes)
        {
            if (node is not Slot slot)
            {
                continue;
            }

            foreach (var entry in slot.Entries)
            {
                if (entry is Reference reference)
                {
                    yield return reference;
                }
                else if (entry is Choice choice)
                {
                    foreach (Reference nested in ReferencesIn(choice.Nodes))
                    {
                        yield return nested;
                    }
                }
            }
        }
    }

    private sealed class Census
    {
        public int Roots { get; private set; }
        public int Slots { get; private set; }
        public int Choices { get; private set; }
        public int EmptyChoices { get; private set; }
        public int References { get; private set; }
        public int MetadataCount { get; private set; }
        public int Tints { get; private set; }
        public int Mask0 { get; private set; }
        public int Mask1 { get; private set; }
        public int Mask2 { get; private set; }
        public int FilesWithDuplicateSlotNames { get; private set; }
        public int MixedSlots { get; private set; }

        public void Add(ThreeKingdomsVariantMeshDefinitionFile file)
        {
            Roots++;
            bool duplicate = false;
            Walk(file.Nodes, ref duplicate);
            if (duplicate)
            {
                FilesWithDuplicateSlotNames++;
            }
        }

        private void Walk(IReadOnlyList<Node> nodes, ref bool duplicate)
        {
            var names = nodes.OfType<Slot>().Select(slot => slot.Name).ToList();
            if (names.Count != names.Distinct().Count())
            {
                duplicate = true;
            }

            foreach (Node node in nodes)
            {
                switch (node)
                {
                    case Slot slot:
                        Slots++;
                        if (slot.Entries.OfType<Choice>().Any() && slot.Entries.OfType<Reference>().Any())
                        {
                            MixedSlots++;
                        }

                        foreach (var entry in slot.Entries)
                        {
                            switch (entry)
                            {
                                case Choice choice:
                                    Choices++;
                                    if (choice.Model is null && choice.Nodes.Count == 0)
                                    {
                                        EmptyChoices++;
                                    }

                                    if (choice.Mask0 is not null)
                                    {
                                        Mask0++;
                                    }

                                    if (choice.Mask1 is not null)
                                    {
                                        Mask1++;
                                    }

                                    if (choice.Mask2 is not null)
                                    {
                                        Mask2++;
                                    }

                                    Walk(choice.Nodes, ref duplicate);
                                    break;
                                case Reference:
                                    References++;
                                    break;
                            }
                        }

                        break;
                    case Metadata:
                        MetadataCount++;
                        break;
                    case Tint:
                        Tints++;
                        break;
                }
            }
        }
    }
}
