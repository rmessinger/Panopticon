#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.ThreeKingdoms;

/// <summary>One fragment reference of an expanded table chain, with the table and entry that named it.</summary>
internal sealed record ThreeKingdomsChainFragment(
    string FragmentName,
    string OwningTable,
    int EntryIndex,
    IReadOnlyList<string> Chain);

/// <summary>A winning-slot variant whose clip file is absent from the packs. Metadata is not checked.</summary>
internal sealed record ThreeKingdomsMissingClipReference(
    string TableName,
    string FragmentName,
    string Slot,
    string EntryKey,
    string Path);

/// <summary>
/// A slot resolved through a table's fragment chain. <see cref="Config"/> is the winning fragment's config, including
/// <c>SelectionWeight</c> and <c>BlendInTime</c>. <see cref="Variants"/> are in ascending <c>#N</c> order.
/// </summary>
internal sealed record ThreeKingdomsResolvedAnimationSlot(
    string TableName,
    string SkeletonName,
    string Slot,
    string WinningFragment,
    ThreeKingdomsAnimationFragment.SlotConfig Config,
    IReadOnlyList<ThreeKingdomsAnimationFragment.Variant> Variants,
    IReadOnlyList<ThreeKingdomsMissingClipReference> MissingClipReferences);

/// <summary>A resolved slot, or null with a stable reason from <see cref="ThreeKingdomsAnimationResolver"/>.</summary>
internal sealed record ThreeKingdomsAnimationSlotResult(ThreeKingdomsResolvedAnimationSlot? Slot, string? Reason)
{
    public bool IsResolved => Slot is not null;
}

/// <summary>
/// Resolves (table, slot) to clip paths through the table's fragment chain. Table entries are expanded recursively in
/// document order, including <c>Export=false</c> entries. Each slot definition in a later fragment replaces the whole
/// earlier definition, including <c>Config</c> and <c>Entries</c>; the last defining fragment is the winner. A winner
/// that is empty, disabled, or has zero <c>SelectionWeight</c> is unavailable, with no fallback to an earlier definition.
/// <c>Ignore</c> is exposed on the config and does not suppress the slot.
/// </summary>
/// <remarks>
/// The override and the weight gate are inferred from measured data, not stated by the game files. The data has no
/// per-variant weights, so <see cref="PickVariant"/> draws uniformly from the winning slot's variants; the slot-level
/// <c>SelectionWeight</c> only gates whether the slot is available. Seeded picks use
/// <see cref="Shogun2UnitVariantResolver.SelectionHash"/> with the role <c>anim:&lt;slot&gt;</c>.
/// </remarks>
internal sealed class ThreeKingdomsAnimationResolver
{
    public const string UnknownSlotReason = "slot is not defined by the table's fragment chain";
    public const string DisabledSlotReason = "slot is disabled by the winning fragment";
    public const string EmptySlotReason = "winning fragment defines no variants for the slot";
    public const string ZeroWeightSlotReason = "winning fragment gives the slot a SelectionWeight of zero";

    internal const string TableDirectory = "animations/database/battle/tables/";
    internal const string FragmentDirectory = "animations/database/battle/fragments/";
    private const string JsonExtension = ".txt";
    private const string SelectionRolePrefix = "anim:";

    private readonly FileSystem _fileSystem;
    private readonly Dictionary<string, ThreeKingdomsAnimationTable> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ThreeKingdomsAnimationFragment> _fragments = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<ThreeKingdomsChainFragment>> _chains = new(StringComparer.OrdinalIgnoreCase);

    public ThreeKingdomsAnimationResolver(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
    }

