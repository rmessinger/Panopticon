using System;

namespace Panopticon.Terrain;

/// <summary>
/// Rules for composing repeated crater excavation and depositing the removed volume as rim and ejecta.
/// Excavation composes as (E^k + p^k)^(1/k) capped at MaxExcavation; the removed volume times EjectaFactor
/// is spread over the ring from RimInnerRadiusFactor to EjectaOuterRadiusFactor times the stamp radius.
/// </summary>
public sealed record TerrainExcavationRules(
    float CompositionExponent = 2f,
    float MaxExcavation = 7.5f,
    float EjectaFactor = 1f,
    float RimInnerRadiusFactor = 0.85f,
    float EjectaOuterRadiusFactor = 2.5f,
    float EdgeNoise = 0.25f,
    float EjectaExposureThickness = 0.25f)
{
    public static TerrainExcavationRules Default { get; } = new();
}
