using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.Tests.Content.Importing.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Checks the EMPIRE and NAPOLEON binding schemas against synthetic tables built in memory. Install-free.
/// </summary>
public sealed class EmpireDbSchemaTests
{
    private const string SyntheticPath = @"db\synthetic_tables\synthetic";

    [Fact]
    public void EmpireUnitsSchemaHasVersionAndColumnCountOfTheInstalledTable()
    {
        Assert.Equal("units_tables", EmpireDbSchema.Units.TableName);
        Assert.Equal(2, EmpireDbSchema.Units.Version);
        Assert.Equal(23, EmpireDbSchema.Units.Columns.Count);
        Assert.Equal(0, EmpireDbSchema.Units.ColumnIndex("key"));
        Assert.Equal(22, EmpireDbSchema.Units.ColumnIndex("total_cap_mp"));
    }

    [Fact]
    public void EmpireUnitStatsLandSchemaHasVersionAndColumnCountOfTheInstalledTable()
    {
        Assert.Equal("unit_stats_land_tables", EmpireDbSchema.UnitStatsLand.TableName);
        Assert.Equal(1, EmpireDbSchema.UnitStatsLand.Version);
        Assert.Equal(84, EmpireDbSchema.UnitStatsLand.Columns.Count);
        Assert.Equal(DbColumnType.OptionalStringU16, ColumnType(EmpireDbSchema.UnitStatsLand, "mount_entity"));
        Assert.Equal(DbColumnType.Single, ColumnType(EmpireDbSchema.UnitStatsLand, "close_formation_spacing_horizontal"));
    }

    [Fact]
    public void NapoleonUnitsSchemaHasVersionAndColumnCount()
    {
        Assert.Equal("units_tables", NapoleonDbSchema.Units.TableName);
        Assert.Equal(4, NapoleonDbSchema.Units.Version);
        Assert.Equal(25, NapoleonDbSchema.Units.Columns.Count);
        Assert.Equal(DbColumnType.OptionalStringU16, ColumnType(NapoleonDbSchema.Units, "unit_type_icon"));
        Assert.Equal(DbColumnType.Boolean, ColumnType(NapoleonDbSchema.Units, "use_onscreen_name"));
    }

    [Fact]
    public void NapoleonUnitStatsLandSchemaHasVersionAndColumnCount()
    {
        Assert.Equal("unit_stats_land_tables", NapoleonDbSchema.UnitStatsLand.TableName);
        Assert.Equal(5, NapoleonDbSchema.UnitStatsLand.Version);
        Assert.Equal(89, NapoleonDbSchema.UnitStatsLand.Columns.Count);
        Assert.Equal(DbColumnType.Boolean, ColumnType(NapoleonDbSchema.UnitStatsLand, "is_inmune_to_attrition"));
        Assert.Equal(DbColumnType.Boolean, ColumnType(NapoleonDbSchema.UnitStatsLand, "guerrilla_deployment"));
    }

    [Theory]
    [InlineData("units_tables")]
    [InlineData("unit_stats_land_tables")]
    [InlineData("warscape_animated_tables")]
    [InlineData("warscape_animated_lod_tables")]
    [InlineData("warscape_equipment_items_tables")]
    [InlineData("warscape_equipment_themes_tables")]
    [InlineData("anim_reference_poses_tables")]
    [InlineData("battle_entities_tables")]
    public void EveryEmpireSchemaDecodesASyntheticTableToItsExactEnd(string tableName)
    {
        Assert.True(EmpireDbSchema.TryGet(tableName, out var schema));

        AssertDecodesToExactEnd(schema);
    }

    [Theory]
    [InlineData("units_tables")]
    [InlineData("unit_stats_land_tables")]
    [InlineData("warscape_animated_tables")]
    [InlineData("warscape_animated_lod_tables")]
    [InlineData("warscape_equipment_items_tables")]
    [InlineData("warscape_equipment_themes_tables")]
    [InlineData("anim_reference_poses_tables")]
    [InlineData("battle_entities_tables")]
    [InlineData("uniforms_tables")]
    public void EveryNapoleonSchemaDecodesASyntheticTableToItsExactEnd(string tableName)
    {
        Assert.True(NapoleonDbSchema.TryGet(tableName, out var schema));

        AssertDecodesToExactEnd(schema);
    }

