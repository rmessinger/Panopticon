using Panopticon.Content.Importing.Maps;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Preview;
using Panopticon.Mods.Generals;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the typed import report: one successful attempt binds to its exact document
/// instance, carries the source, conversion, and cleanup findings plus the payload-report
/// statistics without re-running the import, resolves the stable IDs producers attached
/// structurally against the retained vector layer, and the tracker keeps the report only
/// while its document is current.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class GeospatialImportReportTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "GeospatialImportReportTests-" + Guid.NewGuid().ToString("N"));

    public GeospatialImportReportTests()
    {
        Directory.CreateDirectory(_scratchRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_scratchRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        _fixture.Dispose();
    }

    [Fact]
    public void FromResult_Success_CarriesSourceConversionAndLimitationFindings()
    {
        var result = RunImport();
        var document = result.Document!;
        var report = GeospatialImportReport.FromResult(result, document);

        var conversionEntries = report.Entries
            .Where(entry => entry.Source == GeospatialImportReportSource.Conversion)
            .ToArray();
        Assert.Equal(2, conversionEntries.Length);
        Assert.Contains(
            conversionEntries,
            entry => entry.Code == GeneratedMapPackageDiagnosticCodes.BuildingGenerated
                && entry.Severity == GeospatialImportSeverity.Info
                && entry.Stage == GeospatialImportStage.Conversion);
        Assert.Contains(
            conversionEntries,
            entry => entry.Code == GeneratedMapPackageDiagnosticCodes.HeightQuantizationSummary
                && entry.Severity == GeospatialImportSeverity.Info);

        var sourceEntries = report.Entries
            .Where(entry => entry.Source == GeospatialImportReportSource.Source)
            .ToArray();
        Assert.Equal(result.ImportDiagnostics.Count, sourceEntries.Length);

        for (var index = 0; index < sourceEntries.Length; index++)
        {
            Assert.Equal(result.ImportDiagnostics[index].Code, sourceEntries[index].Code);
            Assert.Equal(result.ImportDiagnostics[index].Message, sourceEntries[index].Message);
        }

        Assert.Equal(result.Limitations, report.Limitations);
        Assert.Equal(0, report.ErrorCount);

        Assert.Equal(68644, report.TerrainSampling.SampleCount);
        Assert.Equal(4, report.TerrainSampling.ChunkCount);
        Assert.NotNull(report.MinHeightGameUnits);
        Assert.NotNull(report.MaxHeightGameUnits);
        Assert.Equal(9.92f, report.MinHeightGameUnits!.Value, 4);
        Assert.Equal(30.56f, report.MaxHeightGameUnits!.Value, 4);

        Assert.NotNull(report.ImagerySampling);
        Assert.Equal(4, report.ImagerySampling!.ChunkCount);

        Assert.Equal(2452, report.ImpassableCellCount);
        Assert.Equal(771, report.UnbuildableCellCount);
        Assert.Equal(1681, report.PassabilityRuleApplicationCount);
        Assert.Equal(771, report.PlayableForcedCellCount);
        Assert.Equal(6, report.FeatureCount);
        Assert.Empty(report.ValidationChecks);
        Assert.NotNull(report.PayloadSha256Hex);
        Assert.Equal("WbImport", report.MapName);
    }

    [Fact]
    public async Task FromResult_RejectsFailedCancelledAndMismatchedDocuments()
    {
        var result = RunImport();
        var document = result.Document!;

        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();
        var cancelled = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), cancellationSource.Token);
        Assert.True(cancelled.Cancelled);

        var failed = WorldBuilderGeospatialImporter.Run(new(Path.Combine(_scratchRoot, "missing.json"), "WbImport", TestTextureMap.Default));
        Assert.False(failed.Success);

        Assert.Throws<ArgumentException>(() => GeospatialImportReport.FromResult(cancelled, document));
        Assert.Throws<ArgumentException>(() => GeospatialImportReport.FromResult(failed, document));
        Assert.Throws<ArgumentException>(() => GeospatialImportReport.FromResult(result, EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10, GeneralsMapDefaults.DefaultTextureName))));
    }

    /// <summary>
    /// The real positioned-diagnostic source: importing the overlap manifest (the plaza
    /// passability rule listed twice, the converter's documented overlapping-mappings
    /// case) emits the genuine success-path GEO-PKG-008 diagnostic, and the report
    /// resolves its stable ID to the retained plaza feature's first outer-ring position.
    /// </summary>
    [Fact]
    public void FromResult_OverlappingMappingImport_YieldsRealPositionedStableIdEntry()
    {
        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.OverlappingMappingManifestPath, "WbOverlap", TestTextureMap.Default));
        var document = result.Document!;
        var report = GeospatialImportReport.FromResult(result, document);

        var deduplicated = Assert.Single(
            report.Entries,
            entry => entry.Source == GeospatialImportReportSource.Conversion
                && entry.Code == GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated);
        Assert.Equal(GeospatialImportSeverity.Info, deduplicated.Severity);
        Assert.Equal(GeospatialImportStage.Conversion, deduplicated.Stage);
        Assert.Equal(new[] { "plaza/vectors/plaza#0" }, deduplicated.StableIds);
        Assert.NotEmpty(deduplicated.Positions);

        // The retained layer keeps both overlapping passability emissions (rule indices
        // differ) under the same stable ID with identical geometry; the report resolves
        // positions from the first occurrence, so the first feature is the reference.
        var retained = document.PackageContext!.Generated!.VectorLayers!.Features
            .First(feature => feature.SourceStableId == "plaza/vectors/plaza#0");
        var firstPosition = retained.Geometry switch
        {
            VectorPolygonGeometry polygon => polygon.OuterRing.Positions[0],
            _ => throw new InvalidOperationException(
                $"The retained plaza feature carries {retained.Geometry.GetType().Name} geometry."),
        };
        var resolved = Assert.Single(deduplicated.Positions);
        Assert.Equal(firstPosition.X, resolved.X);
        Assert.Equal(firstPosition.Y, resolved.Y);
        Assert.Equal(resolved.X, deduplicated.MapX);
        Assert.Equal(resolved.Y, deduplicated.MapY);

        Assert.Equal(0, report.ErrorCount);
        Assert.Contains(report.Entries, entry => entry.Code == GeneratedMapPackageDiagnosticCodes.BuildingGenerated);
        Assert.Contains(report.Entries, entry => entry.Code == GeneratedMapPackageDiagnosticCodes.HeightQuantizationSummary);
    }

    /// <summary>
    /// Typed-seam control test: the entry is constructed from a synthetic
    /// <see cref="GeospatialImportDiagnostic"/> through
    /// WorldBuilderGeospatialImportResult.Succeeded, not produced by a real import; it
    /// isolates the structural stable-ID-to-retained-vector-position resolution from the
    /// pipeline: IDs the producer attached are all reported, only the ones retained in the
    /// vector layer resolve to positions, and diagnostics without IDs stay empty.
    /// </summary>
    [Fact]
    public void Entries_TypedSeam_StructuralStableIdsResolveToRetainedVectorPositions()
    {
        var result = RunImport();
        var document = result.Document!;
        var retained = document.PackageContext!.Generated!.VectorLayers!.Features[0];
        var firstPosition = FirstPositionOf(retained);

        var report = GeospatialImportReport.FromResult(
            SucceededWithConversionDiagnostics(
                document,
                new GeospatialImportDiagnostic(
                    GeospatialImportStage.Conversion,
                    GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated,
                    "Structural stable IDs: one retained, one unknown.",
                    null,
                    [retained.SourceStableId, "no-such-feature/9"])),
            document);

        var resolved = Assert.Single(
            report.Entries,
            entry => entry.Code == GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated);
        Assert.Equal(new[] { retained.SourceStableId, "no-such-feature/9" }, resolved.StableIds);
        var position = Assert.Single(resolved.Positions);
        Assert.Equal(firstPosition.X, position.X);
        Assert.Equal(firstPosition.Y, position.Y);
        Assert.Equal(position.X, resolved.MapX);
        Assert.Equal(position.Y, resolved.MapY);

        var nonBearingReport = GeospatialImportReport.FromResult(
            SucceededWithConversionDiagnostics(
                document,
                new GeospatialImportDiagnostic(
                    GeospatialImportStage.Conversion,
                    GeneratedMapPackageDiagnosticCodes.BuildingGenerated,
                    "Generated 2 buildings from 2 source parts (2 source heights, 0 usage-median fallbacks, 0 global-median fallbacks; roofs: 2 gabled, 0 flat).")),
            document);

        var nonBearing = Assert.Single(
            nonBearingReport.Entries,
            entry => entry.Code == GeneratedMapPackageDiagnosticCodes.BuildingGenerated);
        Assert.Empty(nonBearing.StableIds);
        Assert.Empty(nonBearing.Positions);
        Assert.Null(nonBearing.MapX);
        Assert.Null(nonBearing.MapY);
    }

    [Fact]
    public async Task Tracker_AttachesOnlyTheSuccessfulAttempt_AndFollowsTheDocumentInstance()
    {
        var result = RunImport();
        var document = result.Document!;
        var otherDocument = EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10, GeneralsMapDefaults.DefaultTextureName));

        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();
        var cancelled = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), cancellationSource.Token);

        var failed = WorldBuilderGeospatialImporter.Run(new(Path.Combine(_scratchRoot, "missing.json"), "WbImport", TestTextureMap.Default));

        var tracker = new GeospatialImportReportTracker();
        Assert.Null(tracker.Current);
        Assert.Null(tracker.Document);

        Assert.False(tracker.TryAttach(cancelled, document, out var attached));
        Assert.Null(attached);
        Assert.False(tracker.TryAttach(failed, document, out attached));
        Assert.Null(attached);
        Assert.False(tracker.TryAttach(result, otherDocument, out attached));
        Assert.Null(attached);
        Assert.Null(tracker.Current);

        tracker.SetDocument(document);
        Assert.True(tracker.TryAttach(result, document, out var report));
        Assert.NotNull(report);
        Assert.Same(report, tracker.Current);
        Assert.Same(document, tracker.Document);

        tracker.SetDocument(document);
        Assert.Same(report, tracker.Current);

        tracker.SetDocument(otherDocument);
        Assert.Null(tracker.Current);
        Assert.Same(otherDocument, tracker.Document);

        tracker.Clear();
        Assert.Null(tracker.Current);
        Assert.Null(tracker.Document);
    }

    [Fact]
    public void Tracker_LateResultFromAnOlderAttempt_CannotOverwriteTheCurrentReport()
    {
        var attemptA = RunImport();
        var documentA = attemptA.Document!;
        var attemptB = RunImport();
        var documentB = attemptB.Document!;

        var tracker = new GeospatialImportReportTracker();
        tracker.SetDocument(documentA);
        Assert.True(tracker.TryAttach(attemptA, documentA, out var reportA));
        Assert.NotNull(reportA);
        Assert.Same(reportA, tracker.Current);

        tracker.SetDocument(documentB);
        Assert.Null(tracker.Current);

        Assert.False(tracker.TryAttach(attemptA, documentA, out _));
        Assert.Null(tracker.Current);

        Assert.True(tracker.TryAttach(attemptB, documentB, out var reportB));
        Assert.Same(reportB, tracker.Current);

        Assert.False(tracker.TryAttach(attemptA, documentA, out _));
        Assert.Same(reportB, tracker.Current);
    }

    private WorldBuilderGeospatialImportResult RunImport() =>
        WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default));

    private static WorldBuilderGeospatialImportResult SucceededWithConversionDiagnostics(
        EditorMap document,
        params GeospatialImportDiagnostic[] conversionDiagnostics) =>
        WorldBuilderGeospatialImportResult.Succeeded(document, [], [], null, conversionDiagnostics, []);

    /// <summary>The first-position lookup the report applies to a retained vector feature.</summary>
    private static (double X, double Y) FirstPositionOf(VectorFeature feature) => feature.Geometry switch
    {
        VectorPointGeometry point => (point.Position.X, point.Position.Y),
        VectorLineStringGeometry line => (line.Positions[0].X, line.Positions[0].Y),
        VectorPolygonGeometry polygon => (polygon.OuterRing.Positions[0].X, polygon.OuterRing.Positions[0].Y),
        _ => throw new InvalidOperationException($"Unexpected retained vector geometry {feature.Geometry.GetType().Name}."),
    };
}
