using System;

namespace Panopticon.FX;

/// <summary>
/// The burst plays the stock systems at their authored size for a crater of <see cref="ReferenceRadius"/>
/// and scales with the crater radius down to <see cref="MinScale"/> and up to <see cref="MaxScale"/>.
/// Above <see cref="MaxScale"/> the fastest stock debris is still airborne when its 100-frame lifetime
/// ends, because the burst scale leaves gravity unchanged.
/// </summary>
internal static class CraterEjectaBurstSettings
{
    public const string DebrisTemplateName = "MortarDebris";
    public const string DustTemplateName = "MortarDust";
    // The default maximum weapon crater (TerrainDeformationSettings.MaxRadius). The stock list
    // WeaponFX_BattleshipTargetExplode pairs the burst with a scorch of Radius 15 in legacy units
    // (4.57 m in original scale), not a 15 m blast.
    public const float ReferenceRadius = 15f;
    public const float SizeFactor = 1.0f;
    public const float MinScale = 0.35f;
    public const float MaxScale = 1.5f;

    public static float ScaleFor(float radius) =>
        Math.Clamp(SizeFactor * radius / ReferenceRadius, MinScale, MaxScale);
}
