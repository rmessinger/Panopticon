#nullable enable

using System.Collections.Generic;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Whether a bound path is stated by the data (<see cref="Data"/>) or built from a naming rule the game files do not state
/// (<see cref="Inferred"/>, for example a texture suffix or a variant path template).
/// </summary>
internal enum WarscapeBindingSource
{
    Data,
    Inferred,
}

/// <summary>A pack path, stored with forward slashes and the case the data uses. The file is verified in the packs.</summary>
internal sealed record BoundFile(string Path, WarscapeBindingSource Source);

/// <summary>One level-of-detail mesh and the distance range at which it applies.</summary>
internal sealed record BoundLod(BoundFile File, float Range);

/// <summary>One equipment theme slot, its equipment key, and the <c>equipment_item</c> names with that key in table order.</summary>
internal sealed record EquipmentBinding(string Slot, string EquipmentKey, IReadOnlyList<string> ItemNames);

/// <summary>Reference pose clip and its root node.</summary>
internal sealed record WarscapeReferencePose(BoundFile File, string RootNode);

/// <summary>One variant line of a slot, with the on/off flags and usage as written in the fragment.</summary>
internal sealed record ClipVariant(
    int Index,
    BoundFile File,
    float BlendInTime,
    float? SelectionWeight,
    string? EquipmentUsage,
    IReadOnlyDictionary<string, bool> Flags);

/// <summary>A slot of a table, with the fragment that wins it and every variant of that fragment in file order.</summary>
internal sealed record ClipSlotBinding(
    string Slot,
    string TableName,
    string SkeletonType,
    string WinningFragment,
    IReadOnlyList<ClipVariant> Variants);

/// <summary>
/// One choice of a variant slot. A part choice has <see cref="Mesh"/> and textures; an equipment choice has only a
/// <see cref="Name"/> and no files.
/// </summary>
internal sealed record VariantChoiceBinding(string Name, BoundFile? Mesh, IReadOnlyList<BoundFile> Textures);

/// <summary>One named slot of a unit variant file.</summary>
internal sealed record VariantSlotBinding(string Name, IReadOnlyList<VariantChoiceBinding> Choices);

/// <summary>
/// A unit variant file, its slots, the uniform name that selected it (empty when the binder was called without one),
/// and the names of zero-choice slots, which carry no files.
/// </summary>
internal sealed record UnitVariantBinding(
    BoundFile File,
    IReadOnlyList<VariantSlotBinding> Slots,
    string UniformName,
    IReadOnlyList<string> EmptySlotNames);
