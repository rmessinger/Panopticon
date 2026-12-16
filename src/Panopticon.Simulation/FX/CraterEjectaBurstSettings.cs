using System;

namespace Panopticon.FX;

/// <summary>
/// The stock MortarDebris burst is sized for roughly a 15 m scorch blast; at that size it reads too
/// large over a crater, so the reference is doubled and a 15 m crater plays the burst at half size.
/// </summary>
internal static class CraterEjectaBurstSettings
{
    public const string DebrisTemplateName = "MortarDebris";
    public const string DustTemplateName = "MortarDust";
    public const float ReferenceRadius = 30f;
    public const float MinScale = 0.25f;
    public const float MaxScale = 1f;

    public static float ScaleFor(float radius) => Math.Clamp(radius / ReferenceRadius, MinScale, MaxScale);
}
