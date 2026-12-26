#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsVariantSelectorTests
{
    private const string RootPath = @"variantmeshes\selector\root.variantmeshdefinition";
    private const string ChildPath = @"variantmeshes\selector\child.variantmeshdefinition";
    private const string UnitKey = "unit_selector_test";
    private const int Seed = 7;
    private const int Soldiers = 32;

    [Fact]
    public void SameSeedUnitAndSoldierGiveIdenticalSelection()
    {
        var fs = Files(RootPath, Vmd(Slot("body", Choice("a.wsmodel") + Choice("b.wsmodel") + Choice("c.wsmodel") + Choice("d.wsmodel"))),
            "a.wsmodel", "b.wsmodel", "c.wsmodel", "d.wsmodel");

        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var first = Select(fs, soldier: soldier);
            var second = Select(fs, soldier: soldier);
            Assert.Equal(first.Parts, second.Parts);
        }
    }

    [Fact]
    public void SoldiersReceiveDistinctVariationsOfOneSlot()
    {
        var fs = Files(RootPath, Vmd(Slot("body", Choice("a.wsmodel") + Choice("b.wsmodel") + Choice("c.wsmodel") + Choice("d.wsmodel"))),
            "a.wsmodel", "b.wsmodel", "c.wsmodel", "d.wsmodel");

        var models = Enumerable.Range(0, Soldiers)
            .Select(soldier => Assert.Single(Select(fs, soldier: soldier).Parts).ModelPath)
            .Distinct()
            .ToList();

        Assert.True(models.Count >= 3, $"expected at least 3 distinct models over {Soldiers} soldiers, found {models.Count}");
    }

    [Fact]
    public void SlotPicksDoNotChangeWhenUnrelatedSlotsChange()
    {
        var alpha = Slot("alpha", Choice("a1.wsmodel") + Choice("a2.wsmodel") + Choice("a3.wsmodel") + Choice("a4.wsmodel"));
        var files = new[] { "a1.wsmodel", "a2.wsmodel", "a3.wsmodel", "a4.wsmodel", "b1.wsmodel", "b2.wsmodel", "b3.wsmodel", "b4.wsmodel", "b5.wsmodel" };

        var alone = Files(RootPath, Vmd(alpha), files);
        var withBeta3 = Files(RootPath, Vmd(Slot("beta", Choice("b1.wsmodel") + Choice("b2.wsmodel") + Choice("b3.wsmodel")) + alpha), files);
        var withBeta5 = Files(RootPath, Vmd(Slot("beta", Choice("b1.wsmodel") + Choice("b2.wsmodel") + Choice("b3.wsmodel") + Choice("b4.wsmodel") + Choice("b5.wsmodel")) + alpha), files);

        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var expected = AlphaModels(Select(alone, soldier: soldier));
            Assert.Equal(expected, AlphaModels(Select(withBeta3, soldier: soldier)));
            Assert.Equal(expected, AlphaModels(Select(withBeta5, soldier: soldier)));
        }

        static List<string> AlphaModels(ThreeKingdomsVariantSelector.Selection selection) =>
            selection.Parts.Where(part => part.SlotIdentity == "alpha#1").Select(part => part.ModelPath).ToList();
    }

    [Fact]
    public void RecursesThroughReferencesAndNestedChoicesWithSlotContextAndAttachPoints()
    {
        var root = Vmd(
            Slot("body", Ref("VariantMeshes\\Selector\\Child.VariantMeshDefinition"), attach: "spine") +
            Slot("weapon", "<VARIANT_MESH>" + Slot("tip", Choice("tip.wsmodel")) + "</VARIANT_MESH>", attach: "hand"));
        var child = Vmd(
            Slot("inner", "<VARIANT_MESH model=\"inner.wsmodel\">" + Slot("deep", Choice("deep.wsmodel"), attach: "own") + "</VARIANT_MESH>"));
        var fs = Files(RootPath, root, "inner.wsmodel", "deep.wsmodel", "tip.wsmodel")
            .Add(ChildPath, child);

        var selection = Select(fs);

        Assert.Equal(
            new[]
            {
                new ThreeKingdomsVariantSelector.Part(
                    "inner.wsmodel",
                    ChildPath,
                    "body#1 > ref(variantmeshes/selector/child.variantmeshdefinition) > inner#1",
                    "spine"),
                new ThreeKingdomsVariantSelector.Part(
                    "deep.wsmodel",
                    ChildPath,
                    "body#1 > ref(variantmeshes/selector/child.variantmeshdefinition) > inner#1 > entry 1 > deep#1",
                    "own"),
                new ThreeKingdomsVariantSelector.Part("tip.wsmodel", RootPath, "weapon#1 > entry 1 > tip#1", "hand"),
            },
            selection.Parts);
        Assert.Empty(selection.Diagnostics);
    }

    [Fact]
    public void DuplicateSlotNamesGetOrdinalIdentitiesAndPickIndependently()
    {
        var models = new[] { "m1.wsmodel", "m2.wsmodel", "m3.wsmodel", "m4.wsmodel" };
        var choices = Choice(models[0]) + Choice(models[1]) + Choice(models[2]) + Choice(models[3]);
        var fs = Files(RootPath, Vmd(Slot("body", choices) + Slot("body", choices)), models);

        var pairs = new HashSet<(string, string)>();
        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var selection = Select(fs, soldier: soldier);
            var first = Assert.Single(selection.Parts, part => part.SlotIdentity == "body#1");
            var second = Assert.Single(selection.Parts, part => part.SlotIdentity == "body#2");
            pairs.Add((first.ModelPath, second.ModelPath));
        }

        Assert.True(pairs.Count >= 4, $"duplicate slots should pick independently; found {pairs.Count} distinct pairs");
    }

    [Fact]
    public void EmptySlotsAndModelLessChoicesProduceNoPartsWithoutError()
    {
        var fs = Files(
            RootPath,
            Vmd("<SLOT name=\"nothing\" />" + Slot("maybe", "<VARIANT_MESH />" + Choice("maybe.wsmodel"))),
            "maybe.wsmodel");

        var counts = new HashSet<int>();
        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var selection = Select(fs, soldier: soldier);
            Assert.All(selection.Parts, part => Assert.Equal("maybe#1", part.SlotIdentity));
            counts.Add(selection.Parts.Count);
        }

        Assert.Equal(new[] { 0, 1 }, counts.OrderBy(count => count));
    }

    [Fact]
    public void ReportsTintAndMetadataAsDiagnosticsWithoutApplyingThem()
    {
        var fs = Files(
            RootPath,
            Vmd("<META_DATA>equipment</META_DATA>" +
                Slot("body", "<VARIANT_MESH model=\"m.wsmodel\"><TINT red=\"1\" green=\"0\" blue=\"0\" random_range=\"0\" /></VARIANT_MESH>")),
            "m.wsmodel");

        var selection = Select(fs);

        Assert.Equal(
            new[] { new ThreeKingdomsVariantSelector.Part("m.wsmodel", RootPath, "body#1", null) },
            selection.Parts);
        Assert.Equal(
            new[]
            {
                new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "root", "META_DATA is not interpreted."),
                new ThreeKingdomsVariantSelector.Diagnostic(
                    RootPath,
                    "body#1 > entry 1",
                    "TINT (red 1, green 0, blue 0, random_range 0) is not applied."),
            },
            selection.Diagnostics);
    }

    [Fact]
    public void MissingSelectedModelNamesFileAndSlot()
    {
        var fs = Files(RootPath, Vmd(Slot("body", Choice("VariantMeshes/Selector/missing.wsmodel"))));

        var exception = Assert.Throws<InvalidDataException>(() => Select(fs));

        Assert.Equal(
            $"'{RootPath}' slot 'body#1': selected model 'VariantMeshes/Selector/missing.wsmodel' is not in the packs.",
            exception.Message);
    }

    [Fact]
    public void MissingSelectedReferenceNamesSourceAndSlot()
    {
        var fs = Files(RootPath, Vmd(Slot("body", Ref("VariantMeshes\\Selector\\missing.VariantMeshDefinition"))));

        var exception = Assert.Throws<InvalidDataException>(() => Select(fs));

        Assert.Equal(
            $"'{RootPath}' slot 'body#1': referenced definition 'VariantMeshes/Selector/missing.VariantMeshDefinition' is not in the packs.",
            exception.Message);
    }

    [Fact]
    public void ReferenceCycleReportsPathAndSlotAcrossCaseAndSeparators()
    {
        var fs = Files(
            RootPath,
            Vmd(Slot("loop", Ref("VariantMeshes\\Selector\\Child.VariantMeshDefinition"))))
            .Add(
                ChildPath,
                Vmd(Slot("back", Ref("VARIANTMESHES/SELECTOR/ROOT.variantmeshdefinition"))));

        var exception = Assert.Throws<InvalidDataException>(() => Select(fs));

        Assert.Equal(
            $"'{ChildPath}' slot 'loop#1 > ref(variantmeshes/selector/child.variantmeshdefinition) > back#1': " +
            $"reference cycle {RootPath} -> VariantMeshes/Selector/Child.VariantMeshDefinition -> VARIANTMESHES/SELECTOR/ROOT.variantmeshdefinition.",
            exception.Message);
    }

    [Fact]
    public void SharedReferenceUsedByTwoSlotsIsNotACycle()
    {
        var fs = Files(
            RootPath,
            Vmd(
                Slot("left", Ref("VariantMeshes\\Selector\\Child.VariantMeshDefinition")) +
                Slot("right", Ref("VariantMeshes\\Selector\\Child.VariantMeshDefinition"))))
            .Add(ChildPath, Vmd(Slot("shared", Choice("shared.wsmodel"))))
            .Add("shared.wsmodel", string.Empty);

        var selection = Select(fs);

        Assert.Equal(
            new[]
            {
                "left#1 > ref(variantmeshes/selector/child.variantmeshdefinition) > shared#1",
                "right#1 > ref(variantmeshes/selector/child.variantmeshdefinition) > shared#1",
            },
            selection.Parts.Select(part => part.SlotIdentity));
    }

    [Fact]
    public void ReportsRootAndReferencedRootMasksWithRawValues()
    {
        var root = "<VARIANT_MESH mask0=\"1\" mask2=\"z\">" +
            Slot("body", Ref("VariantMeshes\\Selector\\Child.VariantMeshDefinition"), attach: "spine") +
            "</VARIANT_MESH>";
        var child = "<VARIANT_MESH mask1=\"2\">" + Slot("inner", Choice("inner.wsmodel")) + "</VARIANT_MESH>";
        var fs = Files(RootPath, root, "inner.wsmodel").Add(ChildPath, child);

        var selection = Select(fs);

        Assert.Single(selection.Parts);
        Assert.Equal(
            new[]
            {
                new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "root", "mask0='1' is not interpreted."),
                new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "root", "mask2='z' is not interpreted."),
                new ThreeKingdomsVariantSelector.Diagnostic(
                    ChildPath,
                    "body#1 > ref(variantmeshes/selector/child.variantmeshdefinition)",
                    "mask1='2' is not interpreted."),
            },
            selection.Diagnostics);
    }

    [Fact]
    public void ReportsSelectedChoiceMasksAtTheirEntryLocationIncludingNested()
    {
        var body = "<VARIANT_MESH model=\"m.wsmodel\" mask0=\"3\" mask1=\"0.5\">" +
            Slot("inner", "<VARIANT_MESH model=\"n.wsmodel\" mask2=\"x\" />") +
            "</VARIANT_MESH>";
        var fs = Files(RootPath, Vmd(Slot("body", body)), "m.wsmodel", "n.wsmodel");

        var selection = Select(fs);

        Assert.Equal(
            new[]
            {
                new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "body#1 > entry 1", "mask0='3' is not interpreted."),
                new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "body#1 > entry 1", "mask1='0.5' is not interpreted."),
                new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "body#1 > entry 1 > inner#1 > entry 1", "mask2='x' is not interpreted."),
            },
            selection.Diagnostics);
    }

    [Fact]
    public void MasksOfUnselectedChoicesAreNotReported()
    {
        var body = Slot(
            "body",
            "<VARIANT_MESH model=\"a.wsmodel\" mask0=\"A\" />" +
            "<VARIANT_MESH model=\"b.wsmodel\" mask0=\"B\" />");
        var fs = Files(RootPath, Vmd(body), "a.wsmodel", "b.wsmodel");

        var selectedModels = new HashSet<string>();
        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var selection = Select(fs, soldier: soldier);
            var part = Assert.Single(selection.Parts);
            var diagnostic = Assert.Single(selection.Diagnostics);
            selectedModels.Add(part.ModelPath);

            if (part.ModelPath == "a.wsmodel")
            {
                Assert.Equal(
                    new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "body#1 > entry 1", "mask0='A' is not interpreted."),
                    diagnostic);
            }
            else
            {
                Assert.Equal(
                    new ThreeKingdomsVariantSelector.Diagnostic(RootPath, "body#1 > entry 2", "mask0='B' is not interpreted."),
                    diagnostic);
            }
        }

        Assert.Equal(2, selectedModels.Count);
    }

    private static ThreeKingdomsVariantSelector.Selection Select(SelectorMemoryFileSystem fileSystem, string root = RootPath, int soldier = 0)
    {
        return ThreeKingdomsVariantSelector.Select(fileSystem, root, UnitKey, Seed, soldier);
    }

    private static string Vmd(string content) => $"<VARIANT_MESH>{content}</VARIANT_MESH>";

    private static string Slot(string name, string content, string? attach = null)
    {
        var attribute = attach is null ? string.Empty : $" attach_point=\"{attach}\"";
        return $"<SLOT name=\"{name}\"{attribute}>{content}</SLOT>";
    }

    private static string Choice(string model) => $"<VARIANT_MESH model=\"{model}\" />";

    private static string Ref(string definition) => $"<VARIANT_MESH_REFERENCE definition=\"{definition}\" />";

    private static SelectorMemoryFileSystem Files(string path, string xml, params string[] models)
    {
        var fs = new SelectorMemoryFileSystem().Add(path, xml);
        foreach (var model in models)
        {
            fs.Add(model, string.Empty);
        }

        return fs;
    }

    /// <summary>In-memory file system with case-insensitive paths and either separator.</summary>
    private sealed class SelectorMemoryFileSystem : FileSystem
    {
        private readonly Dictionary<string, (string Path, byte[] Bytes)> _files = new(StringComparer.Ordinal);

        public SelectorMemoryFileSystem Add(string path, string contents)
        {
            _files[Key(path)] = (path, Encoding.UTF8.GetBytes(contents));
            return this;
        }

        public override FileSystemEntry? GetFile(string filePath)
        {
            return _files.TryGetValue(Key(filePath), out var file)
                ? new FileSystemEntry(this, file.Path, (uint)file.Bytes.Length, () => new MemoryStream(file.Bytes))
                : null;
        }

        public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
            string directoryPath,
            string searchPattern = "*",
            SearchOption searchOption = SearchOption.TopDirectoryOnly)
        {
            throw new NotSupportedException();
        }

        private static string Key(string path) => path.Replace('\\', '/').ToLowerInvariant();
    }
}