    /// <summary>Reads a table. A missing or malformed file throws <see cref="InvalidDataException"/>.</summary>
    public ThreeKingdomsAnimationTable LoadTable(string tableName)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);

        return TryLoadTable(tableName)
            ?? throw new InvalidDataException($"Animation table '{tableName}' is not in the packs at '{TablePath(tableName)}'.");
    }

    /// <summary>Reads a fragment. A missing or malformed file throws <see cref="InvalidDataException"/>.</summary>
    public ThreeKingdomsAnimationFragment LoadFragment(string fragmentName)
    {
        ArgumentException.ThrowIfNullOrEmpty(fragmentName);

        return TryLoadFragment(fragmentName)
            ?? throw new InvalidDataException($"Animation fragment '{fragmentName}' is not in the packs at '{FragmentPath(fragmentName)}'.");
    }

    /// <summary>
    /// The table's fragment references in document order, with nested tables expanded in place. Throws on a cycle,
    /// or on a missing table or fragment, naming the owning table, entry index, kind, value, and chain.
    /// </summary>
    public IReadOnlyList<ThreeKingdomsChainFragment> ExpandChain(string tableName)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);

        if (_chains.TryGetValue(tableName, out var cached))
        {
            return cached;
        }

        var output = new List<ThreeKingdomsChainFragment>();
        ExpandInto(tableName, null, -1, new List<string>(), output);
        IReadOnlyList<ThreeKingdomsChainFragment> chain = output;
        _chains[tableName] = chain;
        return chain;
    }

    /// <summary>Resolves a slot through a table's fragment chain. Unavailable slots return a reason rather than throwing.</summary>
    public ThreeKingdomsAnimationSlotResult ResolveSlot(string tableName, string slot)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);
        ArgumentException.ThrowIfNullOrEmpty(slot);

        var table = LoadTable(tableName);
        var chain = ExpandChain(tableName);

        ThreeKingdomsChainFragment? winner = null;
        ThreeKingdomsAnimationFragment.Slot? winningDefinition = null;
        foreach (var reference in chain)
        {
            var fragment = LoadFragment(reference.FragmentName);
            var definition = fragment.Slots.FirstOrDefault(candidate => candidate.Name == slot);
            if (definition is null)
            {
                continue;
            }

            RequireSameSkeleton(table, fragment, reference, slot);
            winner = reference;
            winningDefinition = definition;
        }

        if (winner is null || winningDefinition is null)
        {
            return Miss(UnknownSlotReason);
        }

        if (winningDefinition.Config.Disable)
        {
            return Miss(DisabledSlotReason);
        }

        if (winningDefinition.Variants.Count == 0)
        {
            return Miss(EmptySlotReason);
        }

        if (winningDefinition.Config.SelectionWeight <= 0.0)
        {
            return Miss(ZeroWeightSlotReason);
        }

        var missing = winningDefinition.Variants
            .Where(variant => _fileSystem.GetFile(variant.Animation) is null)
            .Select(variant => new ThreeKingdomsMissingClipReference(
                table.TableName,
                winner.FragmentName,
                slot,
                $"#{variant.Key}",
                variant.Animation))
            .ToList();

        return new ThreeKingdomsAnimationSlotResult(
            new ThreeKingdomsResolvedAnimationSlot(
                table.TableName,
                table.SkeletonName,
                slot,
                winner.FragmentName,
                winningDefinition.Config,
                winningDefinition.Variants,
                missing),
            null);
    }

    /// <summary>
    /// Picks one variant of an available slot, uniformly. The draw comes from the shared FNV-1a hash of
    /// <c>(seed, unitKey, anim:&lt;slot&gt;, soldierIndex)</c>. Throws when the slot is disabled, empty, or zero-weighted.
    /// </summary>
    public static ThreeKingdomsAnimationFragment.Variant PickVariant(
        ThreeKingdomsResolvedAnimationSlot slot,
        int seed,
        string unitKey,
        int soldierIndex)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(unitKey);

        if (slot.Config.Disable)
        {
            throw new InvalidOperationException($"Slot '{slot.Slot}' of table '{slot.TableName}' is unavailable: {DisabledSlotReason}.");
        }

        if (slot.Variants.Count == 0)
        {
            throw new InvalidOperationException($"Slot '{slot.Slot}' of table '{slot.TableName}' is unavailable: {EmptySlotReason}.");
        }

        if (slot.Config.SelectionWeight <= 0.0)
        {
            throw new InvalidOperationException($"Slot '{slot.Slot}' of table '{slot.TableName}' is unavailable: {ZeroWeightSlotReason}.");
        }

        var hash = Shogun2UnitVariantResolver.SelectionHash(seed, unitKey, SelectionRolePrefix + slot.Slot, soldierIndex);
        var random = new Random(unchecked((int)hash));
        var index = Math.Min((int)(random.NextDouble() * slot.Variants.Count), slot.Variants.Count - 1);
        return slot.Variants[index];
    }

    private void ExpandInto(
        string tableName,
        string? owningTable,
        int entryIndex,
        List<string> chain,
        List<ThreeKingdomsChainFragment> output)
    {
        var where = owningTable is null
            ? $"root table '{tableName}'"
            : $"table '{owningTable}' entry {entryIndex} (Table '{tableName}')";

        if (chain.Contains(tableName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Animation table cycle at {where}: {string.Join(" -> ", chain)} -> {tableName}.");
        }

        var table = TryLoadTable(tableName)
            ?? throw new InvalidDataException(
                $"Animation table '{tableName}' referenced at {where} is not in the packs at '{TablePath(tableName)}'; chain: {Chain(chain, tableName)}.");

        chain.Add(tableName);
        for (var index = 0; index < table.Entries.Count; index++)
        {
            var entry = table.Entries[index];
            if (entry.Type == ThreeKingdomsAnimationTable.EntryType.Table)
            {
                // Export only controls what the game exposes; expansion includes Export=false tables too.
                ExpandInto(entry.Value, tableName, index, chain, output);
                continue;
            }

            if (TryLoadFragment(entry.Value) is null)
            {
                throw new InvalidDataException(
                    $"Animation fragment '{entry.Value}' referenced by table '{tableName}' entry {index} (Fragment '{entry.Value}') " +
                    $"is not in the packs at '{FragmentPath(entry.Value)}'; chain: {Chain(chain, null)}.");
            }

            output.Add(new ThreeKingdomsChainFragment(entry.Value, tableName, index, chain.ToList()));
        }

        chain.RemoveAt(chain.Count - 1);
    }

    private static void RequireSameSkeleton(
        ThreeKingdomsAnimationTable table,
        ThreeKingdomsAnimationFragment fragment,
        ThreeKingdomsChainFragment reference,
        string slot)
    {
        if (string.Equals(table.SkeletonName, fragment.SkeletonName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidDataException(
            $"Skeleton mismatch for slot '{slot}': table '{table.TableName}' has SkeletonName '{table.SkeletonName}' but " +
            $"fragment '{reference.FragmentName}' (table '{reference.OwningTable}' entry {reference.EntryIndex}) has '{fragment.SkeletonName}'.");
    }

    private ThreeKingdomsAnimationTable? TryLoadTable(string tableName)
    {
        if (_tables.TryGetValue(tableName, out var cached))
        {
            return cached;
        }

        var entry = _fileSystem.GetFile(TablePath(tableName));
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        var table = ThreeKingdomsAnimationTable.Read(stream, entry.FilePath);
        _tables.Add(tableName, table);
        return table;
    }

    private ThreeKingdomsAnimationFragment? TryLoadFragment(string fragmentName)
    {
        if (_fragments.TryGetValue(fragmentName, out var cached))
        {
            return cached;
        }

        var entry = _fileSystem.GetFile(FragmentPath(fragmentName));
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        var fragment = ThreeKingdomsAnimationFragment.Read(stream, entry.FilePath);
        _fragments.Add(fragmentName, fragment);
        return fragment;
    }

    private static string TablePath(string tableName)
    {
        return TableDirectory + tableName + JsonExtension;
    }

    private static string FragmentPath(string fragmentName)
    {
        return FragmentDirectory + fragmentName + JsonExtension;
    }

    private static string Chain(IEnumerable<string> chain, string? last)
    {
        var parts = last is null ? chain : chain.Append(last);
        return string.Join(" -> ", parts);
    }

    private static ThreeKingdomsAnimationSlotResult Miss(string reason)
    {
        return new ThreeKingdomsAnimationSlotResult(null, reason);
    }
}
