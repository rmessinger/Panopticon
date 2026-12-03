using Panopticon.Content.Importing.Maps;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Grid;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Read-only preview facts of one successful import result, for a WorldBuilder confirmation
/// dialog before the candidate is accepted. Derived from the staged document only: the
/// session never takes an active document and the candidate is only handed over by Accept.
/// </summary>
public sealed record GeospatialImportPreviewSummary
{
    private GeospatialImportPreviewSummary(
        int latticeWidth,
        int latticeHeight,
        double extentXGameUnits,
        double extentYGameUnits,
        int chunksX,
        int chunksY,
        int chunkCount,
        int objectCount,
        int waypointCount,
        int errorCount,
        int warningCount,
        bool hasImagery,
        bool hasBuildings,
        IReadOnlyList<string> limitations)
    {
        LatticeWidth = latticeWidth;
        LatticeHeight = latticeHeight;
        ExtentXGameUnits = extentXGameUnits;
        ExtentYGameUnits = extentYGameUnits;
        ChunksX = chunksX;
        ChunksY = chunksY;
        ChunkCount = chunkCount;
        ObjectCount = objectCount;
        EditorVisibleWaypointCount = waypointCount;
        ErrorCount = errorCount;
        WarningCount = warningCount;
        HasImagery = hasImagery;
        HasBuildings = hasBuildings;
        Limitations = limitations;
    }

    /// <summary>Elevation lattice points per axis of the produced document.</summary>
    public int LatticeWidth { get; }

    /// <summary>Elevation lattice points per axis of the produced document.</summary>
    public int LatticeHeight { get; }

    /// <summary>Map extent in game units: (lattice points - 1) * 10.</summary>
    public double ExtentXGameUnits { get; }

    /// <summary>Map extent in game units: (lattice points - 1) * 10.</summary>
    public double ExtentYGameUnits { get; }

    /// <summary>Generated terrain chunks per axis.</summary>
    public int ChunksX { get; }

    /// <summary>Generated terrain chunks per axis.</summary>
    public int ChunksY { get; }

    /// <summary>Generated terrain chunks in total.</summary>
    public int ChunkCount { get; }

    /// <summary>Map objects placed by the import, including waypoints.</summary>
    public int ObjectCount { get; }

    /// <summary>
    /// Named waypoint objects present in the editor model: objects in the document's
    /// ObjectsList whose TypeName equals <c>Panopticon.Scripting.Waypoint.ObjectTypeName</c>
    /// or starts with <c>*Waypoints/</c>. Mapped package waypoints instead become the
    /// WaypointSet of the interchange, which the editor model does not hold, so they stay
    /// out of this count; the converter places waypoint-typed objects only for declared
    /// skirmish slots (AssetReference with Waypoint.ObjectTypeName carrying waypointID and
    /// waypointName), so a map whose only waypoints are mapped KML points reports 0.
    /// </summary>
    public int EditorVisibleWaypointCount { get; }

    /// <summary>Error-severity import diagnostics plus non-cleanup stage diagnostics.</summary>
    public int ErrorCount { get; }

    /// <summary>Warning-severity import diagnostics.</summary>
    public int WarningCount { get; }

    /// <summary>Whether the retained generated content carries imagery layers.</summary>
    public bool HasImagery { get; }

    /// <summary>Whether the retained generated content carries buildings.</summary>
    public bool HasBuildings { get; }

    /// <summary>Converter limitations plus the WorldBuilder retention limitation.</summary>
    public IReadOnlyList<string> Limitations { get; }

    /// <summary>Builds the summary; cancelled and failed results have no preview.</summary>
    public static GeospatialImportPreviewSummary FromResult(WorldBuilderGeospatialImportResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.Success || result.Document is null)
        {
            throw new ArgumentException("A preview summary requires a successful result with a document.", nameof(result));
        }

        var document = result.Document;
        var heights = document.MapFile.HeightMapData;
        var objects = document.MapFile.ObjectsList.Objects;
        var generated = document.PackageContext?.Generated;
        var chunksX = ChunksFor(heights.Width);
        var chunksY = ChunksFor(heights.Height);

        return new GeospatialImportPreviewSummary(
            (int)heights.Width,
            (int)heights.Height,
            (heights.Width - 1) * (double)ChunkLayout.SampleSpacingGameUnits,
            (heights.Height - 1) * (double)ChunkLayout.SampleSpacingGameUnits,
            chunksX,
            chunksY,
            chunksX * chunksY,
            objects.Length,
            objects.Count(obj =>
                obj.TypeName == Panopticon.Scripting.Waypoint.ObjectTypeName
                || obj.TypeName.StartsWith("*Waypoints/", StringComparison.Ordinal)),
            result.ImportDiagnostics.Count(diagnostic => diagnostic.Severity == GeoSeverity.Error)
                + result.Diagnostics.Count(diagnostic => diagnostic.Stage != GeospatialImportStage.Cleanup),
            result.ImportDiagnostics.Count(diagnostic => diagnostic.Severity == GeoSeverity.Warning),
            generated is not null && generated.Chunks.Values.Any(chunk => chunk.Imagery is not null),
            generated?.Buildings is not null,
            result.Limitations);
    }

    private static int ChunksFor(uint latticePoints) =>
        (int)((latticePoints - 1 + MapChunkGeometry.IntervalsPerChunkAxis - 1) / MapChunkGeometry.IntervalsPerChunkAxis);
}
