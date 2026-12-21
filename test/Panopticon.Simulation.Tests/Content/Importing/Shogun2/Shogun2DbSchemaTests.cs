using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Checks the SHOGUN 2 binding schemas against the measured installed table shapes. Install-free.
/// </summary>
public sealed class Shogun2DbSchemaTests
{
    [Fact]
    public void SchemasMatchTheMeasuredInstalledShapes()
    {
        AssertShape(Shogun2DbSchema.Units, "units_tables", 13, 37);
        AssertShape(Shogun2DbSchema.UnitStatsLand, "unit_stats_land_tables", 16, 113);
        AssertShape(Shogun2DbSchema.BattleEntities, "battle_entities_tables", 0, 21);
        AssertShape(Shogun2DbSchema.MountVariants, "mount_variants_tables", 0, 3);
        AssertShape(Shogun2DbSchema.Uniforms, "uniforms_tables", 3, 8);

        Assert.Equal(0, Shogun2DbSchema.Units.ColumnIndex("key"));
        Assert.Equal(2, Shogun2DbSchema.Units.ColumnIndex("category"));
        Assert.Equal(3, Shogun2DbSchema.Units.ColumnIndex("class"));
        Assert.Equal(25, Shogun2DbSchema.Units.ColumnIndex("unit_caste"));

        Assert.Equal(0, Shogun2DbSchema.UnitStatsLand.ColumnIndex("key"));
        Assert.Equal(1, Shogun2DbSchema.UnitStatsLand.ColumnIndex("men"));
        Assert.Equal(8, Shogun2DbSchema.UnitStatsLand.ColumnIndex("man_entity"));
        Assert.Equal(9, Shogun2DbSchema.UnitStatsLand.ColumnIndex("man_animations_table"));
        Assert.Equal(14, Shogun2DbSchema.UnitStatsLand.ColumnIndex("mount_model"));
        Assert.Equal(15, Shogun2DbSchema.UnitStatsLand.ColumnIndex("mount_entity"));
        Assert.Equal(16, Shogun2DbSchema.UnitStatsLand.ColumnIndex("mount_animations_table"));

        Assert.Equal(0, Shogun2DbSchema.BattleEntities.ColumnIndex("key"));
        Assert.Equal(1, Shogun2DbSchema.BattleEntities.ColumnIndex("class_validation"));
        Assert.Equal(2, Shogun2DbSchema.BattleEntities.ColumnIndex("type"));

        Assert.Equal(0, Shogun2DbSchema.MountVariants.ColumnIndex("mount_key"));
        Assert.Equal(1, Shogun2DbSchema.MountVariants.ColumnIndex("display_key"));
        Assert.Equal(2, Shogun2DbSchema.MountVariants.ColumnIndex("weight"));

        Assert.Equal(0, Shogun2DbSchema.Uniforms.ColumnIndex("Uniform_Name"));
        Assert.Equal(1, Shogun2DbSchema.Uniforms.ColumnIndex("Faction"));
        Assert.Equal(2, Shogun2DbSchema.Uniforms.ColumnIndex("Filename"));
        Assert.Equal(3, Shogun2DbSchema.Uniforms.ColumnIndex("Unit"));
        Assert.Equal(4, Shogun2DbSchema.Uniforms.ColumnIndex("officer_filename"));
        Assert.Equal(5, Shogun2DbSchema.Uniforms.ColumnIndex("standard_bearer_filename"));
        Assert.Equal(6, Shogun2DbSchema.Uniforms.ColumnIndex("musician_filename"));
        Assert.Equal(7, Shogun2DbSchema.Uniforms.ColumnIndex("imposter_sharing"));

        Assert.Equal(DbColumnType.OptionalStringU16, ColumnType(Shogun2DbSchema.UnitStatsLand, "mount_model"));
        Assert.Equal(DbColumnType.OptionalStringU16, ColumnType(Shogun2DbSchema.UnitStatsLand, "mount_entity"));
        Assert.Equal(DbColumnType.OptionalStringU16, ColumnType(Shogun2DbSchema.UnitStatsLand, "mount_animations_table"));
        Assert.Equal(DbColumnType.OptionalStringU16, ColumnType(Shogun2DbSchema.Uniforms, "Faction"));
        Assert.Equal(DbColumnType.Single, ColumnType(Shogun2DbSchema.MountVariants, "weight"));
        Assert.Equal(DbColumnType.Single, ColumnType(Shogun2DbSchema.BattleEntities, "walk_speed"));
        Assert.Equal(DbColumnType.Int32, ColumnType(Shogun2DbSchema.BattleEntities, "hit_points"));
    }

    [Fact]
    public void TryGetResolvesTableDirectories()
    {
        Assert.True(Shogun2DbSchema.TryGet("units_tables", out var units));
        Assert.Same(Shogun2DbSchema.Units, units);

        Assert.True(Shogun2DbSchema.TryGet("unit_stats_land_tables", out var unitStats));
        Assert.Same(Shogun2DbSchema.UnitStatsLand, unitStats);

        Assert.True(Shogun2DbSchema.TryGet("battle_entities_tables", out var battleEntities));
        Assert.Same(Shogun2DbSchema.BattleEntities, battleEntities);

        Assert.True(Shogun2DbSchema.TryGet("mount_variants_tables", out var mountVariants));
        Assert.Same(Shogun2DbSchema.MountVariants, mountVariants);

        Assert.True(Shogun2DbSchema.TryGet("uniforms_tables", out var uniforms));
        Assert.Same(Shogun2DbSchema.Uniforms, uniforms);

        Assert.False(Shogun2DbSchema.TryGet("units", out _));
        Assert.False(Shogun2DbSchema.TryGet("missing_tables", out _));
    }

    private static void AssertShape(DbSchema schema, string tableName, int version, int columnCount)
    {
        Assert.Equal(tableName, schema.TableName);
        Assert.Equal(version, schema.Version);
        Assert.Equal(columnCount, schema.Columns.Count);
    }

    private static DbColumnType ColumnType(DbSchema schema, string columnName)
    {
        return schema.Columns[schema.ColumnIndex(columnName)].Type;
    }
}
