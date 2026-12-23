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

/// <summary>Which animation table of a unit to read: <c>man_animations_table</c> or <c>mount_animations_table</c>.</summary>
internal enum Shogun2AnimationRole
{
    Man,
    Mount,
}

/// <summary>
/// One variant of a slot. <see cref="PackPath"/> is lowercase with forward slashes. <see cref="SelectionWeight"/> is null
/// when the line has no <c>selection_weight</c>; <see cref="BlendInTime"/> is 0 when the line has no <c>blend_in_time</c>.
/// </summary>
internal sealed record AnimationVariant(
    int Index,
    string PackPath,
    float BlendInTime,
    float? SelectionWeight,
    string? EquipmentUsage);

/// <summary>
/// A slot resolved through a table's fragment chain. <see cref="UnitKey"/> is null for table-only resolution.
/// <see cref="WinningFragment"/> is the last fragment of the table that defines the slot.
/// </summary>
internal sealed record ResolvedAnimationSlot(
    string? UnitKey,
    string TableName,
    string SkeletonType,
    string Slot,
    string WinningFragment,
    IReadOnlyList<AnimationVariant> Variants);

/// <summary>A resolved slot, or null with a stable reason from <see cref="Shogun2AnimationResolver"/>.</summary>
internal sealed record AnimationSlotResult(ResolvedAnimationSlot? Slot, string? Reason)
{
    public bool IsResolved => Slot is not null;
}

/// <summary>The two animation table names of one <c>unit_stats_land</c> row. <see cref="MountTable"/> is null for unmounted units.</summary>
internal sealed record UnitAnimationTableRow(string Unit, string ManTable, string? MountTable);

/// <summary>
/// Resolves (unit key, slot) to clip paths: the unit's <c>unit_stats_land</c> row names an animation table, the table
/// names an ordered list of fragments, and the fragments define the slot. Fragments apply in table order and a later
/// fragment's definition of a slot replaces the earlier one; variant lines within the winning fragment accumulate.
/// That override rule is inferred from the data, not stated by the game files.
/// </summary>
/// <remarks>
/// Seeded picks use <see cref="Shogun2UnitVariantResolver.SelectionHash"/> with the role <c>anim:&lt;slot&gt;</c>, so a
/// slot's choice is stable for a soldier and seed across processes.
/// </remarks>
internal sealed class Shogun2AnimationResolver
{
    public const string UnknownUnitReason = "unit is not in unit_stats_land";
    public const string NoMountTableReason = "unit has no mount animation table";
    public const string UnknownTableReason = "animation table is not defined in animation_tables.txt";
    public const string UnknownSlotReason = "slot is not defined by the table's fragment chain";
    public const string CancelledSlotReason = "slot is cancelled by the winning fragment";

    internal const string TablesPath = "animations/animation_tables/animation_tables.txt";

    private const string FragmentDirectory = "animations/battleconfiguration/";
    private const string FragmentExtension = ".txt";
    private const string UnitStatsLandDirectory = @"db\unit_stats_land_tables";
    private const string UnitColumn = "key";
    private const string ManTableColumn = "man_animations_table";
    private const string MountTableColumn = "mount_animations_table";
    private const string SelectionRolePrefix = "anim:";

    private readonly FileSystem _fileSystem;
    private readonly DbTable _unitStatsLand;
    private readonly Dictionary<string, FragmentFile> _fragments = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads the animation tables from <see cref="TablesPath"/>; throws when the file is missing or malformed.</summary>
    public Shogun2AnimationResolver(FileSystem fileSystem, DbTable unitStatsLand)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(unitStatsLand);

