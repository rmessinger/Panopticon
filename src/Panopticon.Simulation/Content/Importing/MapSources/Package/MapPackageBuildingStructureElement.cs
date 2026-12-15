#nullable enable

using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>Strict-JSON structure element. Section is omitted for Foundation.</summary>
public sealed record MapPackageBuildingStructureElement(
    int Id,
    string Kind,
    string? Section,
    int Strength,
    IReadOnlyList<int> SupportedBy)
{
    public static MapPackageBuildingStructureElement FromModel(BuildingStructureElement element) =>
        new(element.Id, element.Kind.ToString(), element.SectionId, element.Strength, element.SupportedBy);

    public BuildingStructureElement ToModel() =>
        new(
            Id,
            MapPackageBuildingStructure.ParseEnum<BuildingElementKind>(Kind, "kind"),
            Section,
            Strength,
            SupportedBy);
}
