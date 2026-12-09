using System.Collections.Generic;

namespace Panopticon.Geospatial.Preview;

internal sealed record GeneratedBuildingTextureCatalog(
    string License,
    IReadOnlyList<GeneratedBuildingTextureCatalogMaterial> Materials);

internal sealed record GeneratedBuildingTextureCatalogMaterial(
    string AssetId,
    string Role,
    GeneratedBuildingTextureCatalogMaps Maps,
    double TileSizeMeters,
    string Url);

internal sealed record GeneratedBuildingTextureCatalogMaps(
    string Basecolor);
