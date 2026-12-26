using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsDbSchemaTests
{
    private readonly ITestOutputHelper _output;

    public ThreeKingdomsDbSchemaTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void SchemasMatchPinnedTableVersionsAndColumnTypes()
    {
        AssertSchema(ThreeKingdomsDbSchema.MainUnits, 42,
            ("additional_building_requirement", DbColumnType.OptionalStringU8), ("campaign_cap", DbColumnType.Int32),
            ("caste", DbColumnType.StringU8), ("create_time", DbColumnType.Int32), ("can_trade", DbColumnType.Boolean),
            ("land_unit", DbColumnType.StringU8), ("multiplayer_cap", DbColumnType.Int32), ("multiplayer_cost", DbColumnType.Int32),
            ("naval_unit", DbColumnType.OptionalStringU8), ("num_ships", DbColumnType.Int32), ("min_men_per_ship", DbColumnType.Int32),
            ("max_men_per_ship", DbColumnType.Int32), ("prestige", DbColumnType.Int32), ("recruitment_cost", DbColumnType.Int32),
            ("recruitment_movie", DbColumnType.OptionalStringU8), ("religion_requirement", DbColumnType.OptionalStringU8),
            ("unit", DbColumnType.StringU8), ("upkeep_cost", DbColumnType.Int32), ("weight", DbColumnType.OptionalStringU8),
            ("resource_requirement", DbColumnType.OptionalStringU8), ("world_leader_only", DbColumnType.Boolean),
            ("is_naval", DbColumnType.Boolean), ("special_edition_mask", DbColumnType.Int32), ("unique_index", DbColumnType.Int64),
            ("in_encyclopedia", DbColumnType.Boolean), ("region_unit_resource_requirement", DbColumnType.OptionalStringU8),
            ("audio_voiceover_culture", DbColumnType.StringU8), ("ui_unit_group_land", DbColumnType.StringU8),
            ("ui_unit_group_naval", DbColumnType.StringU8), ("tier", DbColumnType.Int32), ("is_high_threat", DbColumnType.Boolean),
            ("porthole_camera", DbColumnType.StringU8), ("mount", DbColumnType.OptionalStringU8),
            ("unit_scaling", DbColumnType.Boolean), ("porthole_composite_scene", DbColumnType.OptionalStringU8),
            ("melee_cp", DbColumnType.Single), ("missile_cp", DbColumnType.Single), ("can_siege", DbColumnType.Boolean),
            ("audio_voiceover_culture_override", DbColumnType.StringU8), ("min_health_fraction", DbColumnType.Single),
            ("restrict_xp_gain_in_campaign", DbColumnType.Boolean), ("is_mergeable", DbColumnType.Boolean),
            ("turns_to_muster_to_full_strength", DbColumnType.Int32), ("unit_card", DbColumnType.StringU8),
            ("campaign_siege_escalation_percentage_effectiveness", DbColumnType.Single), ("voiceover_actor_group", DbColumnType.StringU8),
            ("spawning_health_fraction", DbColumnType.Single), ("adc_plays_as_conversation", DbColumnType.Boolean));
        AssertSchema(ThreeKingdomsDbSchema.UnitVariants, 11,
            ("faction", DbColumnType.OptionalStringU8), ("name", DbColumnType.StringU8), ("unit_card", DbColumnType.StringU8),
            ("mount_variant", DbColumnType.OptionalStringU8), ("animal_variant", DbColumnType.OptionalStringU8),
            ("man_variant", DbColumnType.StringU8), ("composed_entity", DbColumnType.StringU8),
            ("colour_lut_type", DbColumnType.OptionalStringU8));
        AssertSchema(ThreeKingdomsDbSchema.Variants, 6,
            ("variant_name", DbColumnType.StringU8), ("tech_folder", DbColumnType.OptionalStringU8),
            ("variant_filename", DbColumnType.OptionalStringU8), ("low_poly_filename", DbColumnType.OptionalStringU8),
            ("mount_scale", DbColumnType.Single), ("scale", DbColumnType.Single), ("scale_variation", DbColumnType.Single),
            ("audio_armour", DbColumnType.OptionalStringU8), ("audio_melee_weapon", DbColumnType.OptionalStringU8),
            ("audio_shield", DbColumnType.OptionalStringU8));
        AssertSchema(ThreeKingdomsDbSchema.Mens, 1,
            ("animation", DbColumnType.StringU8), ("battle_entity", DbColumnType.StringU8),
            ("key", DbColumnType.StringU8), ("additional_animation", DbColumnType.OptionalStringU8));
        AssertSchema(ThreeKingdomsDbSchema.ComposedEntities, 5,
            ("key", DbColumnType.StringU8), ("num_animals", DbColumnType.Int32),
            ("num_engines", DbColumnType.Int32), ("num_men", DbColumnType.Int32),
            ("num_mounts", DbColumnType.Int32), ("are_draughts_mounted", DbColumnType.Boolean),
            ("num_ships", DbColumnType.Int32), ("can_be_dismounted", DbColumnType.Boolean),
            ("mount", DbColumnType.OptionalStringU8), ("articulated_vehicle", DbColumnType.OptionalStringU8),
            ("engine", DbColumnType.OptionalStringU8), ("animal", DbColumnType.OptionalStringU8),
            ("ship", DbColumnType.OptionalStringU8), ("personality_type", DbColumnType.StringU8),
            ("man", DbColumnType.OptionalStringU8), ("autonomous_rider_group", DbColumnType.OptionalStringU8));
        Assert.Equal(5, ThreeKingdomsDbSchema.Tables.Count);
        Assert.False(ThreeKingdomsDbSchema.TryGet("land_units_tables", out _));
    }

    [ThreeKingdomsFact]
    public void InstalledTablesDecodeCompletelyWithMeasuredVersionsAndRowCounts()
    {
        var dataDirectory = ThreeKingdomsInstall.GetDataDirectory();
        using var fileSystem = new PackFileSystem(dataDirectory);
        var tables = ThreeKingdomsDbSchema.Tables.Values
            .Select(schema => (Schema: schema, Path: $@"db\{schema.TableName}\data__", Entry: fileSystem.GetFile($@"db\{schema.TableName}\data__")))
            .ToArray();
        foreach (var (schema, path, entry) in tables)
        {
            Assert.NotNull(entry);
            using var stream = entry!.Open();
            var header = new byte[stream.Length];
            stream.ReadExactly(header);
            var versionMarker = header.AsSpan().IndexOf(new byte[] { 0xFC, 0xFD, 0xFE, 0xFF });
            var version = versionMarker >= 0 ? BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(versionMarker + 4, 4)) : 0;
            var countOffset = versionMarker >= 0 ? versionMarker + 9 : 5;
            var declaredRows = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(countOffset, 4));
            _output.WriteLine($"{path}: header version {version}, schema version {schema.Version}, declared rows {declaredRows}, bytes {stream.Length}");
        }

        foreach (var (schema, path, entry) in tables)
        {
            Assert.NotNull(entry);
            using var stream = entry!.Open();
            var table = DbTable.Read(stream, path, schema);
            Assert.Equal(schema.Version, table.Version);
            Assert.Equal(stream.Length, stream.Position);
            _output.WriteLine($"{path}: version {table.Version}, rows {table.RowCount}, columns {schema.Columns.Count}, bytes {stream.Length}");
        }
    }

    private static void AssertSchema(DbSchema schema, int version, params (string Name, DbColumnType Type)[] columns)
    {
        Assert.Equal(version, schema.Version);
        Assert.Equal(columns.Length, schema.Columns.Count);
        Assert.Equal(columns.Select(column => column.Name), schema.Columns.Select(column => column.Name));
        Assert.Equal(columns.Select(column => column.Type), schema.Columns.Select(column => column.Type));
    }
}