        _fileSystem = fileSystem;
        _unitStatsLand = unitStatsLand;
        Tables = AnimationTableSet.Parse(ReadText(fileSystem, TablesPath), TablesPath);
    }

    /// <summary>The parsed main table file.</summary>
    public AnimationTableSet Tables { get; }

    /// <summary>Reads <c>unit_stats_land</c> and the main tables file from the install's packs.</summary>
    public static Shogun2AnimationResolver Load(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        return new Shogun2AnimationResolver(fileSystem, ReadUnitStatsLand(fileSystem));
    }

    /// <summary>One row per <c>unit_stats_land</c> entry, in table order.</summary>
    public IReadOnlyList<UnitAnimationTableRow> ReadUnitAnimationTables()
    {
        return _unitStatsLand.Rows
            .Select(row => new UnitAnimationTableRow(
                row.Get<string>(UnitColumn),
                row.Get<string>(ManTableColumn),
                EmptyToNull(row.Get<string?>(MountTableColumn))))
            .ToList();
    }

    /// <summary>
    /// Resolves a slot for a unit. The table comes from the unit's row, unless <paramref name="tableName"/> names one.
    /// Unknown units, missing mount tables, undefined tables, and undefined or cancelled slots return a reason rather than throwing.
    /// </summary>
    public AnimationSlotResult Resolve(string unitKey, string slot, Shogun2AnimationRole role, string? tableName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitKey);
        ArgumentException.ThrowIfNullOrEmpty(slot);

        if (tableName is not null)
        {
            return ResolveInTable(unitKey, tableName, slot);
        }

        var row = FindUnitRow(unitKey);
        if (row is null)
        {
            return Miss(UnknownUnitReason);
        }

        var table = role == Shogun2AnimationRole.Mount
            ? row.Get<string?>(MountTableColumn)
            : row.Get<string>(ManTableColumn);
        if (string.IsNullOrEmpty(table))
        {
            return Miss(role == Shogun2AnimationRole.Mount ? NoMountTableReason : UnknownTableReason);
        }

        return ResolveInTable(unitKey, table, slot);
    }

    /// <summary>Resolves a slot through a named table without a unit.</summary>
    public AnimationSlotResult ResolveByTable(string tableName, string slot)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);
        ArgumentException.ThrowIfNullOrEmpty(slot);

        return ResolveInTable(null, tableName, slot);
    }

    /// <summary>
    /// Picks one variant of a resolved slot. The uniform draw comes from the shared FNV-1a hash of
    /// <c>(seed, unitKey, anim:&lt;slot&gt;, soldierIndex)</c>. Variants with <c>selection_weight</c> are weighted by it;
    /// variants without one weigh 1.
    /// </summary>
    public static AnimationVariant Pick(ResolvedAnimationSlot slot, long seed, string unitKey, int soldierIndex)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentOutOfRangeException.ThrowIfLessThan(seed, (long)int.MinValue);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seed, (long)int.MaxValue);

        var total = slot.Variants.Sum(WeightOf);
        if (total <= 0.0)
        {
            throw new InvalidOperationException($"Slot '{slot.Slot}' of table '{slot.TableName}' has no positive variant weight.");
        }

        var hash = Shogun2UnitVariantResolver.SelectionHash((int)seed, unitKey, SelectionRolePrefix + slot.Slot, soldierIndex);
        var random = new Random(unchecked((int)hash));
        var target = random.NextDouble() * total;
        var cumulative = 0.0;
        foreach (var variant in slot.Variants)
        {
            var weight = WeightOf(variant);
            if (weight <= 0.0)
            {
                continue;
            }

            cumulative += weight;
            if (target < cumulative)
            {
                return variant;
            }
        }

        return slot.Variants.Last(variant => WeightOf(variant) > 0.0);
    }

    private static double WeightOf(AnimationVariant variant)
    {
        return variant.SelectionWeight ?? 1.0f;
    }

    private AnimationSlotResult ResolveInTable(string? unitKey, string tableName, string slot)
    {
        if (!Tables.Tables.TryGetValue(tableName, out var table))
        {
            return Miss(UnknownTableReason);
        }

        string? winningFragment = null;
        FragmentSlot? winning = null;
        foreach (var fragment in table.Fragments)
        {
            if (LoadFragment(fragment.Name).Slots.TryGetValue(slot, out var definition))
            {
                winning = definition;
                winningFragment = fragment.Name;
            }
        }

        if (winning is null || winningFragment is null)
        {
            return Miss(UnknownSlotReason);
        }

        if (winning.Cancelled)
        {
            return Miss(CancelledSlotReason);
        }

        var variants = winning.Clips
            .Select((clip, index) => new AnimationVariant(
                index,
                clip.PackPath,
                clip.BlendInTime ?? 0.0f,
                clip.SelectionWeight,
                clip.EquipmentUsage))
            .ToList();
        return new AnimationSlotResult(
            new ResolvedAnimationSlot(unitKey, table.Name, table.SkeletonType, slot, winningFragment, variants),
            null);
    }

    private FragmentFile LoadFragment(string name)
    {
        if (_fragments.TryGetValue(name, out var cached))
        {
            return cached;
        }

        var path = FragmentDirectory + name + FragmentExtension;
        var fragment = FragmentFile.Parse(ReadText(_fileSystem, path), path);
        _fragments.Add(name, fragment);
        return fragment;
    }

    private DbRow? FindUnitRow(string unitKey)
    {
        var rows = _unitStatsLand.Rows
            .Where(row => string.Equals(row.Get<string>(UnitColumn), unitKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (rows.Count > 1)
        {
            throw new InvalidDataException($"unit_stats_land has {rows.Count} rows for unit '{unitKey}'.");
        }

        return rows.Count == 0 ? null : rows[0];
    }

    private static AnimationSlotResult Miss(string reason)
    {
        return new AnimationSlotResult(null, reason);
    }

    private static string? EmptyToNull(string? value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static DbTable ReadUnitStatsLand(FileSystem fileSystem)
    {
        var entries = fileSystem.GetFilesInDirectory(UnitStatsLandDirectory).ToList();
        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one table file in '{UnitStatsLandDirectory}', found {entries.Count}.");
        }

        var entry = entries[0];
        // Pack entry streams are not seekable; buffer the table so the reader can seek.
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entry.FilePath, Shogun2DbSchema.UnitStatsLand);
    }

    private static string ReadText(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"Animation file '{path}' is not in the packs.");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
