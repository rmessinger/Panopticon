using System.Collections.Generic;

namespace Panopticon.Geospatial.Preview;

internal sealed record GeneratedBuildingTextureProvenanceKit(
    string Name,
    string Slug,
    string PageUrl,
    string License,
    string ZipSha256,
    string LicenseText,
    int SheetSizePx,
    string Method,
    IReadOnlyList<GeneratedBuildingTextureProvenanceKitTexture> Textures,
    GeneratedBuildingKitPlacementSummary Placement);

internal sealed record GeneratedBuildingTextureProvenanceKitTexture(
    string Name,
    string Role,
    string SourceFile,
    string SourceSha256,
    IReadOnlyList<int> CellPx,
    int Width,
    int Height,
    string Sha256);
