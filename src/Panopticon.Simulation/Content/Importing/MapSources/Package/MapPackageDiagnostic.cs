#nullable enable

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>One manifest schema validation finding. Any diagnostic marks the manifest invalid.</summary>
public sealed record MapPackageDiagnostic(string Code, string Message)
{
    public const string PackageFormat = "package-format";

    public const string PackageVersion = "package-version";

    public const string SchemaVersion = "schema-version";

    public const string MalformedJson = "malformed-json";

    public const string UnknownJsonMember = "unknown-json-member";

    public const string NullComponent = "null-component";

    public const string PathInvalid = "path-invalid";

    public const string DigestInvalid = "digest-invalid";

    public const string ChunkInventory = "chunk-inventory";

    public const string LatticeDimensions = "lattice-dimensions";

    public const string LayerEncoding = "layer-encoding";

    public const string LayerLength = "layer-length";

    public const string LayersConsistency = "layers-consistency";

    public const string PaletteCount = "palette-count";

    public const string PaletteIndex = "palette-index";

    public const string StableIdDuplicate = "stable-id-duplicate";

    public const string RetainedName = "retained-name";

    public const string RetainedVersion = "retained-version";

    public const string RetainedLength = "retained-length";

    public const string QuantityFinite = "quantity-finite";

    public const string QuantityUnitFrame = "quantity-unit-frame";

    public const string PropertyType = "property-type";

    public const string ResourceLimitExceeded = "resource-limit-exceeded";

    public const string ResourceLimit = ResourceLimitExceeded;

    public const string DiagnosticCapExceeded = "diagnostic-cap-exceeded";

    public const string DiagnosticCap = DiagnosticCapExceeded;

    public const string RetainedNameDuplicate = "retained-name-duplicate";

    public const string RetainedDuplicate = RetainedNameDuplicate;

    public const string CompanionNameDuplicate = "companion-name-duplicate";

    public const string CompanionDuplicate = CompanionNameDuplicate;

    public const string IdentitySourceKind = "identity-source-kind";

    public const string SourceKind = IdentitySourceKind;

    public const string NodataPolicy = "nodata-policy";

    public const string VectorLayer = "vector-layer";

    public const string BuildingLayer = "building-layer";

    public const string TerrainOverlays = "terrain-overlay";

    /// <summary>Retained generated lattice dimensions or border no longer match the document.</summary>
    public const string RetainedLatticeMismatch = "retained-lattice-mismatch";

    /// <summary>Retained generated chunks no longer cover the rebuilt lattice chunk inventory.</summary>
    public const string RetainedChunkInventory = "retained-chunk-inventory";

    /// <summary>Editor texture tiles changed since capture; retained chunk materials would go stale.</summary>
    public const string RetainedMaterialsConflict = "retained-materials-conflict";

    /// <summary>Editor impassability changed since capture; retained chunk masks would go stale.</summary>
    public const string RetainedMasksConflict = "retained-masks-conflict";

    /// <summary>Heights under a retained building footprint changed since capture; buildings would go stale.</summary>
    public const string RetainedBuildingsHeightConflict = "retained-buildings-height-conflict";

    /// <summary>An editor waypoint object is named like a retained mapped waypoint; re-emitting both would collide.</summary>
    public const string RetainedWaypointsConflict = "retained-waypoints-conflict";

    public override string ToString() => $"{Code}: {Message}";
}
