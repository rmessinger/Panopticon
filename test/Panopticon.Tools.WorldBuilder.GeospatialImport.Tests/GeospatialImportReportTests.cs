using System.Text.RegularExpressions;
using Panopticon.Content.Importing.Maps;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the typed import report: one successful attempt binds to its exact document
/// instance, carries the source, conversion, and cleanup findings plus the payload-report
/// statistics without re-running the import, resolves stable IDs against the retained
/// vector layer, and the tracker keeps the report only while its document is current.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class GeospatialImportReportTests : IDisposable
{
    private static readonly Regex ConverterCodePrefix = new("^([A-Za-z][A-Za-z0-9-]*): ", RegexOptions.Compiled);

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
        Assert.Throws<ArgumentException>(() => GeospatialImportReport.FromResult(result, EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10))));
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
        Assert.Equal("plaza/vectors/plaza#0", deduplicated.StableId);
        Assert.NotNull(deduplicated.MapX);
        Assert.NotNull(deduplicated.MapY);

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
        Assert.Equal(firstPosition.X, deduplicated.MapX!.Value);
        Assert.Equal(firstPosition.Y, deduplicated.MapY!.Value);

        Assert.Equal(0, report.ErrorCount);
        Assert.Contains(report.Entries, entry => entry.Code == GeneratedMapPackageDiagnosticCodes.BuildingGenerated);
        Assert.Contains(report.Entries, entry => entry.Code == GeneratedMapPackageDiagnosticCodes.HeightQuantizationSummary);
    }

    /// <summary>
    /// Typed-seam control test: the entry is constructed from a synthetic converter string
    /// through WorldBuilderGeospatialImportResult.Succeeded, not produced by a real import;
    /// it isolates the stable-ID-to-retained-vector-position resolution from the pipeline.
    /// </summary>
    [Fact]
    public void Entries_TypedSeam_SyntheticStableIdResolvesToRetainedVectorPosition()
    {
        var result = RunImport();
        var document = result.Document!;
        var stableId = document.PackageContext!.Generated!.VectorLayers!.Features[0].SourceStableId;

        var report = GeospatialImportReport.FromResult(
            SucceededWithConversionDiagnostics(
                document,
                ParseConverterDiagnostic(
                    $"{GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated}: StableId '{stableId}' was emitted by 2 identical duplicate features; the duplicates were dropped.")),
            document);

        var resolved = Assert.Single(
            report.Entries,
            entry => entry.Code == GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated);
        Assert.Equal(stableId, resolved.StableId);
        Assert.NotNull(resolved.MapX);
        Assert.NotNull(resolved.MapY);

        var unmatchedReport = GeospatialImportReport.FromResult(
            SucceededWithConversionDiagnostics(
                document,
                ParseConverterDiagnostic(
                    $"{GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated}: StableId 'no-such-feature/9' was emitted by 2 identical duplicate features; the duplicates were dropped.")),
            document);

        var unmatched = Assert.Single(
            unmatchedReport.Entries,
            entry => entry.Code == GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated);
        Assert.Equal("no-such-feature/9", unmatched.StableId);
        Assert.Null(unmatched.MapX);
        Assert.Null(unmatched.MapY);

        var nonBearingReport = GeospatialImportReport.FromResult(
            SucceededWithConversionDiagnostics(
                document,
                ParseConverterDiagnostic(
                    $"{GeneratedMapPackageDiagnosticCodes.BuildingGenerated}: Generated 2 buildings from 'some-source/some-feature' and 'other-source/other-feature'.")),
            document);

        var nonBearing = Assert.Single(
            nonBearingReport.Entries,
            entry => entry.Code == GeneratedMapPackageDiagnosticCodes.BuildingGenerated);
        Assert.Null(nonBearing.StableId);
    }

    [Fact]
    public async Task Tracker_AttachesOnlyTheSuccessfulAttempt_AndFollowsTheDocumentInstance()
    {
        var result = RunImport();
        var document = result.Document!;
        var otherDocument = EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10));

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

    /// <summary>Mirrors the importer's prefix rule: a leading 'CODE: ' is recovered as the code.</summary>
    private static GeospatialImportDiagnostic ParseConverterDiagnostic(string text)
    {
        var match = ConverterCodePrefix.Match(text);

        return match.Success
            ? new GeospatialImportDiagnostic(GeospatialImportStage.Conversion, match.Groups[1].Value, text[match.Length..])
            : new GeospatialImportDiagnostic(GeospatialImportStage.Conversion, GeospatialImportDiagnosticCodes.ConversionFailed, text);
    }
}
