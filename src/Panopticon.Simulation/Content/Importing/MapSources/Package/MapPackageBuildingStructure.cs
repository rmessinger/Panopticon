#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>Strict-JSON structure object of a building (document version 3). Enum-valued fields are stored by name.</summary>
public sealed record MapPackageBuildingStructure(
    int StoreyCount,
    double StoreyHeight,
    double CellSize,
    string MaterialClass,
    string MaterialRule,
    IReadOnlyList<MapPackageBuildingSection> Sections,
    IReadOnlyList<MapPackageBuildingStructureElement> Elements)
{
    public static MapPackageBuildingStructure FromModel(BuildingStructure structure) =>
        new(
            structure.StoreyCount,
            structure.StoreyHeight,
            structure.CellSize,
            structure.MaterialClass.ToString(),
            structure.MaterialRule,
            structure.Sections.Select(MapPackageBuildingSection.FromModel).ToArray(),
            structure.Elements.Select(MapPackageBuildingStructureElement.FromModel).ToArray());

    public BuildingStructure ToModel() =>
        new(
            StoreyCount,
            StoreyHeight,
            CellSize,
            ParseEnum<BuildingMaterialClass>(MaterialClass, "materialClass"),
            MaterialRule,
            Sections.Select(section => section.ToModel()).ToArray(),
            Elements.Select(element => element.ToModel()).ToArray());

    internal static TEnum ParseEnum<TEnum>(string? name, string field)
        where TEnum : struct, Enum
    {
        if (name is null || !Enum.TryParse<TEnum>(name, ignoreCase: false, out var value) || !Enum.IsDefined(value))
        {
            throw new FormatException($"Building structure field '{field}' value '{name}' is not a known {typeof(TEnum).Name}.");
        }

        return value;
    }
}
