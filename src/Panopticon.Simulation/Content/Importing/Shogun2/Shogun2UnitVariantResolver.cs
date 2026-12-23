#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>A <c>.unit_variant</c> path named by a DB row. <see cref="Exists"/> is checked against the file system.</summary>
internal sealed record Shogun2VariantFile(string Role, string Path, bool Exists, string? MissingReason);

/// <summary>Variant files of one <c>uniforms</c> row. Null where the row names no file for the role.</summary>
internal sealed record Shogun2UnitVariantSet(
    string UnitKey,
    string? Faction,
    string UniformName,
    Shogun2VariantFile Soldier,
    Shogun2VariantFile? Officer,
    Shogun2VariantFile? StandardBearer,
    Shogun2VariantFile? Musician);

/// <summary>Display variant chosen for a mount, with its <c>.unit_variant</c> file.</summary>
internal sealed record Shogun2MountVariant(string DisplayKey, Shogun2VariantFile File);

/// <summary>
/// Maps a unit key to its <c>.unit_variant</c> files through the <c>uniforms</c>, <c>unit_stats_land</c>, and
/// <c>mount_variants</c> tables. Files absent from the packs are reported with <c>Exists</c> false and a reason;
/// resolution does not throw for them.
/// </summary>
/// <remarks>
/// Seeded picks use <see cref="SelectionHash"/>: FNV-1a 32-bit over the UTF-8 bytes of
/// <c>"{seed}|{unitKey}|{role}|{soldierIndex}"</c>, used as the seed of a <see cref="Random"/>. The hash is
/// stable across processes, unlike <c>string.GetHashCode</c>.
/// </remarks>
internal sealed class Shogun2UnitVariantResolver
{
    public const string MissingFromPacksReason = "not present in the packs";

    private const string VariantDirectory = @"variantmodels\units\";
    private const string UnitVariantExtension = ".unit_variant";
    private const string MountRole = "mount";
    private const string UniformsDirectory = @"db\uniforms_tables";
    private const string UnitStatsLandDirectory = @"db\unit_stats_land_tables";
    private const string MountVariantsDirectory = @"db\mount_variants_tables";
    private const uint FnvOffsetBasis = 2166136261;
    private const uint FnvPrime = 16777619;

    private readonly FileSystem _fileSystem;
    private readonly DbTable _uniforms;
    private readonly DbTable _unitStatsLand;
    private readonly DbTable _mountVariants;

    public Shogun2UnitVariantResolver(
        FileSystem fileSystem,
        DbTable uniforms,
        DbTable unitStatsLand,
        DbTable mountVariants)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(uniforms);
        ArgumentNullException.ThrowIfNull(unitStatsLand);
        ArgumentNullException.ThrowIfNull(mountVariants);

