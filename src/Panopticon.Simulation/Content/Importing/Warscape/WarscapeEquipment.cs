#nullable enable

using System;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// What one non-primary equipment entry of a composed soldier resolved to. <see cref="Name"/> and <see cref="Bone"/> are
/// null when the item has no record. <see cref="Reason"/> is null exactly when <see cref="Attached"/> is true.
/// </summary>
/// <param name="Slot">Theme slot the item belongs to, as named in <c>warscape_equipment_themes</c>.</param>
/// <param name="Item">Equipment item name from <c>warscape_equipment_items</c>.</param>
/// <param name="Name">Picked record name, or null when unresolved.</param>
/// <param name="Bone">Bone the picked record names by its code, or null when unresolved.</param>
/// <param name="ChoiceCount">How many records matched the item. Zero when unresolved.</param>
/// <param name="Attached">Whether the record was attached to the soldier.</param>
/// <param name="Reason">Stable reason code when not attached; null when attached.</param>
internal sealed record WarscapeEquipmentPick(
    string Slot,
    string Item,
    string? Name,
    uint? Bone,
    int ChoiceCount,
    bool Attached,
    string? Reason);

/// <summary>Rules shared by the equipment resolvers: pick keys, reason codes, and the carried-bone rule.</summary>
internal static class WarscapeEquipmentRules
{
    /// <summary>No equipment record matches the item name.</summary>
    public const string ItemUnresolvedReason = "equipment_item_unresolved";

    /// <summary>The picked record names a bone that does not carry the item.</summary>
    public const string BoneNotCarriedReason = "equipment_bone_not_carried";

    /// <summary>
    /// NAPOLEON only. The unit's variant lists a kind of equipment that its theme slot does not draw (the slot is empty or
    /// does not name it). The kind is reported and never attached.
    /// </summary>
    public const string ChoiceNotInThemeReason = "equipment_choice_not_in_theme";

    private const uint HipsBone = 0;
    private const uint SpineBone = 13;

    /// <summary>The seeded-pick key of one theme item: <c>equipment:{slot}:{item}</c>.</summary>
    public static string PickKey(string slot, string item)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(item);
        return "equipment:" + slot + ":" + item;
    }

    /// <summary>
    /// Whether a non-primary item may attach to this bone. Measured reason: in the bind pose bones 1, 2, 3 sit at the world
    /// origin; in the musket idle and march clips Weapon2 (2) is 0.82 to 0.98 m and bone 3 is 1.3 to 2.0 m from the body;
    /// 29 and 30 are the hands, which carry nothing in these clips beyond the musket. Only 0 (Hips) and 13 (Spine2) are
    /// carried, which is where the measured non-primary items sit on the body.
    /// </summary>
    public static bool IsCarriedBone(uint bone)
    {
        return bone == HipsBone || bone == SpineBone;
    }
}
