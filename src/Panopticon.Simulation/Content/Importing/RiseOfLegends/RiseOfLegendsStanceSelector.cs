#nullable enable

using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Deterministic weighted stance-clip selection over a resolved unit binding,
/// following the stable Shogun2 selection-hash pattern: FNV-1a 32-bit over
/// the UTF-8 bytes of <c>"{seed}|{unitKey}|{stanceName}"</c> seeds one
/// System.Random, and one cumulative double-weight draw picks the clip. The
/// hash never uses string.GetHashCode or Random.Shared, so the same seed,
/// unit, and stance select the same clip across processes and runtimes.
/// Zero-weight choices are never selected; an unknown stance, a stance
/// without choices, or a stance whose weights all vanish fails explicitly
/// instead of picking a substitute. The chosen record is returned as parsed,
/// including a missing animation path; file existence is never probed and
/// clips are never substituted, and the loop count is carried without any
/// duration multiplication.
/// </summary>
internal static class RiseOfLegendsStanceSelector
{
    private const uint FnvOffsetBasis = 2166136261;
    private const uint FnvPrime = 16777619;

    /// <summary>
    /// Picks one ANIM choice of the named stance. The stance name is matched
    /// case-insensitively against the binding's stances, and the hash input
    /// uses the matched stance's canonical name so caller casing cannot
    /// change the draw.
    /// </summary>
    public static RiseOfLegendsStanceChoice SelectClip(RiseOfLegendsUnitBinding binding, string stanceName, int seed)
    {
        ArgumentNullException.ThrowIfNull(binding);

        ArgumentException.ThrowIfNullOrEmpty(stanceName);

        var stance = binding.Stances.FirstOrDefault(candidate => candidate.Name.Equals(stanceName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"Rise of Legends unit '{binding.UnitKey}' has no '{stanceName}' stance; the catalog never substitutes another stance.");
        return SelectChoice(seed, binding.UnitKey, stance);
    }

    private static RiseOfLegendsStanceChoice SelectChoice(int seed, string unitKey, RiseOfLegendsStance stance)
    {
        var total = 0.0;
        foreach (var choice in stance.Choices)
        {
            if (choice.Weight > 0.0)
            {
                total += choice.Weight;
            }
        }

        if (total <= 0.0)
        {
            throw new InvalidOperationException(
                $"Rise of Legends stance '{stance.Name}' carries no positive-weight choice; the catalog never substitutes another clip.");
        }

        var random = new Random(unchecked((int)SelectionHash(seed, unitKey, stance.Name)));
        var target = random.NextDouble() * total;
        var cumulative = 0.0;
        foreach (var choice in stance.Choices)
        {
            if (choice.Weight <= 0.0)
            {
                continue;
            }

            cumulative += choice.Weight;
            if (target < cumulative)
            {
                return choice;
            }
        }

        return stance.Choices.Last(choice => choice.Weight > 0.0);
    }

    /// <summary>FNV-1a 32-bit over the UTF-8 bytes of <c>"{seed}|{unitKey}|{stanceName}"</c>.</summary>
    private static uint SelectionHash(int seed, string unitKey, string stanceName)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{seed}|{unitKey}|{stanceName}");
        var hash = FnvOffsetBasis;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            unchecked
            {
                hash = (hash ^ b) * FnvPrime;
            }
        }

        return hash;
    }
}
