#nullable enable

using System.Collections.Generic;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>Root of buildings.json. Structure is present only in version 3 and names the sidecar that holds it.</summary>
public sealed record MapPackageBuildingDocument(
    int Version,
    IReadOnlyList<MapPackageGeneratedBuilding> Buildings,
    MapPackageBuildingStructureReference? Structure = null);
