using System;
using Panopticon.Content.Importing.Maps;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Maps;

public sealed class GeneratedBuildingMaterialVariantsTests
{
    [Fact]
    public void KitRolesAndTileSizesAreDefined()
    {
        Assert.Equal("kit_door", GeneratedBuildingMaterialVariants.RoleOf(GeneratedBuildingMaterialVariants.KitDoorVariant));
        Assert.Equal("kit_window", GeneratedBuildingMaterialVariants.RoleOf(GeneratedBuildingMaterialVariants.KitWindowVariant));
        Assert.Equal("kit_chimney", GeneratedBuildingMaterialVariants.RoleOf(GeneratedBuildingMaterialVariants.KitChimneyVariant));
        Assert.Equal(1.0, GeneratedBuildingMaterialVariants.TextureTileMeters(GeneratedBuildingMaterialVariants.KitDoorVariant));
        Assert.Equal(1.0, GeneratedBuildingMaterialVariants.TextureTileMeters(GeneratedBuildingMaterialVariants.KitWindowVariant));
        Assert.Equal(0.6, GeneratedBuildingMaterialVariants.TextureTileMeters(GeneratedBuildingMaterialVariants.KitChimneyVariant));
    }

    [Fact]
    public void SurfaceRolesAndTilesRemainUnchanged()
    {
        string[] roles = ["wall_plaster", "wall_brick", "wall_plaster", "wall_brick", "roof_slate", "roof_clay", "roof_slate", "roof_clay"];
        double[] tiles = [2.5, 2.5, 2.5, 2.5, 1.5, 1.0, 1.5, 1.0];
        for (var variant = 0; variant < GeneratedBuildingMaterialVariants.SurfaceVariantCount; variant++)
        {
            Assert.Equal(roles[variant], GeneratedBuildingMaterialVariants.RoleOf(variant));
            Assert.Equal(tiles[variant], GeneratedBuildingMaterialVariants.TextureTileMeters(variant));
        }
    }

    [Fact]
    public void VariantCountsIncludeThreeKitRoles()
    {
        Assert.Equal(11, GeneratedBuildingMaterialVariants.VariantCount);
        Assert.Equal(GeneratedBuildingMaterialVariants.SurfaceVariantCount + GeneratedBuildingMaterialVariants.KitVariantCount, GeneratedBuildingMaterialVariants.VariantCount);
    }

    [Fact]
    public void TextureTileMetersRejectsVariantCount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => GeneratedBuildingMaterialVariants.TextureTileMeters(GeneratedBuildingMaterialVariants.VariantCount));
    }
}
