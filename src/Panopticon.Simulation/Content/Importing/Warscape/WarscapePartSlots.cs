#nullable enable

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Groups weighted part names into slots. Inferred rule, not stated by the data: a slot is the part name with trailing
/// digits removed, compared case-insensitively. A name with no digits is its own slot.
/// </summary>
internal static class WarscapePartSlots
{
    private static readonly Regex TrailingDigits = new("[0-9]+$", RegexOptions.CultureInvariant);

    /// <summary>The slot key of one part name: lowercase, without trailing digits. An all-digit name keeps its digits.</summary>
    public static string SlotOf(string partName)
    {
        ArgumentNullException.ThrowIfNull(partName);
        var stem = TrailingDigits.Replace(partName, string.Empty);
        return (stem.Length == 0 ? partName : stem).ToLowerInvariant();
    }

    /// <summary>Slots in first-appearance order, each with the indices of its names in list order.</summary>
    public static IReadOnlyList<(string Slot, IReadOnlyList<int> Members)> Group(IReadOnlyList<string> partNames)
    {
        ArgumentNullException.ThrowIfNull(partNames);

        var order = new List<string>();
        var members = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int index = 0; index < partNames.Count; index++)
        {
            var slot = SlotOf(partNames[index]);
            if (!members.TryGetValue(slot, out var list))
            {
                list = [];
                members[slot] = list;
                order.Add(slot);
            }

            list.Add(index);
        }

        var groups = new List<(string Slot, IReadOnlyList<int> Members)>(order.Count);
        foreach (var slot in order)
        {
            groups.Add((slot, members[slot]));
        }

        return groups;
    }
}
