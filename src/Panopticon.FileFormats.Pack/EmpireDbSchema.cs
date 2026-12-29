using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Schemas for the EMPIRE: TOTAL WAR DB tables.
///
/// Column names, order, types, and table versions are ported from the RPFM schema_emp.ron schema
/// (github.com/Frodo45127/rpfm-schemas at commit 342e5aba0b09c0175b0c7c54ae302df97d7a86bf, MIT License, Copyright (c)
/// 2020 Ismael Gutiérrez González); see RPFM-NOTICE.md. The column lists were checked against the installed tables:
/// each decodes to the exact end of the table.
/// </summary>
public static class EmpireDbSchema
{
    /// <summary>Campaign and battle identity of a unit, keyed by <c>key</c>. Version 2.</summary>
    public static DbSchema Units { get; } = new("units_tables", 2, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("on_screen_name", DbColumnType.StringU16), new("category", DbColumnType.StringU16), new("class", DbColumnType.StringU16),
        new("multiplayer_cost", DbColumnType.Int32), new("multiplayer_late_cost", DbColumnType.Int32), new("create_time", DbColumnType.Int32), new("create_cost", DbColumnType.Int32),
        new("upkeep_cost", DbColumnType.Int32), new("campaign_action_points", DbColumnType.Int32), new("voice", DbColumnType.OptionalStringU16), new("icon_name", DbColumnType.StringU16),
        new("info_pic", DbColumnType.StringU16), new("unit_description_text", DbColumnType.StringU16), new("region_unit_resource", DbColumnType.OptionalStringU16), new("total_cap", DbColumnType.Int32),
        new("multiplayer_category", DbColumnType.StringU16), new("mp_available_early", DbColumnType.Boolean), new("mp_available_middle", DbColumnType.Boolean), new("mp_available_late", DbColumnType.Boolean),
        new("prestige", DbColumnType.Int32), new("armed_citizenry", DbColumnType.Boolean), new("total_cap_mp", DbColumnType.Int32),
    });

    /// <summary>Land battle stats, keyed by the <c>units</c> key. Holds the man and mount entities, animation tables, and equipment theme. Version 1.</summary>
    public static DbSchema UnitStatsLand { get; } = new("unit_stats_land_tables", 1, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("men", DbColumnType.Int32), new("horse", DbColumnType.Int32), new("guns", DbColumnType.Int32),
        new("officer", DbColumnType.StringU16), new("musician", DbColumnType.OptionalStringU16), new("standard_bearer", DbColumnType.OptionalStringU16), new("soldier_model", DbColumnType.StringU16),
        new("man_entity", DbColumnType.StringU16), new("man_animations_table", DbColumnType.StringU16), new("equipment_theme", DbColumnType.StringU16), new("armour", DbColumnType.Int32),
        new("armour_audio", DbColumnType.StringU16), new("man_health", DbColumnType.Int32), new("mount_model", DbColumnType.OptionalStringU16), new("mount_entity", DbColumnType.OptionalStringU16),
        new("mount_animations_table", DbColumnType.OptionalStringU16), new("mount_armour", DbColumnType.StringU16), new("mount_health", DbColumnType.StringU16), new("articulated_entity", DbColumnType.OptionalStringU16),
        new("ammo_caisson_entity", DbColumnType.OptionalStringU16), new("ammo_caisson_model", DbColumnType.OptionalStringU16), new("artillery_model", DbColumnType.OptionalStringU16), new("siege_gun", DbColumnType.Boolean),
        new("gun_type", DbColumnType.OptionalStringU16), new("primary_missile_weapon", DbColumnType.OptionalStringU16), new("core_marksmanship", DbColumnType.Int32), new("core_loading_skill", DbColumnType.Int32),
        new("primary_missile_attack", DbColumnType.StringU16), new("firing_mechanism", DbColumnType.StringU16), new("default_missile_type", DbColumnType.OptionalStringU16), new("ammo", DbColumnType.Int32),
        new("skeleton_missile", DbColumnType.OptionalStringU16), new("melee_weapon_type", DbColumnType.StringU16), new("melee_attack", DbColumnType.Int32), new("charge_bonus", DbColumnType.Int32),
        new("melee_defense", DbColumnType.Int32), new("shield_bonus", DbColumnType.Int32), new("skeleton_melee", DbColumnType.StringU16), new("pistols", DbColumnType.StringU16),
        new("unit_drill_set", DbColumnType.StringU16), new("unit_training_level", DbColumnType.StringU16), new("morale", DbColumnType.Int32), new("rank_depth", DbColumnType.Int32),
        new("close_formation_spacing_horizontal", DbColumnType.Single), new("close_formation_spacing_vertical", DbColumnType.Single), new("loose_formation_spacing_horizontal", DbColumnType.Single), new("loose_formation_spacing_vertical", DbColumnType.Single),
        new("dismounted_close_formation_spacing_horizontal", DbColumnType.Single), new("dismounted_close_formation_spacing_vertical", DbColumnType.Single), new("base_density", DbColumnType.Single), new("melee_bonus_vs_cavalry", DbColumnType.Int32),
        new("grenades", DbColumnType.Boolean), new("skirmish", DbColumnType.Boolean), new("guard_mode", DbColumnType.Boolean), new("can_dismount", DbColumnType.Boolean),
        new("can_place_stakes", DbColumnType.Boolean), new("cannot_run", DbColumnType.Boolean), new("can_rally", DbColumnType.Boolean), new("hide_medium_woodland", DbColumnType.Boolean),
        new("hide_scrub", DbColumnType.Boolean), new("hide_long_grass", DbColumnType.Boolean), new("hide_buildings", DbColumnType.Boolean), new("can_stalk", DbColumnType.Boolean),
        new("can_snipe", DbColumnType.Boolean), new("does_fire_mounted_by_default", DbColumnType.Boolean), new("tree_spot_distance", DbColumnType.Single), new("scrub_spot_distance", DbColumnType.Single),
        new("long_grass_spot_distance", DbColumnType.Single), new("campmap_stealth", DbColumnType.Boolean), new("campmap_policing_bonus", DbColumnType.Boolean), new("disciplined", DbColumnType.Boolean),
        new("impetuous", DbColumnType.Boolean), new("scares_horses", DbColumnType.Boolean), new("scares_enemies", DbColumnType.Boolean), new("inspire", DbColumnType.Boolean),
        new("fatigue_resistance", DbColumnType.Boolean), new("siege_ladders", DbColumnType.Boolean), new("heat_resistance", DbColumnType.Boolean), new("cold_resistance", DbColumnType.Boolean),
        new("can_do_formed_attack", DbColumnType.Boolean), new("pike_wall", DbColumnType.Boolean), new("pike_square", DbColumnType.Boolean), new("can_fire_mounted_whilst_moving", DbColumnType.Boolean),
    });

    /// <summary>Warscape animated model per key: texture filename base and category. Version 0.</summary>
    public static DbSchema WarscapeAnimated { get; } = new("warscape_animated_tables", 0, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("texture_filename_base", DbColumnType.StringU16), new("category", DbColumnType.StringU16),
    });

    /// <summary>Warscape animated level-of-detail files per key, with the range at which each applies. Version 0.</summary>
    public static DbSchema WarscapeAnimatedLod { get; } = new("warscape_animated_lod_tables", 0, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("filename", DbColumnType.StringU16), new("range", DbColumnType.Single), new("animated", DbColumnType.StringU16),
    });

    /// <summary>Equipment key per equipment item. Version 0.</summary>
    public static DbSchema WarscapeEquipmentItems { get; } = new("warscape_equipment_items_tables", 0, new DbColumn[]
    {
        new("equipment_item", DbColumnType.StringU16), new("equipment_key", DbColumnType.StringU16),
    });

    /// <summary>Primary, secondary, defensive, ambient, and personal equipment items per equipment theme. Version 0.</summary>
    public static DbSchema WarscapeEquipmentThemes { get; } = new("warscape_equipment_themes_tables", 0, new DbColumn[]
    {
        new("theme", DbColumnType.StringU16), new("primary_weapon", DbColumnType.OptionalStringU16), new("secondary_weapon", DbColumnType.OptionalStringU16), new("defensive", DbColumnType.OptionalStringU16),
        new("ambient", DbColumnType.OptionalStringU16), new("personal", DbColumnType.OptionalStringU16),
    });

    /// <summary>Reference pose file and root node per key. Version 0.</summary>
    public static DbSchema AnimReferencePoses { get; } = new("anim_reference_poses_tables", 0, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("path", DbColumnType.StringU16), new("root_node", DbColumnType.StringU16),
    });

    /// <summary>Artillery piece per <c>gun_type</c>: model, animation table, destruction pair, and engine type. Version 0.</summary>
    public static DbSchema GunTypes { get; } = new("gun_types_tables", 0, new DbColumn[]
    {
        new("gun_type", DbColumnType.StringU16), new("battle_entity", DbColumnType.StringU16), new("model", DbColumnType.StringU16), new("gun_animations_table", DbColumnType.StringU16),
        new("equipment_table", DbColumnType.StringU16), new("destroyed_model", DbColumnType.StringU16), new("destruction_animation", DbColumnType.StringU16), new("engine_type", DbColumnType.StringU16),
    });

    /// <summary>Movement and shape of a man, horse, or artillery entity, keyed by the <c>man_entity</c> or <c>mount_entity</c> value of <c>unit_stats_land</c>. Version 0.</summary>
    public static DbSchema BattleEntities { get; } = new("battle_entities_tables", 0, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("class_validation", DbColumnType.StringU16), new("type", DbColumnType.StringU16), new("walk_speed", DbColumnType.Single),
        new("run_speed", DbColumnType.Single), new("acceleration", DbColumnType.Single), new("deceleration", DbColumnType.Single), new("charge_speed", DbColumnType.Single),
        new("crawl_speed", DbColumnType.Single), new("charge_distance_commence_run", DbColumnType.Single), new("charge_distance_adopt_charge_pose", DbColumnType.Single), new("charge_distance_pick_target", DbColumnType.Single),
        new("radius", DbColumnType.Single), new("shape", DbColumnType.StringU16), new("radii_ratio", DbColumnType.Single), new("mass", DbColumnType.Single),
        new("height", DbColumnType.Single), new("fire_arc_close", DbColumnType.Single), new("fire_arc_loose", DbColumnType.Single), new("turn_speed", DbColumnType.Single),
        new("hit_points", DbColumnType.Int32),
    });

    /// <summary>
    /// Faction identity and colours, keyed by <c>key</c>. Version 1. The 45 binary columns are listed in the order the
    /// installed table decodes to its exact end; the two trailing localised fields of the RPFM definition are not stored.
    /// </summary>
    public static DbSchema Factions { get; } = new("factions_tables", 1, new DbColumn[]
    {
        new("key", DbColumnType.StringU16), new("index", DbColumnType.Int32), new("subculture", DbColumnType.StringU16), new("category", DbColumnType.StringU16),
        new("screen_name", DbColumnType.StringU16), new("screen_adjective", DbColumnType.StringU16), new("name_group", DbColumnType.StringU16), new("skin", DbColumnType.StringU16),
        new("ui_skin", DbColumnType.OptionalStringU16), new("is_rebel", DbColumnType.Boolean), new("mp_available", DbColumnType.Boolean), new("mp_available_naval", DbColumnType.Boolean),
        new("icon_path_units", DbColumnType.StringU16), new("flags_path", DbColumnType.StringU16), new("republican_flag_path", DbColumnType.OptionalStringU16), new("same_gov_type_revolution_flag_path", DbColumnType.OptionalStringU16),
        new("primary_colour_r", DbColumnType.Single), new("primary_colour_g", DbColumnType.Single), new("primary_colour_b", DbColumnType.Single),
        new("alt_primary_colour_r", DbColumnType.Single), new("alt_primary_colour_g", DbColumnType.Single), new("alt_primary_colour_b", DbColumnType.Single),
        new("secondary_colour_r", DbColumnType.Single), new("secondary_colour_g", DbColumnType.Single), new("secondary_colour_b", DbColumnType.Single),
        new("alt_secondary_colour_r", DbColumnType.Single), new("alt_secondary_colour_g", DbColumnType.Single), new("alt_secondary_colour_b", DbColumnType.Single),
        new("uniform_colour_r", DbColumnType.Single), new("uniform_colour_g", DbColumnType.Single), new("uniform_colour_b", DbColumnType.Single),
        new("alt_uniform_colour_r", DbColumnType.Single), new("alt_uniform_colour_g", DbColumnType.Single), new("alt_uniform_colour_b", DbColumnType.Single),
        new("military_group", DbColumnType.StringU16), new("settler_rebellion_faction", DbColumnType.OptionalStringU16),
        new("rebel_colour_r", DbColumnType.Single), new("rebel_colour_g", DbColumnType.Single), new("rebel_colour_b", DbColumnType.Single),
        new("movie_death_event", DbColumnType.OptionalStringU16), new("audio_faction_string", DbColumnType.StringU16),
        new("mp_use_republic_early", DbColumnType.Boolean), new("mp_use_republic_late", DbColumnType.Boolean),
        new("unit_regiment_name_group", DbColumnType.StringU16), new("ship_name_group", DbColumnType.StringU16),
    });

    /// <summary>The schemas keyed by the <c>db\&lt;name&gt;</c> directory that holds the table files.</summary>
    public static IReadOnlyDictionary<string, DbSchema> Tables { get; } = new Dictionary<string, DbSchema>(StringComparer.Ordinal)
    {
        ["units_tables"] = Units,
        ["unit_stats_land_tables"] = UnitStatsLand,
        ["warscape_animated_tables"] = WarscapeAnimated,
        ["warscape_animated_lod_tables"] = WarscapeAnimatedLod,
        ["warscape_equipment_items_tables"] = WarscapeEquipmentItems,
        ["warscape_equipment_themes_tables"] = WarscapeEquipmentThemes,
        ["anim_reference_poses_tables"] = AnimReferencePoses,
        ["battle_entities_tables"] = BattleEntities,
        ["gun_types_tables"] = GunTypes,
        ["factions_tables"] = Factions,
    };

    /// <summary>Returns the schema for the <c>db\&lt;name&gt;</c> directory <paramref name="tableName"/>, for example <c>units_tables</c>.</summary>
    /// <returns>True and the schema when the directory is one of the 9 tables; false otherwise.</returns>
    public static bool TryGet(string tableName, [MaybeNullWhen(false)] out DbSchema schema)
    {
        ArgumentNullException.ThrowIfNull(tableName);
        return Tables.TryGetValue(tableName, out schema);
    }
}
