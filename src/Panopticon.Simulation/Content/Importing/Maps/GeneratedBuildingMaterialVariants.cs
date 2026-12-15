using System;

namespace Panopticon.Content.Importing.Maps;

/// <summary>Material roles and texture tile sizes of the eight generated-building variants (the R3-01 table): variants 0 to 3 are walls, 4 to 7 roofs, each roof variant being its wall variant plus four. One tile is a square of TextureTileMeters; a non-square source image is resampled whole onto it, as in R3-01.</summary>
public static class GeneratedBuildingMaterialVariants
{
    public const int VariantCount = 8;

    // These are the sizes the mesh texture coordinates are generated with, so the converter validates a material set against them.
    public static double TextureTileMeters(int materialVariant)
    {
        ValidateVariant(materialVariant);
        return materialVariant switch
        {
            <= 3 => 2.5,
            4 or 6 => 1.5,
            _ => 1.0,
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
            _ => "roof_clay",
        };
    }

    private static void ValidateVariant(int materialVariant)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(materialVariant);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(materialVariant, VariantCount);
    }
}
