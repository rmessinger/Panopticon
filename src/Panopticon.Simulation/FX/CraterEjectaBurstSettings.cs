using System;

namespace Panopticon.FX;

/// <summary>
/// The stock MortarDebris burst is sized for roughly a 15 m scorch blast, so the crater
/// ejecta burst scales with the crater radius over that reference radius, clamped.
/// </summary>
internal static class CraterEjectaBurstSettings
{
    public const string DebrisTemplateName = "MortarDebris";
    public const string DustTemplateName = "MortarDust";
    public const float ReferenceRadius = 15f;
    public const float MinScale = 0.5f;
    public const float MaxScale = 2f;

    public static float ScaleFor(float radius) => Math.Clamp(radius / ReferenceRadius, MinScale, MaxScale);
}
