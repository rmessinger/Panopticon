using System.Collections.Generic;

namespace Panopticon.Mods.Generals;

/// <summary>
/// Generals values that map generation applies when a caller does not choose its own.
/// Shared Simulation factories take these as explicit arguments.
/// </summary>
public static class GeneralsMapDefaults
{
    /// <summary>Default terrain texture: a Terrain.ini block name.</summary>
    public const string DefaultTextureName = "GrassType1";

    /// <summary>Default skirmish PlayerTemplate names, one player slot each.</summary>
    public static IReadOnlyList<string> DefaultSkirmishFactionTemplateNames { get; } = ["FactionAmerica", "FactionGLA"];

    /// <summary>PlayerTemplate names accepted for skirmish slots.</summary>
    public static IReadOnlyList<string> SupportedSkirmishFactionTemplateNames { get; } = ["FactionAmerica", "FactionChina", "FactionGLA"];

    /// <summary>Default geospatial material-to-texture table, as JSON.</summary>
    public const string DefaultGeospatialTextureMapJson = "{\"grass\":\"GrassType1\",\"dirt\":\"DirtMediumType1\",\"rock\":\"RockType1\",\"sand\":\"SandType1\"}";
}
