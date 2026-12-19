using System;

namespace Panopticon.FX;

/// <summary>
/// The stock MortarDebris burst is sized for roughly a 15 m scorch blast. At full size it reads too
/// large over a crater and at half size too small, so a 15 m crater plays it at <see cref="SizeFactor"/>.
/// </summary>
internal static class CraterEjectaBurstSettings
{
    public const string DebrisTemplateName = "MortarDebris";
    public const string DustTemplateName = "MortarDust";
    public const float ReferenceRadius = 15f;
    public const float SizeFactor = 0.7f;
    public const float MinScale = 0.35f;
    public const float MaxScale = 1.4f;

    public static float ScaleFor(float radius) =>
        Math.Clamp(SizeFactor * radius / ReferenceRadius, MinScale, MaxScale);
}