    [Fact]
    public void TablesDictionariesHoldEveryTableAndTryGetRejectsOthers()
    {
        Assert.Equal(10, EmpireDbSchema.Tables.Count);
        Assert.Equal(12, NapoleonDbSchema.Tables.Count);
        Assert.Same(EmpireDbSchema.Units, EmpireDbSchema.Tables["units_tables"]);
        Assert.Same(NapoleonDbSchema.Units, NapoleonDbSchema.Tables["units_tables"]);
        Assert.Same(NapoleonDbSchema.Uniforms, NapoleonDbSchema.Tables["uniforms_tables"]);

        Assert.False(EmpireDbSchema.TryGet("uniforms_tables", out _));
        Assert.False(EmpireDbSchema.TryGet("units", out _));
        Assert.False(NapoleonDbSchema.TryGet("missing_tables", out _));
    }

    [Fact]
    public void TruncatedEmpireUnitsTableThrowsInvalidData()
    {
        var schema = EmpireDbSchema.Units;
        var data = SyntheticDbTableBuilder.Build(schema, Rows(schema, 2));
        var truncated = data[..^1];

        Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(truncated), SyntheticPath, schema));
    }

    [Fact]
    public void TruncatedNapoleonUnitStatsLandTableThrowsInvalidData()
    {
        var schema = NapoleonDbSchema.UnitStatsLand;
        var data = SyntheticDbTableBuilder.Build(schema, Rows(schema, 2));
        var truncated = data[..^3];

        Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(truncated), SyntheticPath, schema));
    }

    [Fact]
    public void TableWithTrailingBytesThrowsInvalidData()
    {
        var schema = EmpireDbSchema.UnitStatsLand;
        var data = SyntheticDbTableBuilder.Build(schema, Rows(schema, 1)).Concat(new byte[] { 0 }).ToArray();

        Assert.Throws<InvalidDataException>(() => DbTable.Read(new MemoryStream(data), SyntheticPath, schema));
    }

    [Fact]
    public void WrongVersionThrowsNotSupported()
    {
        var empire = EmpireDbSchema.Units;
        var empireData = SyntheticDbTableBuilder.Build(empire, Rows(empire, 1), SyntheticDbTableBuilder.DefaultGuid, empire.Version + 1);

        Assert.Throws<NotSupportedException>(() => DbTable.Read(new MemoryStream(empireData), SyntheticPath, empire));

        var napoleon = NapoleonDbSchema.UnitStatsLand;
        var napoleonData = SyntheticDbTableBuilder.Build(napoleon, Rows(napoleon, 1), SyntheticDbTableBuilder.DefaultGuid, napoleon.Version - 1);

        Assert.Throws<NotSupportedException>(() => DbTable.Read(new MemoryStream(napoleonData), SyntheticPath, napoleon));
    }

    private static void AssertDecodesToExactEnd(DbSchema schema)
    {
        var rows = Rows(schema, 2);
        var data = SyntheticDbTableBuilder.Build(schema, rows);

        var table = DbTable.Read(new MemoryStream(data), SyntheticPath, schema);

        Assert.Equal(schema.Version, table.Version);
        Assert.Equal(2, table.RowCount);
        Assert.Equal(rows[0], table.Rows[0].Values);
        Assert.Equal(rows[1], table.Rows[1].Values);
    }

    /// <summary>Two rows of default values: the first row fills every optional column, the second leaves them null.</summary>
    private static object?[][] Rows(DbSchema schema, int count)
    {
        var rows = new object?[count][];
        for (var row = 0; row < count; row++)
        {
            rows[row] = schema.Columns.Select(column => DefaultValue(column.Type, row == 0)).ToArray();
        }

        return rows;
    }

    private static object? DefaultValue(DbColumnType type, bool present)
    {
        return type switch
        {
            DbColumnType.Boolean => true,
            DbColumnType.Int32 => 7,
            DbColumnType.Single => 0.5f,
            DbColumnType.StringU16 => "x",
            DbColumnType.OptionalStringU16 => present ? "opt" : null,
            _ => throw new NotSupportedException($"No default value for {type}."),
        };
    }

    private static DbColumnType ColumnType(DbSchema schema, string columnName)
    {
        return schema.Columns[schema.ColumnIndex(columnName)].Type;
    }
}
