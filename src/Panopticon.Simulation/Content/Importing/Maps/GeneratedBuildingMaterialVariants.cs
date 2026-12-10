using System;

namespace Panopticon.Content.Importing.Maps;

/// <summary>Material roles and texture tile sizes of the generated-building variants (the R3-01 table): variants 0 to 3 are walls, 4 to 7 roofs, each roof variant being its wall variant plus four, and 8 to 10 the kit details. One tile is a square of TextureTileMeters and a non-square source image is resampled whole onto it, as in R3-01; a kit tile is fitted across each detail quad, so its size is the detail width in metres.</summary>
public static class GeneratedBuildingMaterialVariants
{
    public const int SurfaceVariantCount = 8;
    public const int KitVariantCount = 3;
    public const int VariantCount = SurfaceVariantCount + KitVariantCount;
    public const int KitDoorVariant = SurfaceVariantCount;
    public const int KitWindowVariant = SurfaceVariantCount + 1;
    public const int KitChimneyVariant = SurfaceVariantCount + 2;

    // These are the sizes the mesh texture coordinates are generated with, so the converter validates a material set against them.
    public static double TextureTileMeters(int materialVariant)
    {
        ValidateVariant(materialVariant);
        return materialVariant switch
        {
            <= 3 => 2.5,
            4 or 6 => 1.5,
            5 or 7 or KitDoorVariant or KitWindowVariant => 1.0,
            KitChimneyVariant => 0.6,
        };
    }

    public static string RoleOf(int materialVariant)
    {
        ValidateVariant(materialVariant);
        return materialVariant switch
        {
            0 or 2 => "wall_plaster",
            1 or 3 => "wall_brick",
            4 or 6 => "roof_slate",
            5 or 7 => "roof_clay",
            KitDoorVariant => "kit_door",
            KitWindowVariant => "kit_window",
            KitChimneyVariant => "kit_chimney",
        };
    }

    private static void ValidateVariant(int materialVariant)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(materialVariant);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(materialVariant, VariantCount);
    }
}
