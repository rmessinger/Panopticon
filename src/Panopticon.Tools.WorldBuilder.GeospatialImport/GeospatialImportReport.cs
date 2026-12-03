using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Typed snapshot of one import attempt bound to the accepted document: diagnostics and
/// limitations as report entries plus the payload-report statistics shaped for display.
/// The report is not package content and does not survive a reload from disk; it belongs
/// to the exact document instance one successful attempt produced.
/// </summary>
public sealed record GeospatialImportReport
{
    private static readonly HashSet<string> ConflictCodes = new(StringComparer.Ordinal)
    {
        GeneratedMapPackageDiagnosticCodes.StableIdSourceConflict,
        GeneratedMapPackageDiagnosticCodes.VectorFeatureConflict,
        GeneratedMapPackageDiagnosticCodes.BuildingConflict,
        GeneratedMapPackageDiagnosticCodes.BridgeLineDegenerate,
    };

    private GeospatialImportReport(
        string mapName,
        IReadOnlyList<GeospatialImportReportEntry> entries,
        IReadOnlyList<string> limitations,
        GeospatialImportSamplingSummary terrainSampling,
        GeospatialImportSamplingSummary? imagerySampling,
        GeospatialImportSamplingSummary? classificationSampling,
        long impassableCellCount,
        long unbuildableCellCount,
        long passabilityRuleApplicationCount,
        long playableForcedCellCount,
        long featureCount,
        float? minHeightGameUnits,
        float? maxHeightGameUnits,
        IReadOnlyList<GeospatialImportValidationCheck> validationChecks,
        string? payloadSha256Hex)
    {
        MapName = mapName;
        Entries = entries.ToArray();
        ErrorCount = entries.Count(entry => entry.Severity == GeospatialImportSeverity.Error);
        WarningCount = entries.Count(entry => entry.Severity == GeospatialImportSeverity.Warning);
        Limitations = limitations.ToArray();
        TerrainSampling = terrainSampling;
        ImagerySampling = imagerySampling;
        ClassificationSampling = classificationSampling;
        ImpassableCellCount = impassableCellCount;
        UnbuildableCellCount = unbuildableCellCount;
        PassabilityRuleApplicationCount = passabilityRuleApplicationCount;
        PlayableForcedCellCount = playableForcedCellCount;
        FeatureCount = featureCount;
        MinHeightGameUnits = minHeightGameUnits;
        MaxHeightGameUnits = maxHeightGameUnits;
        ValidationChecks = validationChecks.ToArray();
        PayloadSha256Hex = payloadSha256Hex;
    }

    /// <summary>The document identity name, or <c>Untitled import</c> when the package carried none.</summary>
    public string MapName { get; }

    /// <summary>Findings in order: Source, Conversion, Blocking, Cleanup.</summary>
    public IReadOnlyList<GeospatialImportReportEntry> Entries { get; }

    public int ErrorCount { get; }

    public int WarningCount { get; }

    /// <summary>Converter limitations plus the WorldBuilder retention limitation.</summary>
    public IReadOnlyList<string> Limitations { get; }

    public GeospatialImportSamplingSummary TerrainSampling { get; }

    public GeospatialImportSamplingSummary? ImagerySampling { get; }

    public GeospatialImportSamplingSummary? ClassificationSampling { get; }

    public long ImpassableCellCount { get; }

    public long UnbuildableCellCount { get; }

    public long PassabilityRuleApplicationCount { get; }

    public long PlayableForcedCellCount { get; }

    public long FeatureCount { get; }

    public float? MinHeightGameUnits { get; }

    public float? MaxHeightGameUnits { get; }

    public IReadOnlyList<GeospatialImportValidationCheck> ValidationChecks { get; }

    /// <summary>SHA-256 of the committed payload bytes; null when the attempt built no payload report.</summary>
    public string? PayloadSha256Hex { get; }

    /// <summary>
    /// Builds the report of one successful import attempt; the result must carry the exact
    /// document instance the report binds to. Nothing is re-run: the payload report is only
    /// read, and when the attempt built none the sampling and mask members are zero,
    /// ValidationChecks is empty, and PayloadSha256Hex is null.
    /// </summary>
    public static GeospatialImportReport FromResult(WorldBuilderGeospatialImportResult result, EditorMap document)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(document);

        if (!result.Success || !ReferenceEquals(result.Document, document))
        {
            throw new ArgumentException(
                "A report binds to the exact document instance one successful import attempt produced.",
                nameof(result));
        }

        var positions = VectorPositionsOf(document);
        var entries = new List<GeospatialImportReportEntry>(
            result.ImportDiagnostics.Count + result.ConversionDiagnostics.Count + result.Diagnostics.Count);

        foreach (var diagnostic in result.ImportDiagnostics)
        {
            entries.Add(
                CreateEntry(
                    GeospatialImportReportSource.Source,
                    diagnostic.Stage == GeoStage.Manifest ? GeospatialImportStage.Manifest : GeospatialImportStage.Import,
                    SeverityOf(diagnostic.Severity),
                    diagnostic.Code,
                    diagnostic.Message,
                    diagnostic.SourcePath,
                    [],
                    positions));
        }

