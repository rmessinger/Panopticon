using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Logic.Object;

/// <summary>
/// Engine defaults that size a weapon crater from its primary damage. Crater overrides on
/// <see cref="WeaponTemplate"/> take precedence over these rules.
/// </summary>
public sealed class TerrainDeformationSettings
{
    public static TerrainDeformationSettings Default { get; } = new();

    public IReadOnlySet<DamageType> ExplosiveDamageTypes { get; init; } = new HashSet<DamageType>
    {
        DamageType.Explosion,
        DamageType.InfantryMissile,
        DamageType.JetMissiles,
        DamageType.StealthjetMissiles,
        DamageType.AuroraBomb,
        DamageType.LandMine,
    };

    public float RadiusFactor { get; init; } = 0.5f;

    public float DepthFactor { get; init; } = 0.25f;

    /// <summary>One height-lattice cell. Default radii below this produce no crater.</summary>
    public float MinRadius { get; init; } = 3.048f;

    public float MaxRadius { get; init; } = 15f;

    public float MaxDepth { get; init; } = 3f;

    /// <summary>
    /// Returns the crater for a weapon, or null when it makes none. An explicit zero on either
    /// override disables the crater. An explicit override is used as written; the default rule
    /// fills in whichever dimension is not overridden.
    /// </summary>
    public CraterSize? Resolve(WeaponTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);

        if (template.CraterRadius == 0f || template.CraterDepth == 0f)
        {
            return null;
        }

        var radius = template.CraterRadius ?? DefaultRadius(template);
        if (radius is not { } resolvedRadius)
        {
            return null;
        }

        var depth = template.CraterDepth ?? MathF.Min(DepthFactor * resolvedRadius, MaxDepth);
        return new CraterSize(resolvedRadius, depth);
    }

    private float? DefaultRadius(WeaponTemplate template)
    {
        var damageNuggets = template.Nuggets.OfType<DamageNugget>().ToList();
        var primary = damageNuggets.FirstOrDefault();
        if (primary is null || !ExplosiveDamageTypes.Contains(primary.DamageType))
        {
            return null;
        }

        var largestRingRadius = damageNuggets.Max(nugget => nugget.Radius);
        if (largestRingRadius <= 0f)
        {
            return null;
        }

        var radius = MathF.Min(RadiusFactor * largestRingRadius, MaxRadius);
        return radius < MinRadius ? null : radius;
    }
}
