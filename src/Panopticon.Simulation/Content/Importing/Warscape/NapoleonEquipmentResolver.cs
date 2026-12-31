#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>One part of an equipment library and the library file it was read from.</summary>
internal sealed record NapoleonLibraryPart(string Library, WarscapeEquipmentLibraryPart Part);

/// <summary>
/// One resolved NAPOLEON equipment entry. <see cref="Part"/> is the geometry to attach and is null when no geometry was
/// found. <see cref="Detail"/> is the diagnostic text for an entry that is not attached.
/// </summary>
internal sealed record NapoleonEquipmentResolution(WarscapeEquipmentPick Pick, NapoleonLibraryPart? Part, string Detail);

/// <summary>
/// Resolves the equipment theme of one NAPOLEON unit. The theme decides which item kinds are drawn. The variant's
/// <c>equipment_*</c> slots supply names only. An item takes its variant choice names first and falls back to the library
/// part names. A kind the variant lists that its theme slot does not draw is reported with
/// <see cref="WarscapeEquipmentRules.ChoiceNotInThemeReason"/> and never attached.
/// </summary>
internal static class NapoleonEquipmentResolver
{
    /// <summary>Library of the first equipment part file. Its parts use the <c>texture</c> set.</summary>
    public const string LibraryMesh = "variantmodels/equipment/mesh.variant_part_mesh";

    /// <summary>Library of the second equipment part file. Its parts use the <c>texture2</c> set.</summary>
    public const string LibraryMesh2 = "variantmodels/equipment/mesh2.variant_part_mesh";

    private const string PrimaryWeaponSlot = "primary_weapon";
    private const string PrimaryVariantSlot = "equipment_primary_weapon";
    private const string VariantPrefix = "equipment_";
    private const string RecordPrefix = "rigid_equip_";
    private const string LodSuffix = "_lod1";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>
    /// Texture set of a library, <c>texture</c> for mesh and <c>texture2</c> for mesh2. Inferred from the UV fit of the parts,
    /// not stated by the data.
    /// </summary>
    public static string TextureStem(string library)
    {
        ArgumentNullException.ThrowIfNull(library);
        return string.Equals(library, LibraryMesh2, StringComparison.Ordinal) ? "texture2" : "texture";
    }

    /// <summary>Diffuse file of a library's texture set, under <c>variantmodels/equipment/</c>.</summary>
    public static string DiffuseFor(string library)
    {
        return "variantmodels/equipment/" + TextureStem(library) + "_diffuse.dds";
    }

    /// <summary>
    /// One entry per (theme slot, item) for every theme slot except the primary weapon, in <see cref="WarscapeUnitBinding.Equipment"/>
    /// order, followed by one entry per kind the variant lists that the theme does not draw. <paramref name="parts"/> holds the
    /// parts of both libraries, mesh first. A unit's variant may be null; then no variant names exist.
    /// </summary>
    public static IReadOnlyList<NapoleonEquipmentResolution> Resolve(
        WarscapeUnitBinding binding,
        IReadOnlyList<NapoleonLibraryPart> parts,
        int seed,
        int soldierIndex)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(parts);

        var variantSlots = binding.Variant?.Slots ?? Array.Empty<VariantSlotBinding>();
        var result = new List<NapoleonEquipmentResolution>();
        foreach (var slot in binding.Equipment)
        {
            if (string.Equals(slot.Slot, PrimaryWeaponSlot, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var item in slot.ItemNames)
            {
                result.Add(ResolveItem(binding, slot.Slot, item, parts, seed, soldierIndex, variantSlots));
            }
        }

        result.AddRange(ListedKinds(binding, variantSlots));
        return result;
    }

