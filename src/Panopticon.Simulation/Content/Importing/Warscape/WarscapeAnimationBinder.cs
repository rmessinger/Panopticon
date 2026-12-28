#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Binds slots of an EMPIRE or NAPOLEON animation table to clip files. A table's fragments apply in table order and a
/// later fragment's definition of a slot replaces the earlier one (inferred from the data). Only the fragments of the
/// requested table are read.
/// </summary>
internal sealed class WarscapeAnimationBinder
{
    internal const string TablesPath = "animations/animation_tables/animation_tables.txt";

    private const string FragmentDirectory = "animations/battleconfiguration/";
    private const string FragmentExtension = ".txt";

    private readonly FileSystem _fileSystem;
    private readonly AnimationTableSet _tables;
    private readonly Dictionary<string, FragmentFile> _fragments = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Parses <see cref="TablesPath"/>. Throws <see cref="System.IO.InvalidDataException"/> when it is missing or malformed.</summary>
    public WarscapeAnimationBinder(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        _tables = AnimationTableSet.Parse(WarscapePaths.ReadText(fileSystem, TablesPath), TablesPath, AnimationTextDialect.Empire);
    }

    /// <summary>The table with that name, or null when animation_tables.txt does not define it.</summary>
    public AnimationTable? FindTable(string tableName)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);
        return _tables.Tables.TryGetValue(tableName, out var table) ? table : null;
    }

    /// <summary>
    /// Binds <paramref name="slot"/> through the table's fragment chain. When the slot is absent from every fragment and
    /// <paramref name="fallbackSlot"/> is set, the fallback is bound instead. A cancelled slot or a missing clip gives a reason.
    /// </summary>
    public BindingOutcome<ClipSlotBinding> BindSlot(AnimationTable table, string slot, string? fallbackSlot = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrEmpty(slot);

        var loaded = LoadFragments(table);
        if (!loaded.IsBound)
        {
            return BindingOutcome<ClipSlotBinding>.Missing(loaded.Reason!);
        }

        var fragments = loaded.Value!;
        var name = slot;
        var definition = DefinitionOf(fragments, name);
        if (definition is null && fallbackSlot is not null)
        {
            name = fallbackSlot;
            definition = DefinitionOf(fragments, name);
        }

        if (definition is null)
        {
            return BindingOutcome<ClipSlotBinding>.Missing($"slot '{name}' is not defined by the fragments of table '{table.Name}'");
        }

        if (definition.Slot.Cancelled)
        {
            return BindingOutcome<ClipSlotBinding>.Missing($"slot '{name}' is cancelled by fragment '{definition.Fragment}'");
        }

        var variants = new List<ClipVariant>(definition.Slot.Clips.Count);
        for (var index = 0; index < definition.Slot.Clips.Count; index++)
        {
            var clip = definition.Slot.Clips[index];
            if (!WarscapePaths.Exists(_fileSystem, clip.PackPath))
            {
                return BindingOutcome<ClipSlotBinding>.Missing(WarscapePaths.MissingReason(clip.PackPath));
            }

            variants.Add(new ClipVariant(
                index,
                new BoundFile(clip.PackPath, WarscapeBindingSource.Data),
                clip.BlendInTime ?? 0.0f,
                clip.SelectionWeight,
                clip.EquipmentUsage,
                clip.Flags));
        }

        return BindingOutcome<ClipSlotBinding>.Bound(new ClipSlotBinding(
            name,
            table.Name,
            table.SkeletonType,
            definition.Fragment,
            variants));
    }

    private BindingOutcome<IReadOnlyList<LoadedFragment>> LoadFragments(AnimationTable table)
    {
        var loaded = new List<LoadedFragment>(table.Fragments.Count);
        foreach (var fragment in table.Fragments)
        {
            if (!_fragments.TryGetValue(fragment.Name, out var file))
            {
                var path = FragmentDirectory + fragment.Name + FragmentExtension;
                if (!WarscapePaths.Exists(_fileSystem, path))
                {
                    return BindingOutcome<IReadOnlyList<LoadedFragment>>.Missing(WarscapePaths.MissingReason(path));
                }

                file = FragmentFile.Parse(WarscapePaths.ReadText(_fileSystem, path), path, AnimationTextDialect.Empire);
                _fragments.Add(fragment.Name, file);
            }

            loaded.Add(new LoadedFragment(fragment.Name, file));
        }

        return BindingOutcome<IReadOnlyList<LoadedFragment>>.Bound(loaded);
    }

    private static SlotDefinition? DefinitionOf(IReadOnlyList<LoadedFragment> fragments, string slot)
    {
        SlotDefinition? winning = null;
        foreach (var fragment in fragments)
        {
            if (fragment.File.Slots.TryGetValue(slot, out var definition))
            {
                winning = new SlotDefinition(fragment.Name, definition);
            }
        }

        return winning;
    }

    private sealed record LoadedFragment(string Name, FragmentFile File);

    private sealed record SlotDefinition(string Fragment, FragmentSlot Slot);
}
