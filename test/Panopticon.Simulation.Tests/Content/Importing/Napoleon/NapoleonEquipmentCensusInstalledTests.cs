using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Resolves every NAPOLEON uniforms row (unit, faction) through <see cref="WarscapeUnitResolver"/> and
/// <see cref="NapoleonEquipmentResolver"/> (seed 1, soldier 0). Counts the lookup cases of the rows and the resolved
/// entries per theme slot. Interactive: requires NAPOLEON_TOTAL_WAR_PATH; skips at discovery when unset. The report is
/// written to <c>~/log/c13f/census-napoleon-resolved.txt</c>.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonEquipmentCensusInstalledTests
{
    private const int Seed = 1;
    private const int SoldierIndex = 0;
    private const string UniformDirectory = "variantmodels/units/";
    private const string UniformSuffix = ".soldier.unit_variant";
    private const string AmbientSlot = "equipment_ambient";
    private const string CaseNoStats = "a: no unit_stats_land row";
    private const string CaseNoTheme = "b: theme has no themes row";
    private const string CaseEmpty = "c: themes row, ambient empty";
    private const string CaseNamed = "d: themes row, ambient named";

    // Measured on the installed NAPOLEON packs (see the report file). A change here means the packs or the rules changed.
    private const int MeasuredRows = 1120;
    private const int MeasuredUnparsed = 0;
    private const int MeasuredThemeNamesNoVariantAmbientRows = 319;
    private const int MeasuredThemeNamesNoVariantAmbientUnits = 105;
    private const int MeasuredBoundRows = 1120;
    private const int MeasuredEntries = 3251;
    private const int MeasuredAttached = 1538;
    private const int MeasuredUnresolved = 39;
    private const int MeasuredNotCarried = 72;
    private const int MeasuredChoiceNotInTheme = 1602;

    private static readonly StringComparer Oic = StringComparer.OrdinalIgnoreCase;

    private static readonly string ReportPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "log", "c13f", "census-napoleon-resolved.txt");

    private readonly ITestOutputHelper _output;

    public NapoleonEquipmentCensusInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void CensusOfResolvedEquipmentAcrossAllUniformRows()
    {
        using var fs = NapoleonInstall.CreateFileSystem();
        var uniforms = ReadTable(fs, NapoleonDbSchema.Uniforms);
        var stats = ReadTable(fs, NapoleonDbSchema.UnitStatsLand);
        var themes = ReadTable(fs, NapoleonDbSchema.WarscapeEquipmentThemes);
        var parts = LibraryParts(fs);
        var resolver = new WarscapeUnitResolver(fs, WarscapeTitle.Napoleon);

        var themeOf = new Dictionary<string, string>(Oic);
        foreach (var row in stats.Rows)
        {
            themeOf.TryAdd(row.Get<string>("key"), row.Get<string>("equipment_theme"));
        }

        var themeAmbient = new Dictionary<string, string>(Oic);
        foreach (var row in themes.Rows)
        {
            themeAmbient.TryAdd(row.Get<string>("theme"), row.Get<string?>("ambient") ?? string.Empty);
        }

        var cells = new SortedDictionary<string, (int Rows, HashSet<string> Units)>(StringComparer.Ordinal);
        var unparsed = 0;
        var themeNamesNoVariantAmbient = (Rows: 0, Units: new HashSet<string>(Oic));
        var bound = 0;
        var entriesBySlot = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var attachedBySlot = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unresolvedByItem = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var notCarriedByBone = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var choiceByKind = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unbound = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var row in uniforms.Rows)
        {
            var unit = row.Get<string>("unit");
            var faction = row.Get<string>("faction");
            var path = UniformDirectory + row.Get<string>("filename") + UniformSuffix;
            if (!TryReadAmbientSlot(fs, path, out var slotPresent))
            {
                unparsed++;
                continue;
            }

            var caseName = CaseOf(themeOf, themeAmbient, unit);
            var cell = cells.TryGetValue(caseName + " | variant ambient " + (slotPresent ? "non-empty" : "absent"), out var found)
                ? found
                : (Rows: 0, Units: new HashSet<string>(Oic));
            cells[caseName + " | variant ambient " + (slotPresent ? "non-empty" : "absent")] = (cell.Rows + 1, cell.Units.Append(unit).ToHashSet(Oic));

            if (caseName == CaseNamed && !slotPresent)
            {
                themeNamesNoVariantAmbient = (themeNamesNoVariantAmbient.Rows + 1, themeNamesNoVariantAmbient.Units.Append(unit).ToHashSet(Oic));
            }

            try
            {
                var outcome = resolver.Resolve(unit, faction);
                if (!outcome.IsBound)
                {
                    Bump(unbound, caseName + ": " + outcome.Reason);
                    continue;
                }

                bound++;
                foreach (var resolution in NapoleonEquipmentResolver.Resolve(outcome.Value!, parts, Seed, SoldierIndex))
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
                    else if (pick.Reason == WarscapeEquipmentRules.BoneNotCarriedReason)
                    {
                        Bump(notCarriedByBone, "bone " + pick.Bone + " (" + pick.Slot + ")");
                    }
                    else
                    {
                        Bump(choiceByKind, pick.Slot + " " + pick.Item);
                    }
                }
            }
            catch (InvalidDataException exception)
            {
                Bump(unbound, caseName + ": throws " + exception.Message);
            }
        }

        var rows = uniforms.Rows.Count;
        var entries = entriesBySlot.Values.Sum();
        var attached = attachedBySlot.Values.Sum();
        var unresolved = unresolvedByItem.Values.Sum();
        var notCarried = notCarriedByBone.Values.Sum();
        var choice = choiceByKind.Values.Sum();

        var report = Format(rows, unparsed, cells, themeNamesNoVariantAmbient, bound, entriesBySlot, attachedBySlot,
            unresolvedByItem, notCarriedByBone, choiceByKind, unbound);
        _output.WriteLine(report);
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
        File.WriteAllText(ReportPath, report);
        Assert.True(File.Exists(ReportPath));

        Assert.Equal(MeasuredRows, rows);
        Assert.Equal(MeasuredUnparsed, unparsed);
        Assert.Equal(MeasuredThemeNamesNoVariantAmbientRows, themeNamesNoVariantAmbient.Rows);
        Assert.Equal(MeasuredThemeNamesNoVariantAmbientUnits, themeNamesNoVariantAmbient.Units.Count);
        Assert.Equal(MeasuredBoundRows, bound);
        Assert.Equal(MeasuredEntries, entries);
        Assert.Equal(MeasuredAttached, attached);
        Assert.Equal(MeasuredUnresolved, unresolved);
        Assert.Equal(MeasuredNotCarried, notCarried);
        Assert.Equal(MeasuredChoiceNotInTheme, choice);
    }

    /// <summary>The lookup case of a unit from the tables alone, before any binding.</summary>
    private static string CaseOf(IReadOnlyDictionary<string, string> themeOf, IReadOnlyDictionary<string, string> themeAmbient, string unit)
    {
        if (!themeOf.TryGetValue(unit, out var theme))
        {
            return CaseNoStats;
        }

        if (!themeAmbient.TryGetValue(theme, out var ambient))
        {
            return CaseNoTheme;
        }

        return string.IsNullOrEmpty(ambient) ? CaseEmpty : CaseNamed;
    }

    private static bool TryReadAmbientSlot(FileSystem fs, string path, out bool slotPresent)
    {
        slotPresent = false;
        var entry = fs.GetFile(path);
        if (entry is null)
        {
            return false;
        }

        try
        {
            VrntFile vrnt;
            using (var stream = entry.Open())
            {
                vrnt = VrntFile.Read(stream, path);
            }

            var slot = vrnt.Slots.FirstOrDefault(s => string.Equals(s.Name, AmbientSlot, StringComparison.OrdinalIgnoreCase));
            slotPresent = slot is not null && slot.Choices.Count > 0;
            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static string Format(
        int rows,
        int unparsed,
        IReadOnlyDictionary<string, (int Rows, HashSet<string> Units)> cells,
        (int Rows, HashSet<string> Units) themeNamesNoVariantAmbient,
        int bound,
        IReadOnlyDictionary<string, int> entries,
        IReadOnlyDictionary<string, int> attached,
        IReadOnlyDictionary<string, int> unresolved,
        IReadOnlyDictionary<string, int> notCarried,
        IReadOnlyDictionary<string, int> choice,
        IReadOnlyDictionary<string, int> unbound)
    {
        var text = new StringBuilder();
        text.AppendLine("NAPOLEON resolved equipment census (seed " + Seed + ", soldier " + SoldierIndex + "). Uniforms rows: " + rows
            + "; unparsed variant: " + unparsed + ".");
        text.AppendLine();
        text.AppendLine("lookup case x variant equipment_ambient (rows; distinct units):");
        foreach (var kv in cells)
        {
            text.AppendLine("  " + kv.Key + ": rows=" + kv.Value.Rows + " units=" + kv.Value.Units.Count);
        }

        text.AppendLine("theme names ambient items, variant has no ambient slot: rows=" + themeNamesNoVariantAmbient.Rows
            + " units=" + themeNamesNoVariantAmbient.Units.Count);
        text.AppendLine();
        text.AppendLine("bound rows: " + bound + "; not bound by reason:");
        foreach (var kv in unbound)
        {
            text.AppendLine("  " + kv.Key + ": " + kv.Value);
        }

        text.AppendLine();
        text.AppendLine("per theme slot: slot | entries | attached | unresolved | bone not carried | choice not in theme");
        foreach (var slot in entries.Keys)
        {
            text.AppendLine(slot + " | " + entries[slot] + " | " + Get(attached, slot) + " | "
                + Sum(unresolved, slot + " ") + " | " + Sum(notCarried, "(" + slot + ")") + " | " + Sum(choice, slot + " "));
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

        text.AppendLine("choice not in theme by slot and kind:");
        foreach (var kv in choice)
        {
            text.AppendLine("  " + kv.Key + ": " + kv.Value);
        }

        return text.ToString();
    }

    private static void Bump(IDictionary<string, int> counts, string key)
    {
        counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;
    }

    private static int Get(IReadOnlyDictionary<string, int> counts, string key)
    {
        return counts.TryGetValue(key, out var n) ? n : 0;
    }

    private static int Sum(IReadOnlyDictionary<string, int> counts, string fragment)
    {
        return counts.Where(kv => kv.Key.Contains(fragment, StringComparison.Ordinal)).Sum(kv => kv.Value);
    }

    private static List<NapoleonLibraryPart> LibraryParts(FileSystem fs)
    {
        var parts = new List<NapoleonLibraryPart>();
        foreach (var path in new[] { NapoleonEquipmentResolver.LibraryMesh, NapoleonEquipmentResolver.LibraryMesh2 })
        {
            var entry = fs.GetFile(path);
            if (entry is null)
            {
                continue;
            }

            byte[] data;
            using (var stream = entry.Open())
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                data = buffer.ToArray();
            }

            parts.AddRange(WarscapeEquipmentLibraryFile.Read(data, path).Parts.Select(p => new NapoleonLibraryPart(path, p)));
        }

        return parts;
    }

    private static DbTable ReadTable(FileSystem fs, DbSchema schema)
    {
        var directory = "db\\" + schema.TableName;
        var entries = fs.GetFilesInDirectory(directory).ToList();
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
