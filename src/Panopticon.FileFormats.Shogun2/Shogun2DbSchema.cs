using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Panopticon.FileFormats.Pack;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Column schemas for the SHOGUN 2 DB tables that bind a land unit to its battle entity,
/// animation tables, mount, and unit variant files.
///
/// Column names, order, types, and table versions are ported from the RPFM SHOGUN 2 schema
/// (github.com/Frodo45127/rpfm-schemas, schema_sho2.ron at ddf1dfa, MIT License, Copyright (c)
/// 2020 Ismael Gutiérrez González). Each schema was checked against the installed table: every
/// row decodes and the table ends exactly after the last row. Localised columns are stored in
/// the loc files, not in the table binary, so they are not listed.
/// </summary>
public static class Shogun2DbSchema
{
    /// <summary>Campaign and battle identity of a unit, keyed by <c>key</c>. Version 13.</summary>
    public static DbSchema Units { get; } = new("units_tables", 13, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("on_screen_name", DbColumnType.StringU16), new("category", DbColumnType.StringU16), new("class", DbColumnType.StringU16),
        new("multiplayer_cost", DbColumnType.Int32), new("multiplayer_late_cost", DbColumnType.Int32), new("create_time", DbColumnType.Int32), new("create_cost", DbColumnType.Int32),
        new("upkeep_cost", DbColumnType.Int32), new("campaign_action_points", DbColumnType.Int32), new("voice", DbColumnType.OptionalStringU16), new("icon_name", DbColumnType.StringU16),
        new("info_pic", DbColumnType.StringU16), new("unit_description_text", DbColumnType.StringU16), new("region_unit_resource", DbColumnType.OptionalStringU16), new("total_cap", DbColumnType.Int32),
        new("multiplayer_category", DbColumnType.StringU16), new("mp_available_early", DbColumnType.Boolean), new("mp_available_middle", DbColumnType.Boolean), new("mp_available_late", DbColumnType.Boolean),
        new("prestige", DbColumnType.Int32), new("armed_citizenry", DbColumnType.Boolean), new("total_cap_mp", DbColumnType.Int32), new("unit_type_icon", DbColumnType.OptionalStringU16),
        new("use_onscreen_name", DbColumnType.Boolean), new("unit_caste", DbColumnType.StringU16), new("additional_building_level_requirement", DbColumnType.OptionalStringU16), new("religion_requirement", DbColumnType.OptionalStringU16),
        new("resource_requirement", DbColumnType.OptionalStringU16), new("in_encyclopedia", DbColumnType.Boolean), new("unit_recruited_movie", DbColumnType.OptionalStringU16), new("unique_index", DbColumnType.Int32),
        new("is_male", DbColumnType.Boolean), new("num_audio_VO_variations", DbColumnType.Int32), new("audio_language", DbColumnType.StringU16), new("VO_actor_numbers", DbColumnType.StringU16),
        new("supports_first_person", DbColumnType.Boolean),
    });

    /// <summary>Land battle stats, keyed by the <c>units</c> key. Holds the man and mount entity, animation table, and mount model columns. Version 16.</summary>
    public static DbSchema UnitStatsLand { get; } = new("unit_stats_land_tables", 16, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("men", DbColumnType.Int32), new("horse", DbColumnType.Int32), new("guns", DbColumnType.Int32),
        new("officer", DbColumnType.StringU16), new("musician", DbColumnType.OptionalStringU16), new("standard_bearer", DbColumnType.OptionalStringU16), new("soldier_model", DbColumnType.StringU16),
        new("man_entity", DbColumnType.StringU16), new("man_animations_table", DbColumnType.StringU16), new("equipment_theme", DbColumnType.StringU16), new("armour", DbColumnType.Int32),
        new("armour_audio", DbColumnType.StringU16), new("man_health", DbColumnType.Int32), new("mount_model", DbColumnType.OptionalStringU16), new("mount_entity", DbColumnType.OptionalStringU16),
        new("mount_animations_table", DbColumnType.OptionalStringU16), new("mount_armour", DbColumnType.Int32), new("mount_health", DbColumnType.Int32), new("articulated_entity", DbColumnType.OptionalStringU16),
        new("ammo_caisson_entity", DbColumnType.OptionalStringU16), new("ammo_caisson_model", DbColumnType.OptionalStringU16), new("artillery_model", DbColumnType.OptionalStringU16), new("siege_gun", DbColumnType.Boolean),
        new("gun_type", DbColumnType.OptionalStringU16), new("primary_missile_weapon", DbColumnType.OptionalStringU16), new("core_marksmanship", DbColumnType.Int32), new("core_loading_skill", DbColumnType.Int32),
        new("primary_missile_attack", DbColumnType.StringU16), new("firing_mechanism", DbColumnType.StringU16), new("default_missile_type", DbColumnType.OptionalStringU16), new("ammo", DbColumnType.Int32),
        new("skeleton_missile", DbColumnType.OptionalStringU16), new("melee_weapon_type", DbColumnType.StringU16), new("melee_attack", DbColumnType.Int32), new("charge_bonus", DbColumnType.Int32),
        new("dismounted_melee_attack", DbColumnType.Int32), new("dismounted_charge_bonus", DbColumnType.Int32), new("melee_defence", DbColumnType.Int32), new("shield_bonus", DbColumnType.Int32),
        new("skeleton_melee", DbColumnType.StringU16), new("pistols", DbColumnType.StringU16), new("unit_drill_set", DbColumnType.StringU16), new("unit_training_level", DbColumnType.StringU16),
        new("morale", DbColumnType.Int32), new("rank_depth", DbColumnType.Int32), new("close_formation_spacing_horizontal", DbColumnType.Single), new("close_formation_spacing_vertical", DbColumnType.Single),
        new("loose_formation_spacing_horizontal", DbColumnType.Single), new("loose_formation_spacing_vertical", DbColumnType.Single), new("dismounted_close_formation_spacing_horizontal", DbColumnType.Single), new("dismounted_close_formation_spacing_vertical", DbColumnType.Single),
        new("dismounted_loose_formation_spacing_horizontal", DbColumnType.Single), new("dismounted_loose_formation_spacing_vertical", DbColumnType.Single), new("base_density", DbColumnType.Single), new("melee_bonus_vs_cavalry", DbColumnType.Int32),
        new("grenades", DbColumnType.Boolean), new("skirmish", DbColumnType.Boolean), new("guard_mode", DbColumnType.Boolean), new("can_dismount", DbColumnType.Boolean),
        new("can_place_stakes", DbColumnType.Boolean), new("cannot_run", DbColumnType.Boolean), new("can_rally", DbColumnType.Boolean), new("hide_medium_woodland", DbColumnType.Boolean),
        new("hide_scrub", DbColumnType.Boolean), new("hide_long_grass", DbColumnType.Boolean), new("hide_buildings", DbColumnType.Boolean), new("can_stalk", DbColumnType.Boolean),
        new("can_snipe", DbColumnType.Boolean), new("does_fire_mounted_by_default", DbColumnType.Boolean), new("tree_spot_distance", DbColumnType.Single), new("scrub_spot_distance", DbColumnType.Single),
        new("long_grass_spot_distance", DbColumnType.Single), new("campmap_stealth", DbColumnType.Boolean), new("campmap_policing_bonus", DbColumnType.Boolean), new("disciplined", DbColumnType.Boolean),
        new("impetuous", DbColumnType.Boolean), new("scares_horses", DbColumnType.Boolean), new("fear_effect", DbColumnType.Int32), new("inspire", DbColumnType.Boolean),
        new("fatigue_resistant", DbColumnType.Boolean), new("siege_ladders", DbColumnType.Boolean), new("heat_resistance", DbColumnType.Boolean), new("cold_resistance", DbColumnType.Boolean),
        new("can_do_formed_attack", DbColumnType.Boolean), new("pike_wall", DbColumnType.Boolean), new("pike_square", DbColumnType.Boolean), new("is_immune_to_attrition", DbColumnType.Boolean),
        new("can_fire_mounted_whilst_moving", DbColumnType.Boolean), new("musician_2", DbColumnType.OptionalStringU16), new("ammo_caisson_destroyed_model", DbColumnType.OptionalStringU16), new("ammo_caisson_destruction", DbColumnType.OptionalStringU16),
        new("all_ranks_fire", DbColumnType.Boolean), new("guerrilla_deployment", DbColumnType.Boolean), new("audio_selected", DbColumnType.StringU16), new("audio_retreat", DbColumnType.StringU16),
        new("audio_engaged_in_battle", DbColumnType.StringU16), new("audio_idle", DbColumnType.StringU16), new("audio_enemy_approaching", DbColumnType.StringU16), new("audio_being_charged", DbColumnType.StringU16),
        new("audio_being_flanked", DbColumnType.StringU16), new("audio_wavering", DbColumnType.StringU16), new("can_climb_fast", DbColumnType.Boolean), new("can_fire_at_buildings", DbColumnType.Boolean),
        new("can_fire_at_ground", DbColumnType.Boolean), new("armour_piercing_missile_attack", DbColumnType.Boolean), new("armour_piercing_melee_attack", DbColumnType.Boolean), new("loose_formation", DbColumnType.Boolean),
        new("close_formation_spacing_variation", DbColumnType.Single), new("loose_formation_spacing_variation", DbColumnType.Single), new("dismounted_close_formation_spacing_variation", DbColumnType.Single), new("dismounted_loose_formation_spacing_variation", DbColumnType.Single),
        new("bulletproof", DbColumnType.Boolean),
    });

    /// <summary>Movement and shape of a man, horse, or artillery entity, keyed by the <c>man_entity</c> or <c>mount_entity</c> value of <c>unit_stats_land</c>. Version 0 (no version marker).</summary>
    public static DbSchema BattleEntities { get; } = new("battle_entities_tables", 0, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("class_validation", DbColumnType.StringU16), new("type", DbColumnType.StringU16), new("walk_speed", DbColumnType.Single),
        new("run_speed", DbColumnType.Single), new("acceleration", DbColumnType.Single), new("deceleration", DbColumnType.Single), new("charge_speed", DbColumnType.Single),
        new("crawl_speed", DbColumnType.Single), new("charge_distance_commence_run", DbColumnType.Single), new("charge_distance_adopt_charge_pose", DbColumnType.Single), new("charge_distance_pick_target", DbColumnType.Single),
        new("radius", DbColumnType.Single), new("shape", DbColumnType.StringU16), new("radii_ratio", DbColumnType.Single), new("mass", DbColumnType.Single),
        new("height", DbColumnType.Single), new("fire_arc_close", DbColumnType.Single), new("fire_arc_loose", DbColumnType.Single), new("turn_speed", DbColumnType.Single),
        new("hit_points", DbColumnType.Int32),
    });

    /// <summary>Weighted horse display variants per <c>mount_model</c> of <c>unit_stats_land</c>. Version 0 (no version marker).</summary>
    public static DbSchema MountVariants { get; } = new("mount_variants_tables", 0, new DbColumn[]
    {
        new("mount_key", DbColumnType.StringU16), new("display_key", DbColumnType.StringU16), new("weight", DbColumnType.Single),
    });

    /// <summary>Unit variant files per unit. <c>Unit</c> is a <c>units</c> key, <c>Faction</c> narrows a row to one faction (null is the default row), and the four filename columns name <c>.unit_variant</c> files by role. Version 3.</summary>
    public static DbSchema Uniforms { get; } = new("uniforms_tables", 3, new DbColumn[]
    {
        new("Uniform_Name", DbColumnType.StringU16), new("Faction", DbColumnType.OptionalStringU16), new("Filename", DbColumnType.StringU16), new("Unit", DbColumnType.StringU16),
        new("officer_filename", DbColumnType.OptionalStringU16), new("standard_bearer_filename", DbColumnType.OptionalStringU16), new("musician_filename", DbColumnType.OptionalStringU16), new("imposter_sharing", DbColumnType.OptionalStringU16),
    });

    /// <summary>
    /// Faction colour triples per faction key. Each row holds three sRGB triples (0 to 255) in the order
    /// <c>Colour0</c>, <c>Colour1</c>, <c>Colour2</c>. The slot names are generic: the mapping of slot 0, 1, 2 to
    /// primary, secondary, tertiary (R, G, B in community naming) is inferred from table order, not measured.
    /// The file has no GUID and no version marker, so the version is 0.
    /// </summary>
    public static DbSchema FactionUniformColours { get; } = new("faction_uniform_colours_tables", 0, new DbColumn[]
    {
        new("faction", DbColumnType.StringU16),
        new("Colour0R", DbColumnType.Int32), new("Colour0G", DbColumnType.Int32), new("Colour0B", DbColumnType.Int32),
        new("Colour1R", DbColumnType.Int32), new("Colour1G", DbColumnType.Int32), new("Colour1B", DbColumnType.Int32),
        new("Colour2R", DbColumnType.Int32), new("Colour2G", DbColumnType.Int32), new("Colour2B", DbColumnType.Int32),
    });

    /// <summary>
    /// Faction colour triples per uniform name and role, overriding <c>faction_uniform_colours</c> for that uniform.
    /// <c>faction</c> narrows a row to one faction (null applies to all). Slot naming as in
    /// <see cref="FactionUniformColours"/>. Version 2.
    /// </summary>
    public static DbSchema UniformToFactionColours { get; } = new("uniform_to_faction_colours_tables", 2, new DbColumn[]
    {
        new("uniform_name", DbColumnType.StringU16), new("faction", DbColumnType.OptionalStringU16),
        new("Colour0R", DbColumnType.Int32), new("Colour0G", DbColumnType.Int32), new("Colour0B", DbColumnType.Int32),
        new("Colour1R", DbColumnType.Int32), new("Colour1G", DbColumnType.Int32), new("Colour1B", DbColumnType.Int32),
        new("Colour2R", DbColumnType.Int32), new("Colour2G", DbColumnType.Int32), new("Colour2B", DbColumnType.Int32),
        new("role", DbColumnType.StringU16),
    });

    /// <summary>The schemas keyed by the <c>db\&lt;name&gt;</c> directory that holds the table files.</summary>
    public static IReadOnlyDictionary<string, DbSchema> Tables { get; } = new Dictionary<string, DbSchema>(StringComparer.Ordinal)
    {
        ["units_tables"] = Units,
        ["unit_stats_land_tables"] = UnitStatsLand,
        ["battle_entities_tables"] = BattleEntities,
        ["mount_variants_tables"] = MountVariants,
        ["uniforms_tables"] = Uniforms,
        ["faction_uniform_colours_tables"] = FactionUniformColours,
        ["uniform_to_faction_colours_tables"] = UniformToFactionColours,
    };

    /// <summary>Returns the schema for the <c>db\&lt;name&gt;</c> directory <paramref name="tableName"/>, for example <c>units_tables</c>.</summary>
    /// <returns>True and the schema when the directory is one of the seven tables; false otherwise.</returns>
    public static bool TryGet(string tableName, [MaybeNullWhen(false)] out DbSchema schema)
    {
        ArgumentNullException.ThrowIfNull(tableName);
        return Tables.TryGetValue(tableName, out schema);
    }
}
