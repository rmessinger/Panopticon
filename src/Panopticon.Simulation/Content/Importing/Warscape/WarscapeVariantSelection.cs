#nullable enable

using System;
using System.Text;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Seeded choice of one option of a unit variant slot. The pick is uniform over the options: the game data stores no
/// selection weights, so the uniform rule is inferred, not measured. Same inputs give the same index in every process.
/// </summary>
internal static class WarscapeVariantSelection
{
    private const uint FnvOffsetBasis = 2166136261;
    private const uint FnvPrime = 16777619;

    /// <summary>
    /// Index in <c>[0, count)</c> for one slot of one soldier. The seed is the FNV-1a 32-bit hash of the UTF-8 text
    /// <c>"{seed}|{unitKey}|{soldierIndex}|{slot}"</c>, with the unit key and slot lowercased (invariant culture).
    /// </summary>
    public static int Pick(int seed, string unitKey, int soldierIndex, string slot, int count)
    {
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentOutOfRangeException.ThrowIfNegative(soldierIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var text = FormattableString.Invariant($"{seed}|{unitKey.ToLowerInvariant()}|{soldierIndex}|{slot.ToLowerInvariant()}");
        var hash = FnvOffsetBasis;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            unchecked
            {
                hash = (hash ^ b) * FnvPrime;
            }
        }

        return new Random(unchecked((int)hash)).Next(count);
    }
}