    /// <summary>The kind of a variant choice name: the name without <c>rigid_equip_</c> and trailing digits.</summary>
    public static string KindOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var stripped = name.StartsWith(RecordPrefix, StringComparison.OrdinalIgnoreCase) ? name[RecordPrefix.Length..] : name;
        return Regex.Replace(stripped, "[0-9]+$", string.Empty, RegexOptions.CultureInvariant);
    }

    private static NapoleonEquipmentResolution ResolveItem(
        WarscapeUnitBinding binding,
        string slot,
        string item,
        IReadOnlyList<NapoleonLibraryPart> parts,
        int seed,
        int soldierIndex,
        IReadOnlyList<VariantSlotBinding> variantSlots)
    {
        var namePattern = new Regex("^" + Regex.Escape(RecordPrefix + item) + "[0-9]*$", Options);
        var libraryPattern = new Regex("^" + Regex.Escape(RecordPrefix + item) + "[0-9]*" + Regex.Escape(LodSuffix) + "$", Options);
        var variantSlot = variantSlots.FirstOrDefault(v => string.Equals(v.Name, VariantPrefix + slot, StringComparison.OrdinalIgnoreCase));

        var pool = variantSlot is null
            ? new List<string>()
            : variantSlot.Choices.Where(c => c.Mesh is null && namePattern.IsMatch(c.Name)).Select(c => c.Name).ToList();
        if (pool.Count == 0)
        {
            pool = parts
                .Where(p => libraryPattern.IsMatch(p.Part.Name))
                .Select(p => p.Part.Name[..^LodSuffix.Length])
                .ToList();
        }

        if (pool.Count == 0)
        {
            return Unresolved(slot, item, 0, $"item '{item}' in slot '{slot}': no variant choice or library part matches '{RecordPrefix}{item}'");
        }

        var chosen = pool[WarscapeVariantSelection.Pick(seed, binding.UnitKey, soldierIndex, WarscapeEquipmentRules.PickKey(slot, item), pool.Count)];
        var partName = chosen + LodSuffix;
        var found = parts.FirstOrDefault(p => string.Equals(p.Part.Name, partName, StringComparison.OrdinalIgnoreCase));
        if (found is null || found.Part.Vertices.Count == 0 || found.Part.Indices.Count == 0)
        {
            return Unresolved(slot, item, pool.Count, $"item '{item}' in slot '{slot}': no part '{partName}' with geometry in the equipment libraries");
        }

        var bone = found.Part.BoneIndex;
        var carried = bone >= 0 && WarscapeEquipmentRules.IsCarriedBone((uint)bone);
        var pick = new WarscapeEquipmentPick(
            slot,
            item,
            partName,
            bone < 0 ? null : (uint)bone,
            pool.Count,
            carried,
            carried ? null : WarscapeEquipmentRules.BoneNotCarriedReason);
        var detail = carried
            ? "attached"
            : $"part '{partName}' in '{found.Library}' names bone {bone}; the bone does not carry the item";
        return new NapoleonEquipmentResolution(pick, found, detail);
    }

    private static NapoleonEquipmentResolution Unresolved(string slot, string item, int count, string detail)
    {
        var pick = new WarscapeEquipmentPick(slot, item, null, null, count, false, WarscapeEquipmentRules.ItemUnresolvedReason);
        return new NapoleonEquipmentResolution(pick, null, detail);
    }

    private static IEnumerable<NapoleonEquipmentResolution> ListedKinds(
        WarscapeUnitBinding binding,
        IReadOnlyList<VariantSlotBinding> variantSlots)
    {
        foreach (var variantSlot in variantSlots)
        {
            if (!variantSlot.Name.StartsWith(VariantPrefix, StringComparison.OrdinalIgnoreCase)
                || string.Equals(variantSlot.Name, PrimaryVariantSlot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var slot = variantSlot.Name[VariantPrefix.Length..];
            var themed = binding.Equipment.FirstOrDefault(e => string.Equals(e.Slot, slot, StringComparison.OrdinalIgnoreCase));
            var groups = variantSlot.Choices
                .Where(c => c.Mesh is null)
                .GroupBy(c => KindOf(c.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                if (themed is not null && themed.ItemNames.Any(i => string.Equals(i, group.Key, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var count = group.Count();
                var reason = themed is null || themed.ItemNames.Count == 0
                    ? $"the theme '{binding.EquipmentTheme}' {slot} slot is empty (the unit carries none)"
                    : $"the theme '{binding.EquipmentTheme}' {slot} slot does not name it";
                var detail = $"kind '{group.Key}' listed by variant slot '{variantSlot.Name}' with {count} choices; not drawn: {reason}";
                var pick = new WarscapeEquipmentPick(slot, group.Key, null, null, count, false, WarscapeEquipmentRules.ChoiceNotInThemeReason);
                yield return new NapoleonEquipmentResolution(pick, null, detail);
            }
        }
    }
}
