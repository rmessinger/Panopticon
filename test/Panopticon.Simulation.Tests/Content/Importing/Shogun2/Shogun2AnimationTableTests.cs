using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Installed-pack checks for the animation text tables and the resolver. Requires SHOGUN2_PATH. The expected counts are
/// the measured census of the installed <c>data.pack</c> (291 text files, 4,810 fragment clip references, 340 unit rows).
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2AnimationTableTests
{
    private const string InfantryUnit = "Inf_Spear_Yari_Ashigaru";
    private const string CavalryUnit = "Cav_Spear_Yari_Cavalry";
    private const string PikeTable = "shogun_man_yari_pike";
    private const string PikeCombatFragment = "shogun_man_yari_pike_combat_fragment";
    private const int ExpectedTextFiles = 291;
    private const int ExpectedTableFiles = 2;
    private const int ExpectedFragmentFiles = 62;
    private const int ExpectedMatchedCombatFiles = 28;
    private const int ExpectedMarkerFiles = 199;
    private const int ExpectedClipReferences = 4810;
    private const int ExpectedUnitRows = 340;
    private const int ExpectedDistinctManTables = 21;
    private const int ExpectedNullMountRows = 244;
    private const int ExpectedKatanaMountRows = 71;
    private const int ExpectedYariMountRows = 25;
    private const int PickSoldiers = 16;
    private const int PickSeed = 1;

    private static readonly string[] ChargeVariantFiles =
    {
        "yar_charge_599cm.anim",
        "yar_charge_599cm_alt1.anim",
        "yar_charge_599cm_alt2.anim",
        "yar_charge_599cm_alt3.anim",
        "yar_charge_599cm_alt4.anim",
    };

    private readonly ITestOutputHelper _output;

    public Shogun2AnimationTableTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void EveryAnimationTextFileParsesAndEveryFragmentClipExists()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var entries = fileSystem.GetFilesInDirectory("animations", "*.txt", SearchOption.AllDirectories).ToList();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["table"] = 0,
            ["fragment"] = 0,
            ["matched_combat"] = 0,
            ["marker"] = 0,
        };
        var failures = new List<string>();
        var clipReferences = new List<(string Source, string Path)>();
        foreach (var entry in entries)
        {
            var text = ReadText(entry);
            var kind = Classify(text);
            try
            {
                switch (kind)
                {
                    case "table":
                        AnimationTableSet.Parse(text, entry.FilePath);
                        break;
                    case "matched_combat":
                        MatchedCombatFile.Parse(text, entry.FilePath);
                        break;
                    case "marker":
                        AnimationMarkerFile.Parse(text, entry.FilePath);
                        break;
                    default:
                        var fragment = FragmentFile.Parse(text, entry.FilePath);
                        clipReferences.AddRange(fragment.Slots.Values
                            .SelectMany(slot => slot.Clips)
                            .Select(clip => (entry.FilePath, clip.PackPath)));
                        break;
                }

                counts[kind]++;
            }
            catch (InvalidDataException ex)
            {
                failures.Add(ex.Message);
            }
        }

        _output.WriteLine($"Text files: {entries.Count} (table {counts["table"]}, fragment {counts["fragment"]}, matched_combat {counts["matched_combat"]}, marker {counts["marker"]}).");
        _output.WriteLine($"Parse failures: {failures.Count}.");
        foreach (var failure in failures.Take(20))
        {
            _output.WriteLine($"  FAIL {failure}");
        }

        var unresolved = clipReferences
            .Where(reference => fileSystem.GetFile(reference.Path) is null)
            .ToList();
        _output.WriteLine($"Fragment clip references: {clipReferences.Count}; unresolved: {unresolved.Count}.");
        foreach (var (source, path) in unresolved)
        {
            _output.WriteLine($"  UNRESOLVED {path} (in {source})");
        }

        Assert.Equal(ExpectedTextFiles, entries.Count);
        Assert.Empty(failures);
        Assert.Equal(ExpectedTableFiles, counts["table"]);
        Assert.Equal(ExpectedFragmentFiles, counts["fragment"]);
        Assert.Equal(ExpectedMatchedCombatFiles, counts["matched_combat"]);
        Assert.Equal(ExpectedMarkerFiles, counts["marker"]);
        Assert.Equal(ExpectedClipReferences, clipReferences.Count);
        Assert.Empty(unresolved);
    }

    [Shogun2Fact]
    public void EveryUnitAnimationTableIsDefinedInTheMainTableFile()
    {
        var resolver = Shogun2AnimationResolver.Load(Shogun2Install.CreateFileSystem());
        var rows = resolver.ReadUnitAnimationTables();

        Assert.Equal(ExpectedUnitRows, rows.Count);
        var manTables = rows.Select(row => row.ManTable).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.Ordinal).ToList();
        _output.WriteLine($"Distinct man_animations_table values: {manTables.Count}.");
        foreach (var name in manTables)
        {
            _output.WriteLine($"  man {name}: {rows.Count(row => string.Equals(row.ManTable, name, StringComparison.OrdinalIgnoreCase))} rows");
        }

        var mountTables = rows.Where(row => row.MountTable is not null).Select(row => row.MountTable!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var nullMounts = rows.Count(row => row.MountTable is null);
        _output.WriteLine($"mount_animations_table: null {nullMounts}, katana {rows.Count(row => row.MountTable == "shogun_mount_horse_katana")}, yari {rows.Count(row => row.MountTable == "shogun_mount_horse_yari")}.");

        Assert.Equal(ExpectedDistinctManTables, manTables.Count);
        Assert.All(manTables, name => Assert.True(resolver.Tables.Tables.ContainsKey(name), $"man table '{name}' is not in the main tables file"));
        Assert.All(mountTables, name => Assert.True(resolver.Tables.Tables.ContainsKey(name), $"mount table '{name}' is not in the main tables file"));
        Assert.Equal(ExpectedNullMountRows, nullMounts);
        Assert.Equal(ExpectedKatanaMountRows, rows.Count(row => row.MountTable == "shogun_mount_horse_katana"));
        Assert.Equal(ExpectedYariMountRows, rows.Count(row => row.MountTable == "shogun_mount_horse_yari"));
    }

    [Shogun2Fact]
    public void InfantryYariAshigaruChargeHasFiveVariantsAndPicksVaryAcrossSoldiers()
    {
        var resolver = Shogun2AnimationResolver.Load(Shogun2Install.CreateFileSystem());

        var result = resolver.Resolve(InfantryUnit, "CHARGE", Shogun2AnimationRole.Man);

        Assert.True(result.IsResolved, result.Reason);
        var slot = result.Slot!;
        Assert.Equal(PikeTable, slot.TableName);
        Assert.Equal("man_shogun", slot.SkeletonType);
        Assert.Equal(PikeCombatFragment, slot.WinningFragment);
        Assert.Equal(ChargeVariantFiles.Length, slot.Variants.Count);
        var variantFiles = slot.Variants.Select(variant => FileName(variant.PackPath)).OrderBy(name => name, StringComparer.Ordinal).ToList();
        Assert.Equal(ChargeVariantFiles.OrderBy(name => name, StringComparer.Ordinal), variantFiles);

        var chosen = new List<string>();
        for (var soldier = 0; soldier < PickSoldiers; soldier++)
        {
            var pick = Shogun2AnimationResolver.Pick(slot, PickSeed, InfantryUnit, soldier);
            chosen.Add(FileName(pick.PackPath));
        }

        _output.WriteLine($"CHARGE picks for {InfantryUnit}, seed {PickSeed}, soldiers 0..{PickSoldiers - 1}:");
        for (var soldier = 0; soldier < chosen.Count; soldier++)
        {
            _output.WriteLine($"  soldier {soldier}: {chosen[soldier]}");
        }

        Assert.True(chosen.Distinct(StringComparer.Ordinal).Count() >= 2, "Fewer than two distinct charge variants over 16 soldiers.");

        var combatGuard = resolver.Resolve(InfantryUnit, "COMBAT_GUARD_1", Shogun2AnimationRole.Man);
        Assert.True(combatGuard.IsResolved, combatGuard.Reason);
        Assert.Equal("kat_cr_combat_idle_1.anim", FileName(combatGuard.Slot!.Variants.Single().PackPath));

        var combatIdle = resolver.Resolve(InfantryUnit, "COMBAT_IDLE_1", Shogun2AnimationRole.Man);
        Assert.True(combatIdle.IsResolved, combatIdle.Reason);
        Assert.Equal("kat_cr_non_combat_idle_1.anim", FileName(combatIdle.Slot!.Variants.Single().PackPath));

        var standIdle = resolver.Resolve(InfantryUnit, "STAND_IDLE_1", Shogun2AnimationRole.Man);
        Assert.True(standIdle.IsResolved, standIdle.Reason);
        Assert.Equal("shogun_man_yari_fragment", standIdle.Slot!.WinningFragment);
        Assert.Equal("yar_s_stand_idle_1.anim", FileName(standIdle.Slot.Variants.Single().PackPath));
    }

    [Shogun2Fact]
    public void CavalryYariMountResolvesHorseIdlesAndHasNoChargeSlot()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var resolver = Shogun2AnimationResolver.Load(fileSystem);

        var stand = resolver.Resolve(CavalryUnit, "STAND_IDLE_1", Shogun2AnimationRole.Mount);
        Assert.True(stand.IsResolved, stand.Reason);
        Assert.Equal("shogun_mount_horse_yari", stand.Slot!.TableName);
        Assert.Equal("horse", stand.Slot.SkeletonType);
        var standPath = stand.Slot.Variants.Single().PackPath;
        Assert.Equal("horse_stand_idle_01.anim", FileName(standPath));
        Assert.NotNull(fileSystem.GetFile(standPath));

        var combat = resolver.Resolve(CavalryUnit, "COMBAT_IDLE_1", Shogun2AnimationRole.Mount);
        Assert.True(combat.IsResolved, combat.Reason);
        var combatPath = combat.Slot!.Variants.Single().PackPath;
        Assert.Equal("horse_combat_idle_01.anim", FileName(combatPath));
        Assert.NotNull(fileSystem.GetFile(combatPath));

        var charge = resolver.Resolve(CavalryUnit, "CHARGE", Shogun2AnimationRole.Mount);
        Assert.False(charge.IsResolved);
        Assert.Equal(Shogun2AnimationResolver.UnknownSlotReason, charge.Reason);
    }

    [Shogun2Fact]
    public void ChosenYariChargeAndHorseStandIdleImportWithEveryBoneInTheirReferenceSkeleton()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);
        var resolver = Shogun2AnimationResolver.Load(fileSystem);
        var charge = resolver.Resolve(InfantryUnit, "CHARGE", Shogun2AnimationRole.Man).Slot!;
        var chosen = Shogun2AnimationResolver.Pick(charge, PickSeed, InfantryUnit, 0);
        var horseStand = resolver.Resolve(CavalryUnit, "STAND_IDLE_1", Shogun2AnimationRole.Mount).Slot!.Variants.Single();

        var checks = new List<(string Path, string Skeleton)>
        {
            (chosen.PackPath, "man_shogun"),
            (horseStand.PackPath, "horse"),
        };
        var models = new Rmv2ModelImporter();
        foreach (var (clipPath, skeletonName) in checks)
        {
            var skeleton = models.ImportSkeleton(skeletonName, context);
            Assert.NotNull(skeleton);
            var importer = new Shogun2AnimationImporter();
            var animation = importer.ImportAnimation(clipPath, context);
            Assert.NotNull(animation);
            Assert.Empty(importer.Diagnostics.Notes);

            var clip = Shogun2AnimationImporter.TryReadClip(clipPath, context);
            Assert.NotNull(clip);
            var boneNames = skeleton!.Bones.Select(bone => bone.Name).ToHashSet(StringComparer.Ordinal);
            var targets = animation!.Channels.Select(channel => channel.Target.BoneName).Distinct(StringComparer.Ordinal).ToList();
            var missing = targets.Where(target => !boneNames.Contains(target)).ToList();

            _output.WriteLine($"{clipPath}: {targets.Count} bone targets (clip has {clip!.Bones.Count}), {missing.Count} missing from '{skeletonName}' ({boneNames.Count} bones).");
            Assert.Equal(clip.Bones.Count, targets.Count);
            Assert.Empty(missing);
        }
    }

    private static string Classify(string text)
    {
        var body = text.TrimStart('\uFEFF');
        if (Regex.IsMatch(body, @"^\s*animation_table\s", RegexOptions.Multiline))
        {
            return "table";
        }

        if (Regex.IsMatch(body, @"^\s*matched_combat\s*$", RegexOptions.Multiline))
        {
            return "matched_combat";
        }

        if (Regex.IsMatch(body, @"^\s*[SM]?Marker\s+name:", RegexOptions.Multiline))
        {
            return "marker";
        }

        return "fragment";
    }

    private static string ReadText(FileSystemEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string FileName(string packPath)
    {
        return packPath.Substring(packPath.LastIndexOf('/') + 1);
    }
}
