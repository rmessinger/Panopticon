namespace Panopticon.Geospatial.Preview;

/// <summary>Stable diagnostic codes of the payload-to-package converter.</summary>
public static class GeneratedMapPackageDiagnosticCodes
{
    public const string ChunkReadFailed = "GEO-PKG-001";

    public const string ImageryDecodeFailed = "GEO-PKG-002";

    public const string ImageryDimensionsMismatch = "GEO-PKG-003";

    public const string ImageryOversized = "GEO-PKG-004";

    public const string ChunkCountOverflow = "GEO-PKG-005";

    public const string LatticeAreaOverflow = "GEO-PKG-006";

    public const string FillCountOverflow = "GEO-PKG-007";

    public const string StableIdDeduplicated = "GEO-PKG-008";

    public const string StableIdSourceConflict = "GEO-PKG-009";

    public const string VectorFeatureConflict = "GEO-PKG-010";

    public const string BuildingConflict = "GEO-PKG-011";

    public const string BuildingHeightUnresolved = "GEO-PKG-012";

    public const string BuildingGenerated = "GEO-PKG-013";

    /// <summary>Fatal: terrain samples are non-finite or outside the resident height grid range; no package is written.</summary>
    public const string HeightQuantization = "GEO-PKG-014";

    /// <summary>Informational: count and maximum error of terrain samples quantized to the resident height grid.</summary>
    public const string HeightQuantizationSummary = "GEO-PKG-015";

    /// <summary>Fatal: the palette is empty or a palette entry has no resolvable texture binding; no package is written.</summary>
    public const string BlendTextureUnresolved = "GEO-PKG-016";

    /// <summary>Fatal: the skirmish configuration is invalid (unknown faction, malformed or out-of-map coordinates, duplicate start positions, or no slots); no package is written.</summary>
    public const string SkirmishConfiguration = "GEO-PKG-017";

    /// <summary>Informational: the retained SidesList section and the player start waypoints synthesized from the skirmish configuration.</summary>
    public const string SkirmishSynthesized = "GEO-PKG-018";

    /// <summary>Informational: count of bridge pairs emitted from the bridge rules.</summary>
    public const string BridgePairsEmitted = "GEO-PKG-019";

    /// <summary>Informational: matched features the bridge pass skipped (non-line geometry or multi-segment lines).</summary>
    public const string BridgeFeaturesSkipped = "GEO-PKG-020";

    /// <summary>Fatal: a bridge-matched line feature is degenerate (zero length); no package is written.</summary>
    public const string BridgeLineDegenerate = "GEO-PKG-021";

    /// <summary>Informational: bridge-matched duplicate emissions for source parts already bridged (the first emission kept).</summary>
    public const string BridgeDuplicatesIgnored = "GEO-PKG-022";

    /// <summary>Informational: lattice cells graded so terrain ramps to the bridge deck at each landing (bridge rules opt-in).</summary>
    public const string BridgeLandingGrading = "GEO-PKG-023";

    /// <summary>Informational: bridge pairs whose landings keep their original heights because the runtime plans the approach corridor (supported bridge template).</summary>
    public const string BridgePathPlanHandoff = "GEO-PKG-024";

    public const string WaterFeatureInvalid = "GEO-PKG-025";

    public const string WaterSourceMissing = "GEO-PKG-026";

    public const string WaterFeatureGenerated = "GEO-PKG-027";

    /// <summary>Fatal: a water feature's channel depth is under the 6 game unit shader minimum without a waterDepthJustification; no package is written.</summary>
    public const string WaterDepthTooShallow = "GEO-PKG-028";

    /// <summary>Informational: lattice samples lowered under one water piece by the water-source opt-in, with the realised depth statistics.</summary>
    public const string WaterTerrainCarved = "GEO-PKG-029";

    /// <summary>Fatal: the water channel bed lies below the height origin; lower verticalPolicy.originMeters in the manifest. No package is written.</summary>
    public const string WaterBedBelowOrigin = "GEO-PKG-030";

    /// <summary>Informational: the vertical origin was re-referenced so water channel beds stay at or above zero stored height; world heights are unchanged.</summary>
    public const string WaterOriginShifted = "GEO-PKG-031";

    /// <summary>Fatal: the package bridge opt-in is invalid (blank or unknown bridge source, unverified bridge template, or a template without a source); no package is written.</summary>
    public const string BridgeSelectionInvalid = "GEO-PKG-032";

    /// <summary>Informational: count of native road segments emitted from the road rules, per template.</summary>
    public const string RoadSegmentsEmitted = "GEO-PKG-033";

    /// <summary>Informational: road-matched features skipped (non-line geometry or fewer than two distinct points).</summary>
    public const string RoadFeaturesSkipped = "GEO-PKG-034";

    /// <summary>Fatal: a road rule or a feature's template attribute names an unverified road template; no package is written.</summary>
    public const string RoadTemplateInvalid = "GEO-PKG-035";

    /// <summary>Fatal: the package road opt-in is invalid (blank or unknown road source, unverified road template, or a template without a source); no package is written.</summary>
    public const string RoadSelectionInvalid = "GEO-PKG-036";

    /// <summary>Fatal: the building texture opt-in is invalid; no package is written.</summary>
    public const string BuildingTexturesInvalid = "GEO-PKG-037";

    /// <summary>Informational: count of carried texture files and bindings.</summary>
    public const string BuildingTexturesApplied = "GEO-PKG-038";

    /// <summary>Fatal: the building kit opt-in is invalid (it needs the building-texture opt-in and a kit section in the material directory); no package is written.</summary>
    public const string BuildingKitInvalid = "GEO-PKG-039";

    /// <summary>Informational: counts of placed and skipped kit doors, windows and chimneys.</summary>
    public const string BuildingKitApplied = "GEO-PKG-040";

    /// <summary>Fatal: a terrain overlay feature has no material attribute, names a material outside the palette, has non-finite or invalid geometry, or yields a duplicate overlay ID; no package is written.</summary>
    public const string TerrainOverlayInvalid = "GEO-PKG-041";

    /// <summary>Fatal: the package terrain overlay opt-in is invalid (blank or unknown source, or a source and attribute not given together); no package is written.</summary>
    public const string TerrainOverlaySelectionInvalid = "GEO-PKG-042";

    /// <summary>Informational: count of terrain overlays emitted, per material.</summary>
    public const string TerrainOverlaysEmitted = "GEO-PKG-043";

    /// <summary>Informational: terrain-overlay-matched features skipped (non-polygon geometry or no part inside the playable area).</summary>
    public const string TerrainOverlayFeaturesSkipped = "GEO-PKG-044";

    /// <summary>Fatal: a road feature's width-scale attribute is not a finite number inside the allowed range; no package is written.</summary>
    public const string RoadWidthScaleInvalid = "GEO-PKG-045";

    /// <summary>Informational: a building omitted because one of its parts crosses the map rectangle edge; structures cut by the map edge are not drawn.</summary>
    public const string BuildingEdgeCutOmitted = "GEO-PKG-046";

    /// <summary>Informational: a bridge span omitted because its source line crosses the map rectangle edge; structures cut by the map edge are not drawn.</summary>
    public const string BridgeEdgeCutOmitted = "GEO-PKG-047";

    /// <summary>Informational: a building cut by the map edge is drawn clipped because the import edge-extension decision retains it.</summary>
    public const string BuildingRetainedClipped = "GEO-PKG-048";
}
