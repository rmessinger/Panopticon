using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Resolves every EMPIRE unit in <c>unit_stats_land</c> through <see cref="WarscapeUnitResolver"/> and
/// <see cref="EmpireEquipmentResolver"/> (seed 1, soldier 0), and counts the non-primary entries per slot: attached,
/// unresolved by item, and bone not carried by bone. Interactive: requires EMPIRE_TOTAL_WAR_PATH; skips at discovery when unset.
/// The report is written to <c>~/log/c13f/census-empire-resolved.txt</c>.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireEquipmentCensusInstalledTests
{
    private const string EquipmentPath = "unitmodels/euro_equipment.variant_weighted_mesh";
    private const int Seed = 1;
    private const int SoldierIndex = 0;
    private const int MeasuredUnits = 432;
    private const int MeasuredBound = 423;
    private const int MeasuredUnbound = 9;
    private const int MeasuredEntries = 1248;
    private const int MeasuredAttached = 1112;
    private const int MeasuredUnresolved = 10;
    private const int MeasuredNotCarried = 126;
    private const int MeasuredAmbientAttached = 1112;
    private const int MeasuredSecondaryEntries = 131;
    private const int MeasuredDefensiveEntries = 5;

    private static readonly string ReportPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "log", "c13f", "census-empire-resolved.txt");

    private readonly ITestOutputHelper _output;

    public EmpireEquipmentCensusInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void CensusOfResolvedEquipmentAcrossAllUnits()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var keys = UnitKeys(fileSystem);
        var records = ReadEquipment(fileSystem);
        var resolver = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire);

        var attachedBySlot = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var entriesBySlot = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unresolvedByItem = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var notCarriedByBone = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unbound = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var bound = 0;

        foreach (var key in keys)
        {
            try
            {
                var outcome = resolver.Resolve(key);
                if (!outcome.IsBound)
                {
                    Bump(unbound, outcome.Reason ?? "unbound");
                    continue;
                }

                bound++;
                foreach (var resolution in EmpireEquipmentResolver.Resolve(outcome.Value!, records, Seed, SoldierIndex))
                {
                    var pick = resolution.Pick;
                    Bump(entriesBySlot, pick.Slot);
                    if (pick.Attached)
                    {
                        Bump(attachedBySlot, pick.Slot);
                    }
                    else if (pick.Reason == WarscapeEquipmentRules.ItemUnresolvedReason)
                    {
                        Bump(unresolvedByItem, pick.Slot + " " + pick.Item);
                    }
                    else
                    {
                        Bump(notCarriedByBone, "bone " + pick.Bone + " (" + pick.Slot + ")");
                    }
                }
            }
            catch (InvalidDataException exception)
            {
                // The resolver throws, rather than reporting, for a unit whose data is unreadable. Counted as not bound.
                Bump(unbound, "throws: " + exception.Message);
            }
        }

        var totals = new Totals(
            Units: keys.Count,
            Bound: bound,
            Entries: entriesBySlot.Values.Sum(),
            Attached: attachedBySlot.Values.Sum(),
            Unresolved: unresolvedByItem.Values.Sum(),
            NotCarried: notCarriedByBone.Values.Sum());

        var report = Format(totals, entriesBySlot, attachedBySlot, unresolvedByItem, notCarriedByBone, unbound);
        _output.WriteLine(report);
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
        File.WriteAllText(ReportPath, report);
        Assert.True(File.Exists(ReportPath));

        // Measured on the installed EMPIRE packs (see the report file). A change here means the packs or the rules changed.
        Assert.Equal(MeasuredUnits, totals.Units);
        Assert.Equal(MeasuredBound, totals.Bound);
        Assert.Equal(MeasuredUnbound, totals.Units - totals.Bound);
        Assert.Equal(MeasuredEntries, totals.Entries);
        Assert.Equal(MeasuredAttached, totals.Attached);
        Assert.Equal(MeasuredUnresolved, totals.Unresolved);
        Assert.Equal(MeasuredNotCarried, totals.NotCarried);
        Assert.Equal(MeasuredAmbientAttached, attachedBySlot.GetValueOrDefault("ambient"));
        Assert.Equal(MeasuredSecondaryEntries, entriesBySlot.GetValueOrDefault("secondary_weapon"));
        Assert.Equal(MeasuredDefensiveEntries, entriesBySlot.GetValueOrDefault("defensive"));
    }

    private sealed record Totals(int Units, int Bound, int Entries, int Attached, int Unresolved, int NotCarried);

    private static void Bump(IDictionary<string, int> counts, string key)
    {
        counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
    }

    private static string Format(
        Totals totals,
        IReadOnlyDictionary<string, int> entries,
        IReadOnlyDictionary<string, int> attached,
        IReadOnlyDictionary<string, int> unresolved,
        IReadOnlyDictionary<string, int> notCarried,
        IReadOnlyDictionary<string, int> unbound)
    {
        var text = new StringBuilder();
        text.AppendLine("EMPIRE resolved equipment census (seed " + Seed + ", soldier " + SoldierIndex + "). Non-primary entries only.");
        text.AppendLine("units in unit_stats_land: " + totals.Units + "; bound: " + totals.Bound + "; not bound: " + (totals.Units - totals.Bound));
        text.AppendLine("entries: " + totals.Entries + "; attached: " + totals.Attached + "; unresolved: " + totals.Unresolved
            + "; bone not carried: " + totals.NotCarried);
        text.AppendLine();
        text.AppendLine("per slot: slot | entries | attached | unresolved | bone not carried");
        foreach (var slot in entries.Keys)
        {
            var unresolvedInSlot = unresolved.Where(kv => kv.Key.StartsWith(slot + " ", StringComparison.Ordinal)).Sum(kv => kv.Value);
            var carriedInSlot = notCarried.Where(kv => kv.Key.EndsWith("(" + slot + ")", StringComparison.Ordinal)).Sum(kv => kv.Value);
            text.AppendLine(slot + " | " + entries[slot] + " | " + Get(attached, slot) + " | " + unresolvedInSlot + " | " + carriedInSlot);
        }

        text.AppendLine();
        text.AppendLine("unresolved by slot and item:");
        foreach (var kv in unresolved)
        {
            text.AppendLine("  " + kv.Key + ": " + kv.Value);
        }

        text.AppendLine("bone not carried by bone and slot:");
        foreach (var kv in notCarried)
        {
            text.AppendLine("  " + kv.Key + ": " + kv.Value);
        }

        text.AppendLine("units that do not bind, by reason:");
        foreach (var kv in unbound)
        {
            text.AppendLine("  " + kv.Key + ": " + kv.Value);
        }

        return text.ToString();
    }

    private static int Get(IReadOnlyDictionary<string, int> counts, string key)
    {
        return counts.TryGetValue(key, out var n) ? n : 0;
    }

    private static List<string> UnitKeys(FileSystem fileSystem)
    {
        var table = ReadTable(fileSystem, EmpireDbSchema.UnitStatsLand);
        return table.Rows.Select(row => row.Get<string>("key")).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    private static IReadOnlyList<WarscapeWeightedEquipment> ReadEquipment(FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(EquipmentPath) ?? throw new InvalidDataException(EquipmentPath + " is not in the packs.");
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return WarscapeWeightedMeshFile.Read(memory.ToArray(), EquipmentPath).Equipment;
    }

    private static DbTable ReadTable(FileSystem fileSystem, DbSchema schema)
    {
        var directory = "db\\" + schema.TableName;
        var entries = fileSystem.GetFilesInDirectory(directory).ToList();
        if (entries.Count != 1)
        {
            throw new InvalidDataException("expected one table file in " + directory + ", found " + entries.Count);
        }

        using var stream = entries[0].Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entries[0].FilePath, schema);
    }
}
