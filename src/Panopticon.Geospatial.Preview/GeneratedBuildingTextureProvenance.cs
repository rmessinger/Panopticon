using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Panopticon.Geospatial.Preview;

internal sealed record GeneratedBuildingTextureProvenance(
    int Version,
    string License,
    string LicenseText,
    GeneratedBuildingTextureConversion Conversion,
    IReadOnlyList<GeneratedBuildingTextureProvenanceTexture> Textures,
    IReadOnlyList<GeneratedBuildingTextureProvenanceBinding> Bindings,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] GeneratedBuildingTextureProvenanceKit? Kit = null);

internal sealed record GeneratedBuildingTextureConversion(
    string Library,
    string LibraryVersion,
    string Method,
    string Output,
    int Size);

internal sealed record GeneratedBuildingTextureProvenanceTexture(
    string Name,
    string Role,
    string AssetId,
    string Url,
    string SourceFile,
    string SourceSha256,
    int SourceWidth,
    int SourceHeight,
    double SourceTileMeters,
    string Sha256);

internal sealed record GeneratedBuildingTextureProvenanceBinding(
    int MaterialVariant,
    string Texture,
    double TileSizeMeters);
