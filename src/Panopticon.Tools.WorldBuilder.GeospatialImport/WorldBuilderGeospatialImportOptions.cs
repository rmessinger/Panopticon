using Panopticon.Geospatial.Preview;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>Inputs of one WorldBuilder geospatial import: the same package options as the GeoImport CLI package verb.</summary>
public sealed record WorldBuilderGeospatialImportOptions(
    string ManifestPath,
    string? MapName = null,
    PreviewTextureMap? TextureMap = null,
    IReadOnlyList<GeneratedMapSkirmishSlot>? SkirmishSlots = null);