        _fileSystem = fileSystem;
        _uniforms = uniforms;
        _unitStatsLand = unitStatsLand;
        _mountVariants = mountVariants;
    }

    /// <summary>Reads the three binding tables from the install's <c>db</c> directories.</summary>
    public static Shogun2UnitVariantResolver Load(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        return new Shogun2UnitVariantResolver(
            fileSystem,
            ReadTable(fileSystem, UniformsDirectory, Shogun2DbSchema.Uniforms),
            ReadTable(fileSystem, UnitStatsLandDirectory, Shogun2DbSchema.UnitStatsLand),
            ReadTable(fileSystem, MountVariantsDirectory, Shogun2DbSchema.MountVariants));
    }

    /// <summary>One set per <c>uniforms</c> row, in table order.</summary>
    public IReadOnlyList<Shogun2UnitVariantSet> ResolveAllRows()
    {
        return _uniforms.Rows.Select(ToSet).ToList();
    }

    /// <summary>
    /// The variant set of a unit. Rows match <paramref name="unitKey"/> case-insensitively. With a faction, the row
    /// with that faction wins; otherwise the row with a null faction. A table with a single row for the unit uses it.
    /// </summary>
    /// <exception cref="InvalidOperationException">No row names the unit, or the rows are ambiguous.</exception>
    public Shogun2UnitVariantSet Resolve(string unitKey, string? faction)
    {
        ArgumentNullException.ThrowIfNull(unitKey);

        var rows = _uniforms.Rows.Where(r => IsUnit(r, unitKey)).ToList();
        if (rows.Count == 0)
        {
            throw new InvalidOperationException($"No uniforms row for unit '{unitKey}'.");
        }

        return ToSet(SelectRow(unitKey, faction, rows));
    }

    /// <summary>
    /// Mount display variant of a unit's <c>mount_model</c>, picked with probability proportional to each row's weight.
    /// Returns null when the unit has no mount model.
    /// </summary>
    public Shogun2MountVariant? ResolveMount(string unitKey, int seed, int soldierIndex)
    {
        ArgumentNullException.ThrowIfNull(unitKey);

        var mountModel = FindUnitStats(unitKey).Get<string?>("mount_model");
        if (string.IsNullOrEmpty(mountModel))
        {
            return null;
        }

        var candidates = _mountVariants.Rows
            .Where(r => string.Equals(r.Get<string>("mount_key"), mountModel, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count == 0)
        {
            throw new InvalidDataException($"No mount_variants rows for mount model '{mountModel}' of unit '{unitKey}'.");
        }

        var total = 0.0;
        foreach (var row in candidates)
        {
            var weight = row.Get<float>("weight");
            if (!float.IsFinite(weight) || weight < 0.0f)
            {
                throw new InvalidDataException(
                    $"Mount variant '{row.Get<string>("display_key")}' of '{mountModel}' has weight {weight}.");
            }

            total += weight;
        }

        if (total <= 0.0)
        {
            throw new InvalidDataException($"Mount model '{mountModel}' has no positive mount variant weight.");
        }

        var random = new Random(unchecked((int)SelectionHash(seed, unitKey, MountRole, soldierIndex)));
        var target = random.NextDouble() * total;
        var cumulative = 0.0;
        DbRow? chosen = null;
        foreach (var row in candidates)
        {
            var weight = row.Get<float>("weight");
            if (weight == 0.0f)
            {
                continue;
            }

            cumulative += weight;
            chosen = row;
            if (target < cumulative)
            {
                break;
            }
        }

        var displayKey = (chosen ?? throw new InvalidOperationException("Unreachable: a positive weight exists.")).Get<string>("display_key");
        return new Shogun2MountVariant(displayKey, Locate(MountRole, BuildPath(displayKey, role: null)));
    }

    /// <summary>FNV-1a 32-bit over the UTF-8 bytes of <c>"{seed}|{unitKey}|{role}|{soldierIndex}"</c>.</summary>
    public static uint SelectionHash(int seed, string unitKey, string role, int soldierIndex)
    {
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentNullException.ThrowIfNull(role);

        var text = FormattableString.Invariant($"{seed}|{unitKey}|{role}|{soldierIndex}");
        var hash = FnvOffsetBasis;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            unchecked
            {
                hash = (hash ^ b) * FnvPrime;
            }
        }

        return hash;
    }

    private static bool IsUnit(DbRow row, string unitKey)
    {
        return string.Equals(row.Get<string>("Unit"), unitKey, StringComparison.OrdinalIgnoreCase);
    }

    private static DbRow SelectRow(string unitKey, string? faction, IReadOnlyList<DbRow> rows)
    {
        if (!string.IsNullOrEmpty(faction))
        {
            var matches = rows
                .Where(r => string.Equals(r.Get<string?>("Faction"), faction, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count > 1)
            {
                throw Ambiguous(unitKey, faction, matches.Count);
            }
        }

        var defaults = rows.Where(r => string.IsNullOrEmpty(r.Get<string?>("Faction"))).ToList();
        if (defaults.Count == 1)
        {
            return defaults[0];
        }

        if (defaults.Count > 1)
        {
            throw Ambiguous(unitKey, null, defaults.Count);
        }

        if (rows.Count == 1)
        {
            return rows[0];
        }

        throw Ambiguous(unitKey, faction, rows.Count);
    }

    private static InvalidOperationException Ambiguous(string unitKey, string? faction, int count)
    {
        var scope = faction is null ? "the default faction" : $"faction '{faction}'";
        return new InvalidOperationException($"Unit '{unitKey}' has {count} uniforms rows for {scope}; the row is ambiguous.");
    }

    private DbRow FindUnitStats(string unitKey)
    {
        var rows = _unitStatsLand.Rows
            .Where(r => string.Equals(r.Get<string>("key"), unitKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (rows.Count != 1)
        {
            throw new InvalidOperationException($"Expected one unit_stats_land row for unit '{unitKey}', found {rows.Count}.");
        }

        return rows[0];
    }

    private Shogun2UnitVariantSet ToSet(DbRow row)
    {
        var faction = row.Get<string?>("Faction");
        return new Shogun2UnitVariantSet(
            row.Get<string>("Unit"),
            string.IsNullOrEmpty(faction) ? null : faction,
            row.Get<string>("Uniform_Name"),
            Locate("soldier", BuildPath(row.Get<string>("Filename"), "soldier")),
            OptionalFile(row.Get<string?>("officer_filename"), "officer"),
            OptionalFile(row.Get<string?>("standard_bearer_filename"), "standard_bearer"),
            OptionalFile(row.Get<string?>("musician_filename"), "musician"));
    }

    private Shogun2VariantFile? OptionalFile(string? baseName, string role)
    {
        return string.IsNullOrEmpty(baseName) ? null : Locate(role, BuildPath(baseName, role));
    }

    private Shogun2VariantFile Locate(string role, string path)
    {
        var exists = _fileSystem.GetFile(path) is not null;
        return new Shogun2VariantFile(role, path, exists, exists ? null : MissingFromPacksReason);
    }

    private static string BuildPath(string baseName, string? role)
    {
        var suffix = role is null ? UnitVariantExtension : "." + role + UnitVariantExtension;
        return VariantDirectory + baseName.ToLowerInvariant() + suffix;
    }

    private static DbTable ReadTable(FileSystem fileSystem, string directory, DbSchema schema)
    {
        var entries = fileSystem.GetFilesInDirectory(directory).ToList();
        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one table file in '{directory}', found {entries.Count}.");
        }

        var entry = entries[0];
        // Pack entry streams are not seekable; buffer the table so the reader can seek.
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entry.FilePath, schema);
    }
}
