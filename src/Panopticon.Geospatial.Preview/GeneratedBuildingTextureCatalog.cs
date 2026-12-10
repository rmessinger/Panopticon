using System.Collections.Generic;

namespace Panopticon.Geospatial.Preview;

internal sealed record GeneratedBuildingTextureCatalog(
    string License,
    IReadOnlyList<GeneratedBuildingTextureCatalogMaterial> Materials,
    GeneratedBuildingTextureCatalogKit? Kit = null);

internal sealed record GeneratedBuildingTextureCatalogKit(
    string Slug,
    string Name,
    string PageUrl,
    string License,
    string ZipSha256,
    int SheetSizePx,
    IReadOnlyDictionary<string, string> Files,
    IReadOnlyDictionary<string, IReadOnlyList<int>> CellsPx);

internal sealed record GeneratedBuildingTextureCatalogMaterial(
    string AssetId,
    string Role,
    GeneratedBuildingTextureCatalogMaps Maps,
    double TileSizeMeters,
    string Url);

internal sealed record GeneratedBuildingTextureCatalogMaps(
    string Basecolor);
