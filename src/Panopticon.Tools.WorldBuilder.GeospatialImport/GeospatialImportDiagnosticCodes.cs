namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>Stable diagnostic codes of the WorldBuilder geospatial import bridge.</summary>
public static class GeospatialImportDiagnosticCodes
{
    /// <summary>Fallback when the importer reports failure with no error diagnostic.</summary>
    public const string ImportFailed = "WB-GEO-IMPORT-001";

    /// <summary>The payload reader returned null with no error diagnostic in the bag.</summary>
    public const string PayloadOpenFailed = "WB-GEO-IMPORT-002";

    /// <summary>Converter diagnostic text without a 'CODE: ' prefix.</summary>
    public const string ConversionFailed = "WB-GEO-IMPORT-003";

    /// <summary>The generated package could not be opened and no typed diagnostic was carried.</summary>
    public const string PackageOpenFailed = "WB-GEO-IMPORT-004";

    /// <summary>A temporary directory could not be removed.</summary>
    public const string CleanupFailed = "WB-GEO-IMPORT-005";

    /// <summary>Cancellation observed at a stage check; no document was produced.</summary>
    public const string Cancelled = "WB-GEO-IMPORT-006";
}