        foreach (var diagnostic in result.ConversionDiagnostics)
        {
            entries.Add(
                CreateEntry(
                    GeospatialImportReportSource.Conversion,
                    GeospatialImportStage.Conversion,
                    ConflictCodes.Contains(diagnostic.Code) ? GeospatialImportSeverity.Error : GeospatialImportSeverity.Info,
                    diagnostic.Code,
                    diagnostic.Message,
                    diagnostic.SourcePath,
                    diagnostic.SourceStableIds,
                    positions));
        }

        foreach (var diagnostic in result.Diagnostics)
        {
            if (diagnostic.Stage != GeospatialImportStage.Cleanup)
            {
                entries.Add(
                    CreateEntry(
                        GeospatialImportReportSource.Blocking,
                        diagnostic.Stage,
                        GeospatialImportSeverity.Error,
                        diagnostic.Code,
                        diagnostic.Message,
                        diagnostic.SourcePath,
                        diagnostic.SourceStableIds,
                        positions));
            }
        }

        foreach (var diagnostic in result.Diagnostics)
        {
            if (diagnostic.Stage == GeospatialImportStage.Cleanup)
            {
                entries.Add(
                    CreateEntry(
                        GeospatialImportReportSource.Cleanup,
                        diagnostic.Stage,
                        GeospatialImportSeverity.Warning,
                        diagnostic.Code,
                        diagnostic.Message,
                        diagnostic.SourcePath,
                        diagnostic.SourceStableIds,
                        positions));
            }
        }

        var report = result.Report;

        return new GeospatialImportReport(
            document.PackageContext?.Identity?.Name ?? "Untitled import",
            entries,
            result.Limitations,
            report is null
                ? GeospatialImportSamplingSummary.Empty
                : GeospatialImportSamplingSummary.FromPayload(report.Terrain.Sampling, report.Terrain.ChunkCount),
            report is null ? null : ImagerySamplingOf(report),
            report?.ClassificationSampling is { } classification
                ? GeospatialImportSamplingSummary.FromPayload(classification, chunkCount: 0)
                : null,
            report?.Masks.ImpassableCellCount ?? 0,
            report?.Masks.UnbuildableCellCount ?? 0,
            report?.Masks.PassabilityRuleApplicationCount ?? 0,
            report?.Masks.PlayableForcedCellCount ?? 0,
            report?.Features.TotalCount ?? 0,
            report?.Terrain.MinHeightGameUnits,
            report?.Terrain.MaxHeightGameUnits,
            report is null ? [] : report.ValidationChecks.Select(GeospatialImportValidationCheck.FromPayload).ToArray(),
            report?.PayloadSha256Hex);
    }

    private static GeospatialImportSamplingSummary? ImagerySamplingOf(GeneratedMapPayloadReport report) =>
        report.Imagery is { } imagery
            ? GeospatialImportSamplingSummary.FromPayload(imagery.Sampling, imagery.ChunkCount)
            : null;

    private static GeospatialImportSeverity SeverityOf(GeoSeverity severity) => severity switch
    {
        GeoSeverity.Warning => GeospatialImportSeverity.Warning,
        GeoSeverity.Error => GeospatialImportSeverity.Error,
        _ => GeospatialImportSeverity.Info,
    };

    private static GeospatialImportReportEntry CreateEntry(
        GeospatialImportReportSource source,
        GeospatialImportStage stage,
        GeospatialImportSeverity severity,
        string code,
        string message,
        string? sourcePath,
        IReadOnlyList<string> stableIds,
        Dictionary<string, (double X, double Y)> positions)
    {
        var resolved = new List<GeospatialImportMapPosition>(stableIds.Count);

        foreach (var stableId in stableIds)
        {
            if (positions.TryGetValue(stableId, out var position))
            {
                resolved.Add(new GeospatialImportMapPosition(position.X, position.Y));
            }
        }

        return new GeospatialImportReportEntry(source, stage, severity, code, message, sourcePath, stableIds, resolved);
    }

    /// <summary>First-position lookup of every retained vector feature, keyed by its stable ID.</summary>
    private static Dictionary<string, (double X, double Y)> VectorPositionsOf(EditorMap document)
    {
        var positions = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);

        if (document.PackageContext?.Generated?.VectorLayers is not { } layers)
        {
            return positions;
        }

        foreach (var feature in layers.Features)
        {
            if (positions.ContainsKey(feature.SourceStableId))
            {
                continue;
            }

            (double X, double Y)? position = feature.Geometry switch
            {
                VectorPointGeometry point => (point.Position.X, point.Position.Y),
                VectorLineStringGeometry line => line.Positions.Count > 0 ? (line.Positions[0].X, line.Positions[0].Y) : null,
                VectorPolygonGeometry polygon => polygon.OuterRing.Positions.Count > 0
                    ? (polygon.OuterRing.Positions[0].X, polygon.OuterRing.Positions[0].Y)
                    : null,
                _ => null,
            };

            if (position is { } found)
            {
                positions[feature.SourceStableId] = found;
            }
        }

        return positions;
    }
}
