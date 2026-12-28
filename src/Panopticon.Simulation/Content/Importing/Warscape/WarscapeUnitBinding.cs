#nullable enable

using System.Collections.Generic;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Everything that draws one unit in one title, resolved from its DB rows to pack files. <see cref="Faction"/> and
/// <see cref="Variant"/> are null for EMPIRE. <see cref="ReferencePose"/> is null for skeletons other than <c>man</c>.
/// </summary>
internal sealed record WarscapeUnitBinding(
    WarscapeTitle Title,
    string UnitKey,
    string UnitClass,
    string? Faction,
    string SoldierModel,
    string ManEntity,
    string EquipmentTheme,
    string TrainingLevel,
    IReadOnlyList<BoundLod> Lods,
    IReadOnlyList<BoundFile> Textures,
    IReadOnlyList<EquipmentBinding> Equipment,
    UnitVariantBinding? Variant,
    WarscapeReferencePose? ReferencePose,
    string ManAnimationTable,
    string SkeletonType,
    IReadOnlyList<string> Fragments,
    ClipSlotBinding Idle,
    ClipSlotBinding March,
    string? ReferencePoseDiagnostic);
