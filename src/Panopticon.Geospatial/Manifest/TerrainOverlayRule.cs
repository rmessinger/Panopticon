namespace Panopticon.Geospatial.Manifest;

/// <summary>
/// One opt-in terrain overlay rule: every polygon of one source becomes a terrain overlay whose
/// palette material is the value of one feature attribute.
/// </summary>
/// <param name="SourceId">Exact source id whose polygon features become terrain overlays.</param>
/// <param name="MaterialAttribute">
/// Feature attribute naming the blend palette material drawn over the terrain for that polygon.
/// </param>
public sealed record TerrainOverlayRule(string SourceId, string MaterialAttribute);
