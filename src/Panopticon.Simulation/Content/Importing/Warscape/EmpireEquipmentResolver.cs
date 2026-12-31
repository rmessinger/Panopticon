#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>One resolved entry and the index of its picked record in the equipment file, or -1 when unresolved.</summary>
internal sealed record EmpireEquipmentResolution(WarscapeEquipmentPick Pick, int RecordIndex);

/// <summary>
/// Resolves the non-primary theme items of one EMPIRE unit to records of <c>unitmodels/euro_equipment.variant_weighted_mesh</c>.
/// An item matches the records named <c>rigid_equip_&lt;item&gt;NN</c> (ignoring case); there is no fuzzy or prefix matching.
/// The pick is seeded per (unit, soldier, slot, item). The attach rule is in <see cref="WarscapeEquipmentRules"/>.
/// </summary>
internal static class EmpireEquipmentResolver
{
    private const string PrimaryWeaponSlot = "primary_weapon";
    private const string RecordPrefix = "rigid_equip_";

    /// <summary>The record-name rule for one item: <c>^rigid_equip_&lt;item&gt;[0-9]+$</c>, ignoring case.</summary>
    public static Regex RecordPattern(string item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new Regex(
            "^" + Regex.Escape(RecordPrefix + item) + "[0-9]+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// One entry per (slot, item) for every slot except the primary weapon, in <see cref="WarscapeUnitBinding.Equipment"/>
    /// order. The pick uses <see cref="WarscapeUnitBinding.UnitKey"/>, which for the composer's keys is the same text the
    /// primary weapon pick uses.
    /// </summary>
    public static IReadOnlyList<EmpireEquipmentResolution> Resolve(
        WarscapeUnitBinding binding,
        IReadOnlyList<WarscapeWeightedEquipment> records,
        int seed,
        int soldierIndex)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(records);

        var result = new List<EmpireEquipmentResolution>();
        foreach (var slot in binding.Equipment)
        {
            if (string.Equals(slot.Slot, PrimaryWeaponSlot, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var item in slot.ItemNames)
            {
                var pattern = RecordPattern(item);
                var matches = records
                    .Select((record, index) => (Record: record, Index: index))
                    .Where(entry => pattern.IsMatch(entry.Record.Name)
                        && entry.Record.Mesh.Vertices.Count > 0
                        && entry.Record.Mesh.Indices.Count > 0)
                    .ToList();
                if (matches.Count == 0)
                {
                    result.Add(new EmpireEquipmentResolution(
                        new WarscapeEquipmentPick(slot.Slot, item, null, null, 0, false, WarscapeEquipmentRules.ItemUnresolvedReason),
                        -1));
                    continue;
                }

                var key = WarscapeEquipmentRules.PickKey(slot.Slot, item);
                var chosen = matches[WarscapeVariantSelection.Pick(seed, binding.UnitKey, soldierIndex, key, matches.Count)];
                var bone = chosen.Record.Code;
                var carried = WarscapeEquipmentRules.IsCarriedBone(bone);
                result.Add(new EmpireEquipmentResolution(
                    new WarscapeEquipmentPick(
                        slot.Slot,
                        item,
                        chosen.Record.Name,
                        bone,
                        matches.Count,
                        carried,
                        carried ? null : WarscapeEquipmentRules.BoneNotCarriedReason),
                    chosen.Index));
            }
        }

        return result;
    }
}
