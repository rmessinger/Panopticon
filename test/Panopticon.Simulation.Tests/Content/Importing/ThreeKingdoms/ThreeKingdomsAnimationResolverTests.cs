#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Install-free resolver tests over synthetic table and fragment JSON in a <see cref="MemoryFileSystem"/>: override
/// order, recursive tables, chain diagnostics, skeleton agreement, unavailable slots, clip references, and seeded picks.
/// </summary>
public sealed class ThreeKingdomsAnimationResolverTests
{
    private const string TableDirectory = "animations/database/battle/tables/";
    private const string FragmentDirectory = "animations/database/battle/fragments/";
    private const string Skeleton = "male01";
    private const string UnitKey = "Inf_Unit";

    [Fact]
    public void LaterFragmentReplacesTheWholeSlotDefinitionIncludingConfigAndEntries()
    {
        var files = new MemoryFileSystem();
        AddFragment(files, "base", Slot("CHARGE", blend: 0.5, weight: 1.0, disable: false, ignore: false,
            Entry(0, "animations/a.anim"), Entry(1, "animations/b.anim")));
        AddFragment(files, "over", Slot("CHARGE", blend: 0.9, weight: 2.0, disable: false, ignore: false,
            Entry(0, "animations/c.anim")));
        AddTable(files, "root", Fragment("base"), Fragment("over"));
        AddTable(files, "reversed", Fragment("over"), Fragment("base"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var result = resolver.ResolveSlot("root", "CHARGE");

        Assert.True(result.IsResolved);
        Assert.Equal("over", result.Slot!.WinningFragment);
        Assert.Equal(0.9, result.Slot.Config.BlendInTime);
        Assert.Equal(2.0, result.Slot.Config.SelectionWeight);
        Assert.Equal(new[] { "animations/c.anim" }, result.Slot.Variants.Select(v => v.Animation));

        var reversed = resolver.ResolveSlot("reversed", "CHARGE");
        Assert.Equal("base", reversed.Slot!.WinningFragment);
        Assert.Equal(0.5, reversed.Slot.Config.BlendInTime);
        Assert.Equal(new[] { "animations/a.anim", "animations/b.anim" }, reversed.Slot.Variants.Select(v => v.Animation));
    }

    [Fact]
    public void EmptyDisabledAndZeroWeightWinnersAreUnavailableWithoutFallback()
    {
        var files = new MemoryFileSystem();
        AddFragment(files, "base", Slot("STAND", blend: 0.1, weight: 1.0, disable: false, ignore: false, Entry(0, "animations/base.anim")));
        AddFragment(files, "empty", Slot("STAND", blend: 0.1, weight: 1.0, disable: false, ignore: false));
        AddFragment(files, "disabled", Slot("STAND", blend: 0.1, weight: 1.0, disable: true, ignore: false, Entry(0, "animations/base.anim")));
        AddFragment(files, "zero", Slot("STAND", blend: 0.1, weight: 0.0, disable: false, ignore: false, Entry(0, "animations/base.anim")));
        AddTable(files, "t_empty", Fragment("base"), Fragment("empty"));
        AddTable(files, "t_disabled", Fragment("base"), Fragment("disabled"));
        AddTable(files, "t_zero", Fragment("base"), Fragment("zero"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        AssertUnavailable(resolver.ResolveSlot("t_empty", "STAND"), ThreeKingdomsAnimationResolver.EmptySlotReason);
        AssertUnavailable(resolver.ResolveSlot("t_disabled", "STAND"), ThreeKingdomsAnimationResolver.DisabledSlotReason);
        AssertUnavailable(resolver.ResolveSlot("t_zero", "STAND"), ThreeKingdomsAnimationResolver.ZeroWeightSlotReason);
    }

    [Fact]
    public void IgnoreIsExposedAndDoesNotSuppressTheSlot()
    {
        var files = new MemoryFileSystem();
        AddFragment(files, "ign", Slot("IDLE", blend: 0.2, weight: 1.0, disable: false, ignore: true, Entry(0, "animations/idle.anim")));
        AddTable(files, "root", Fragment("ign"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var result = resolver.ResolveSlot("root", "IDLE");

        Assert.True(result.IsResolved);
        Assert.True(result.Slot!.Config.Ignore);
        Assert.False(result.Slot.Config.Disable);
        Assert.Single(result.Slot.Variants);
    }

    [Fact]
    public void NestedTablesExpandInDocumentOrderIncludingExportFalse()
    {
        var files = new MemoryFileSystem();
        foreach (var name in new[] { "base", "mid", "deep", "late" })
        {
            AddFragment(files, name, Slot("S1", blend: 0.1, weight: 1.0, disable: false, ignore: false, Entry(0, $"animations/{name}.anim")));
        }

        AddTable(files, "root", Fragment("base", export: true), Table("child", export: false), Fragment("late", export: true));
        AddTable(files, "child", Fragment("mid", export: true), Table("leaf", export: true));
        AddTable(files, "leaf", Fragment("deep", export: false));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var chain = resolver.ExpandChain("root");

        Assert.Equal(new[] { "base", "mid", "deep", "late" }, chain.Select(c => c.FragmentName));
        Assert.Equal("leaf", chain[2].OwningTable);
        Assert.Equal(0, chain[2].EntryIndex);
        Assert.Equal(new[] { "root", "child", "leaf" }, chain[2].Chain);
        Assert.Equal("late", resolver.ResolveSlot("root", "S1").Slot!.WinningFragment);
    }

    [Fact]
    public void MissingNestedTableNamesOwnerEntryAndChain()
    {
        var files = new MemoryFileSystem();
        AddTable(files, "root", Fragment("base"), Table("ghost"));
        AddFragment(files, "base", Slot("S1", blend: 0.1, weight: 1.0, disable: false, ignore: false, Entry(0, "animations/a.anim")));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var error = Assert.Throws<InvalidDataException>(() => resolver.ExpandChain("root"));

        Assert.Contains("'ghost'", error.Message);
        Assert.Contains("table 'root' entry 1", error.Message);
        Assert.Contains("root -> ghost", error.Message);
    }

    [Fact]
    public void MissingFragmentNamesOwnerEntryKindValueAndChain()
    {
        var files = new MemoryFileSystem();
        AddTable(files, "root", Table("mid"));
        AddTable(files, "mid", Fragment("nope"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var error = Assert.Throws<InvalidDataException>(() => resolver.ResolveSlot("root", "S1"));

        Assert.Contains("'nope'", error.Message);
        Assert.Contains("table 'mid' entry 0", error.Message);
        Assert.Contains("(Fragment 'nope')", error.Message);
        Assert.Contains("root -> mid", error.Message);
    }

    [Fact]
    public void TableCycleIsDetectedWithItsChain()
    {
        var files = new MemoryFileSystem();
        AddTable(files, "a", Table("b"));
        AddTable(files, "b", Table("a"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var error = Assert.Throws<InvalidDataException>(() => resolver.ExpandChain("a"));

        Assert.Contains("cycle", error.Message);
        Assert.Contains("a -> b -> a", error.Message);
    }

    [Fact]
    public void MissingRootTableThrowsWithItsPath()
    {
        var resolver = new ThreeKingdomsAnimationResolver(new MemoryFileSystem());

        var error = Assert.Throws<InvalidDataException>(() => resolver.ResolveSlot("no_such_table", "S1"));

        Assert.Contains("no_such_table", error.Message);
        Assert.Contains(TableDirectory + "no_such_table.txt", error.Message);
    }

    [Fact]
    public void MalformedJsonThrowsWithItsPath()
    {
        var files = new MemoryFileSystem();
        files.AddFile(TableDirectory + "broken.txt", "{ not json");
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var error = Assert.Throws<InvalidDataException>(() => resolver.LoadTable("broken"));

        Assert.Contains(TableDirectory + "broken.txt", error.Message);
    }

    [Fact]
    public void SkeletonMismatchBetweenTableAndDefiningFragmentThrows()
    {
        var files = new MemoryFileSystem();
        AddFragment(files, "horse_frag", Slot("S1", blend: 0.1, weight: 1.0, disable: false, ignore: false, Entry(0, "animations/a.anim")), skeleton: "horse01");
        AddTable(files, "root", Fragment("horse_frag"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var error = Assert.Throws<InvalidDataException>(() => resolver.ResolveSlot("root", "S1"));

        Assert.Contains("Skeleton mismatch", error.Message);
        Assert.Contains("horse01", error.Message);
    }

    [Fact]
    public void UnknownSlotGivesAStableReason()
    {
        var files = new MemoryFileSystem();
        AddFragment(files, "base", Slot("STAND", blend: 0.1, weight: 1.0, disable: false, ignore: false, Entry(0, "animations/a.anim")));
        AddTable(files, "root", Fragment("base"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        AssertUnavailable(resolver.ResolveSlot("root", "NO_SUCH_SLOT"), ThreeKingdomsAnimationResolver.UnknownSlotReason);
    }

    [Fact]
    public void MissingWinningClipIsReportedWithTableFragmentSlotKeyAndPath()
    {
        var files = new MemoryFileSystem();
        files.AddFile("animations/present.anim", new byte[] { 1 });
        AddFragment(files, "f", Slot("CHARGE", blend: 0.1, weight: 1.0, disable: false, ignore: false,
            Entry(0, "animations/present.anim"), Entry(1, "animations/absent.anim")));
        AddTable(files, "root", Fragment("f"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var result = resolver.ResolveSlot("root", "CHARGE");

        var missing = Assert.Single(result.Slot!.MissingClipReferences);
        Assert.Equal("root", missing.TableName);
        Assert.Equal("f", missing.FragmentName);
        Assert.Equal("CHARGE", missing.Slot);
        Assert.Equal("#1", missing.EntryKey);
        Assert.Equal("animations/absent.anim", missing.Path);
    }

    [Fact]
    public void MissingMetadataIsNotReportedAsAClipFailure()
    {
        var files = new MemoryFileSystem();
        files.AddFile("animations/present.anim", new byte[] { 1 });
        AddFragment(files, "f", Slot("CHARGE", blend: 0.1, weight: 1.0, disable: false, ignore: false, Entry(0, "animations/present.anim")));
        AddTable(files, "root", Fragment("f"));
        var resolver = new ThreeKingdomsAnimationResolver(files);

        var result = resolver.ResolveSlot("root", "CHARGE");

        Assert.Empty(result.Slot!.MissingClipReferences);
    }

    [Fact]
    public void TableAndFragmentCachesAreCaseInsensitive()
    {
        var inner = new MemoryFileSystem();
        AddTable(inner, "Child", Fragment("base"));
        AddFragment(inner, "base", Slot("S1", blend: 0.1, weight: 1.0, disable: false, ignore: false, Entry(0, "animations/a.anim")));
        var counting = new CountingFileSystem(inner);
        var resolver = new ThreeKingdomsAnimationResolver(counting);

        var first = resolver.LoadTable("Child");
        var second = resolver.LoadTable("child");

        Assert.Same(first, second);
        Assert.Equal(1, counting.TableLookups("Child"));
        Assert.Equal(0, counting.TableLookups("child"));
    }

    [Fact]
    public void FixedSeedPickMatchesIndependentlyComputedVariant()
    {
        // Expected values from an independent FNV-1a + seeded System.Random reference (not SelectionHash):
        // seed 7, unit "Inf_Unit", role "anim:CHARGE", five uniform variants.
        // soldier 0: hash 0x6E801409, NextDouble 0.8177734742955182 -> index 4.
        // soldier 3: hash 0x6B800F50, NextDouble 0.18551177633251612 -> index 0.
        var slot = FiveUniformSlot("CHARGE");

        Assert.Equal("animations/charge_4.anim", ThreeKingdomsAnimationResolver.PickVariant(slot, 7, UnitKey, 0).Animation);
        Assert.Equal("animations/charge_0.anim", ThreeKingdomsAnimationResolver.PickVariant(slot, 7, UnitKey, 3).Animation);
    }

    [Fact]
    public void PickIsStableAcrossRepeatedCalls()
    {
        var slot = FiveUniformSlot("CHARGE");

        for (var soldier = 0; soldier < 50; soldier++)
        {
            var first = ThreeKingdomsAnimationResolver.PickVariant(slot, 7, UnitKey, soldier);
            var second = ThreeKingdomsAnimationResolver.PickVariant(slot, 7, UnitKey, soldier);
            Assert.Equal(first.Key, second.Key);
        }
    }

    [Fact]
    public void MultiVariantPickIsRoughlyUniform()
    {
        var slot = FiveUniformSlot("CHARGE");
        var counts = new int[5];
        for (var soldier = 0; soldier < 200; soldier++)
        {
            counts[ThreeKingdomsAnimationResolver.PickVariant(slot, 7, UnitKey, soldier).Key]++;
        }

        foreach (var count in counts)
        {
            Assert.InRange(count / 200.0, 0.10, 0.30);
        }
    }

    [Fact]
    public void PickRejectsZeroWeightDisabledAndEmptySlots()
    {
        var variants = FiveUniformSlot("CHARGE").Variants;
        var zero = Available(variants, weight: 0.0, disable: false);
        var disabled = Available(variants, weight: 1.0, disable: true);
        var empty = Available(Array.Empty<ThreeKingdomsAnimationFragment.Variant>(), weight: 1.0, disable: false);

        Assert.Throws<InvalidOperationException>(() => ThreeKingdomsAnimationResolver.PickVariant(zero, 7, UnitKey, 0));
        Assert.Throws<InvalidOperationException>(() => ThreeKingdomsAnimationResolver.PickVariant(disabled, 7, UnitKey, 0));
        Assert.Throws<InvalidOperationException>(() => ThreeKingdomsAnimationResolver.PickVariant(empty, 7, UnitKey, 0));
    }

    private static ThreeKingdomsResolvedAnimationSlot FiveUniformSlot(string slot)
    {
        var variants = Enumerable.Range(0, 5)
            .Select(i => new ThreeKingdomsAnimationFragment.Variant(i, $"animations/charge_{i}.anim", new[] { "m", "n" }))
            .ToList();
        return Available(variants, weight: 1.0, disable: false, slot: slot);
    }

    private static ThreeKingdomsResolvedAnimationSlot Available(
        IReadOnlyList<ThreeKingdomsAnimationFragment.Variant> variants,
        double weight,
        bool disable,
        string slot = "CHARGE")
    {
        var config = new ThreeKingdomsAnimationFragment.SlotConfig(0.1, string.Empty, disable, 0, false, weight, false);
        return new ThreeKingdomsResolvedAnimationSlot("root", Skeleton, slot, "f", config, variants, Array.Empty<ThreeKingdomsMissingClipReference>());
    }

    private static void AssertUnavailable(ThreeKingdomsAnimationSlotResult result, string reason)
    {
        Assert.False(result.IsResolved);
        Assert.Null(result.Slot);
        Assert.Equal(reason, result.Reason);
    }

    private static void AddTable(MemoryFileSystem files, string name, params string[] entries)
    {
        files.AddFile(TableDirectory + name + ".txt", TableJson(name, entries));
    }

    private static void AddFragment(MemoryFileSystem files, string name, string slotJson, string skeleton = Skeleton)
    {
        files.AddFile(FragmentDirectory + name + ".txt", FragmentJson(name, skeleton, slotJson));
    }

    private static string TableJson(string name, string[] entries)
    {
        return "{\"Version\":2,\"Properties\":{" +
            $"\"TableName\":\"{name}\",\"SkeletonName\":\"{Skeleton}\",\"MountTableName\":\"\",\"UnMountTableName\":\"\"," +
            "\"SlotTemplateName\":\"\",\"IsComplete\":true,\"IsNewCavalryTech\":false,\"IsSimpleFlight\":false,\"Tags\":[]}," +
            "\"Entries\":[" + string.Join(",", entries) + "]}";
    }

    private static string FragmentJson(string name, string skeleton, string slotJson)
    {
        return "{\"Version\":1,\"Properties\":{" +
            $"\"Combined\":false,\"FragmentName\":\"{name}\",\"SkeletonName\":\"{skeleton}\"}}," +
            "\"SlotData\":{" + slotJson + "}}";
    }

    private static string Fragment(string value, bool export = true)
    {
        return $"{{\"Export\":{Bool(export)},\"Type\":\"Fragment\",\"Value\":\"{value}\"}}";
    }

    private static string Table(string value, bool export = true)
    {
        return $"{{\"Export\":{Bool(export)},\"Type\":\"Table\",\"Value\":\"{value}\"}}";
    }

    private static string Entry(int key, string animation)
    {
        return $"\"#{key}\":{{\"animation\":\"{animation}\",\"metadata\":[\"meta/a.bin\",\"meta/b.bin\"]}}";
    }

    private static string Slot(
        string name,
        double blend,
        double weight,
        bool disable,
        bool ignore,
        params string[] entries)
    {
        var config = "{\"BlendInTime\":" + Number(blend) + ",\"Comment\":\"\",\"Disable\":" + Bool(disable) +
            ",\"EquipmentDisplay\":0,\"Ignore\":" + Bool(ignore) + ",\"SelectionWeight\":" + Number(weight) +
            ",\"SingleFrameVariant\":false}";
        return $"\"{name}\":{{\"Config\":{config},\"Entries\":{{" + string.Join(",", entries) + "}}";
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string Number(double value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Counts table lookups by path so a cache hit is visible as a missing lookup.</summary>
    private sealed class CountingFileSystem : FileSystem
    {
        private readonly FileSystem _inner;
        private readonly Dictionary<string, int> _tableLookups = new(StringComparer.Ordinal);

        public CountingFileSystem(FileSystem inner)
        {
            _inner = inner;
        }

        public int TableLookups(string name)
        {
            return _tableLookups.GetValueOrDefault(TableDirectory + name + ".txt");
        }

        public override FileSystemEntry? GetFile(string filePath)
        {
            _tableLookups[filePath] = _tableLookups.GetValueOrDefault(filePath) + 1;
            return _inner.GetFile(filePath);
        }

        public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
            string directoryPath,
            string searchPattern = "*",
            SearchOption searchOption = SearchOption.TopDirectoryOnly)
        {
            return _inner.GetFilesInDirectory(directoryPath, searchPattern, searchOption);
        }
    }
}
