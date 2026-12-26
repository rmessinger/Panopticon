using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Schemas for the THREE KINGDOMS unit-binding tables. Column names, order, types, and versions
/// are ported from the pinned RPFM schema_3k.ron subset; see RPFM-NOTICE.md.
/// </summary>
public static class ThreeKingdomsDbSchema
{
    /// <summary>Campaign and battle unit identity, keyed by <c>unit</c>. Version 42.</summary>
    public static DbSchema MainUnits { get; } = new("main_units_tables", 42, new DbColumn[]
    {
        new("additional_building_requirement", DbColumnType.OptionalStringU8),
        new("campaign_cap", DbColumnType.Int32),
        new("caste", DbColumnType.StringU8),
        new("create_time", DbColumnType.Int32),
        new("can_trade", DbColumnType.Boolean),
        new("land_unit", DbColumnType.StringU8),
        new("multiplayer_cap", DbColumnType.Int32),
        new("multiplayer_cost", DbColumnType.Int32),
        new("naval_unit", DbColumnType.OptionalStringU8),
        new("num_ships", DbColumnType.Int32),
        new("min_men_per_ship", DbColumnType.Int32),
        new("max_men_per_ship", DbColumnType.Int32),
        new("prestige", DbColumnType.Int32),
        new("recruitment_cost", DbColumnType.Int32),
        new("recruitment_movie", DbColumnType.OptionalStringU8),
        new("religion_requirement", DbColumnType.OptionalStringU8),
        new("unit", DbColumnType.StringU8),
        new("upkeep_cost", DbColumnType.Int32),
        new("weight", DbColumnType.OptionalStringU8),
        new("resource_requirement", DbColumnType.OptionalStringU8),
        new("world_leader_only", DbColumnType.Boolean),
        new("is_naval", DbColumnType.Boolean),
        new("special_edition_mask", DbColumnType.Int32),
        new("unique_index", DbColumnType.Int64),
        new("in_encyclopedia", DbColumnType.Boolean),
        new("region_unit_resource_requirement", DbColumnType.OptionalStringU8),
        new("audio_voiceover_culture", DbColumnType.StringU8),
        new("ui_unit_group_land", DbColumnType.StringU8),
        new("ui_unit_group_naval", DbColumnType.StringU8),
        new("tier", DbColumnType.Int32),
        new("is_high_threat", DbColumnType.Boolean),
        new("porthole_camera", DbColumnType.StringU8),
        new("mount", DbColumnType.OptionalStringU8),
        new("unit_scaling", DbColumnType.Boolean),
        new("porthole_composite_scene", DbColumnType.OptionalStringU8),
        new("melee_cp", DbColumnType.Single),
        new("missile_cp", DbColumnType.Single),
        new("can_siege", DbColumnType.Boolean),
        new("audio_voiceover_culture_override", DbColumnType.StringU8),
        new("min_health_fraction", DbColumnType.Single),
        new("restrict_xp_gain_in_campaign", DbColumnType.Boolean),
        new("is_mergeable", DbColumnType.Boolean),
        new("turns_to_muster_to_full_strength", DbColumnType.Int32),
        new("unit_card", DbColumnType.StringU8),
        new("campaign_siege_escalation_percentage_effectiveness", DbColumnType.Single),
        new("voiceover_actor_group", DbColumnType.StringU8),
        new("spawning_health_fraction", DbColumnType.Single),
        new("adc_plays_as_conversation", DbColumnType.Boolean),
    });

    /// <summary>Faction-specific unit appearance and composed entity binding. Version 11.</summary>
    public static DbSchema UnitVariants { get; } = new("unit_variants_tables", 11, new DbColumn[]
    {
        new("faction", DbColumnType.OptionalStringU8),
        new("name", DbColumnType.StringU8),
        new("unit_card", DbColumnType.StringU8),
        new("mount_variant", DbColumnType.OptionalStringU8),
        new("animal_variant", DbColumnType.OptionalStringU8),
        new("man_variant", DbColumnType.StringU8),
        new("composed_entity", DbColumnType.StringU8),
        new("colour_lut_type", DbColumnType.OptionalStringU8),
    });

    /// <summary>Variant mesh definition and scale settings, keyed by <c>variant_name</c>. Version 6.</summary>
    public static DbSchema Variants { get; } = new("variants_tables", 6, new DbColumn[]
    {
        new("variant_name", DbColumnType.StringU8),
        new("tech_folder", DbColumnType.OptionalStringU8),
        new("variant_filename", DbColumnType.OptionalStringU8),
        new("low_poly_filename", DbColumnType.OptionalStringU8),
        new("mount_scale", DbColumnType.Single),
        new("scale", DbColumnType.Single),
        new("scale_variation", DbColumnType.Single),
        new("audio_armour", DbColumnType.OptionalStringU8),
        new("audio_melee_weapon", DbColumnType.OptionalStringU8),
        new("audio_shield", DbColumnType.OptionalStringU8),
    });

    /// <summary>Battle entity and animation bindings, keyed by <c>key</c>. Version 1.</summary>
    public static DbSchema Mens { get; } = new("mens_tables", 1, new DbColumn[]
    {
        new("animation", DbColumnType.StringU8),
        new("battle_entity", DbColumnType.StringU8),
        new("key", DbColumnType.StringU8),
        new("additional_animation", DbColumnType.OptionalStringU8),
    });

    /// <summary>Composed unit entity counts and links to man, mount, and other entities. Version 5.</summary>
    public static DbSchema ComposedEntities { get; } = new("composed_entities_tables", 5, new DbColumn[]
    {
        new("key", DbColumnType.StringU8),
        new("num_animals", DbColumnType.Int32),
        new("num_engines", DbColumnType.Int32),
        new("num_men", DbColumnType.Int32),
        new("num_mounts", DbColumnType.Int32),
        new("are_draughts_mounted", DbColumnType.Boolean),
        new("num_ships", DbColumnType.Int32),
        new("can_be_dismounted", DbColumnType.Boolean),
        new("mount", DbColumnType.OptionalStringU8),
        new("articulated_vehicle", DbColumnType.OptionalStringU8),
        new("engine", DbColumnType.OptionalStringU8),
        new("animal", DbColumnType.OptionalStringU8),
        new("ship", DbColumnType.OptionalStringU8),
        new("personality_type", DbColumnType.StringU8),
        new("man", DbColumnType.OptionalStringU8),
        new("autonomous_rider_group", DbColumnType.OptionalStringU8),
    });

    /// <summary>Schemas keyed by the <c>db\&lt;name&gt;</c> table directory.</summary>
    public static IReadOnlyDictionary<string, DbSchema> Tables { get; } = new Dictionary<string, DbSchema>(StringComparer.Ordinal)
    {
        ["main_units_tables"] = MainUnits,
        ["unit_variants_tables"] = UnitVariants,
        ["variants_tables"] = Variants,
        ["mens_tables"] = Mens,
        ["composed_entities_tables"] = ComposedEntities,
    };

    /// <summary>Returns the supported schema for a table directory name.</summary>
    public static bool TryGet(string tableName, [MaybeNullWhen(false)] out DbSchema schema)
    {
        ArgumentNullException.ThrowIfNull(tableName);
        return Tables.TryGetValue(tableName, out schema);
    }
}
