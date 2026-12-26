using Panopticon.Data.Map;
using Panopticon.Mods.Generals;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the ruled report lifecycle around File > Reload Saved Package: the report is
/// session-only and an ordinary open clears it even for the same path, the explicit
/// reload keeps it for the reloaded saved package and the report instance is identical
/// across a real edit and a save, a stale intent can neither commit nor clear newer
/// state, an invalid handle never falls back to an ordinary set, a prompt-time save to
/// the same path keeps the intent valid while planning alone changes nothing and Clear
/// after planning makes the intent stale, and an old result can never attach to a
/// reloaded document.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class GeospatialImportReportTrackerTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "GeospatialImportReportTrackerTests-" + Guid.NewGuid().ToString("N"));

    public GeospatialImportReportTrackerTests()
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
    public void OrdinaryOpen_EvenSamePath_ClearsReport()
    {
        var tracker = new GeospatialImportReportTracker();
        var (_, _, savedPath) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "same-path"));

        var reopened = EditorMap.OpenPackage(savedPath);
        tracker.SetDocument(reopened);

        Assert.Null(tracker.Current);
        Assert.Same(reopened, tracker.Document);
        Assert.False(tracker.RetainedAcrossReload);
        Assert.NotEqual(0, tracker.Generation);
    }

    [Fact]
    public void ExplicitReload_RetainsReportForReopenedPackage()
    {
        var tracker = new GeospatialImportReportTracker();
        var (_, _, savedPath) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "retained"));
        var report = tracker.Current!;

        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);
        Assert.True(tracker.IsReloadCurrent(handle));
        Assert.Equal(savedPath, handle!.SavedPackagePath);
        Assert.True(handle.HasReport);
        Assert.Same(tracker.Document, handle.ExpectedDocument);

        var reopened = EditorMap.OpenPackage(savedPath);
        Assert.Equal(GeospatialImportReloadOutcome.ReloadedWithReport, tracker.CommitReload(handle, reopened));
        Assert.Same(report, tracker.Current);
        Assert.Same(reopened, tracker.Document);
        Assert.True(tracker.RetainedAcrossReload);

        // The reloaded document is itself a saved package: a second explicit reload
        // retains again.
        var secondHandle = tracker.PlanPackageReload();
        Assert.NotNull(secondHandle);
        Assert.True(tracker.IsReloadCurrent(secondHandle));
        var reopenedAgain = EditorMap.OpenPackage(savedPath);
        Assert.Equal(GeospatialImportReloadOutcome.ReloadedWithReport, tracker.CommitReload(secondHandle, reopenedAgain));
        Assert.Same(reopenedAgain, tracker.Document);
        Assert.Same(report, tracker.Current);
        Assert.True(tracker.RetainedAcrossReload);
    }

    [Fact]
    public void StaleReload_CannotCommitOrClearNewerState()
    {
        var tracker = new GeospatialImportReportTracker();
        var (_, _, savedPathA) = ImportedSavedPackage(tracker, "WbTrackerA", Path.Combine(_scratchRoot, "stale-a"));
        var handleA = tracker.PlanPackageReload();
        Assert.NotNull(handleA);
        // A newer import replaces the tracked document and carries its own report.
        var resultB = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbTrackerB", TestTextureMap.Default));
        var documentB = resultB.Document!;
        tracker.SetDocument(documentB);
        Assert.True(tracker.TryAttach(resultB, documentB, out var reportB));
        Assert.NotNull(reportB);
        var generationAfterB = tracker.Generation;

        var reopenedA = EditorMap.OpenPackage(savedPathA);
        Assert.Equal(GeospatialImportReloadOutcome.Stale, tracker.CommitReload(handleA!, reopenedA));
        Assert.Same(documentB, tracker.Document);
        Assert.Same(reportB, tracker.Current);
        Assert.Equal(generationAfterB, tracker.Generation);

        Assert.Throws<InvalidOperationException>(() => tracker.SetDocument(reopenedA, handleA!));
        Assert.Same(documentB, tracker.Document);
        Assert.Same(reportB, tracker.Current);
        Assert.Equal(generationAfterB, tracker.Generation);
    }

    [Fact]
    public void StaleReload_ByPathChange_RejectsEarlierFile()
    {
        var tracker = new GeospatialImportReportTracker();
        var (_, _, savedPathP1) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "path-p1"));
        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);

        // A prompt-time Save As Package on the same instance moves the package; the
        // planned intent names the earlier path and is no longer current.
        var p2 = Path.Combine(_scratchRoot, "path-p2");
        var documentAtP2 = tracker.Document!;
        documentAtP2.SaveAsPackage(p2);
        Assert.False(tracker.IsReloadCurrent(handle!));

        var reopenedP1 = EditorMap.OpenPackage(savedPathP1);
        var generationBefore = tracker.Generation;
        Assert.Equal(GeospatialImportReloadOutcome.Stale, tracker.CommitReload(handle!, reopenedP1));
        Assert.Same(documentAtP2, tracker.Document);
        Assert.Equal(generationBefore, tracker.Generation);
        Assert.NotNull(tracker.Current);
    }

    [Fact]
    public void CommitReload_DifferentPathOrSameInstance_IsStale()
    {
        var tracker = new GeospatialImportReportTracker();
        var (_, _, savedPath) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "commit-guard"));

        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);

        var otherTracker = new GeospatialImportReportTracker();
        var (_, _, otherPath) = ImportedSavedPackage(otherTracker, "WbTrackerOther", Path.Combine(_scratchRoot, "commit-other"));
        var other = EditorMap.OpenPackage(otherPath);
        Assert.NotEqual(Path.GetFullPath(savedPath), Path.GetFullPath(otherPath));
        Assert.Equal(GeospatialImportReloadOutcome.Stale, tracker.CommitReload(handle!, other));
        Assert.False(tracker.RetainedAcrossReload);

        Assert.Equal(GeospatialImportReloadOutcome.Stale, tracker.CommitReload(handle!, tracker.Document!));
        Assert.False(tracker.RetainedAcrossReload);
        Assert.NotNull(tracker.Current);
    }

    [Fact]
    public void Reload_WithoutReport_AttachesNothing()
    {
        var tracker = new GeospatialImportReportTracker();

        // A document without an import: an ordinary package open never carries a report.
        var plainTracker = new GeospatialImportReportTracker();
        var (_, _, plainSavedPath) = ImportedSavedPackage(plainTracker, "WbTrackerPlain", Path.Combine(_scratchRoot, "plain-open"));
        tracker.SetDocument(EditorMap.OpenPackage(plainSavedPath));

        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);
        Assert.False(handle!.HasReport);

        var reopened = EditorMap.OpenPackage(plainSavedPath);
        Assert.Equal(GeospatialImportReloadOutcome.Reloaded, tracker.CommitReload(handle, reopened));
        Assert.Null(tracker.Current);
        Assert.Same(reopened, tracker.Document);
        Assert.False(tracker.RetainedAcrossReload);
    }

    [Fact]
    public void LegacyDocument_IsNotAPackage()
    {
        var tracker = new GeospatialImportReportTracker();
        tracker.SetDocument(EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10, GeneralsMapDefaults.DefaultTextureName)));

        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);
        Assert.Null(handle!.SavedPackagePath);
        Assert.False(handle.HasReport);

        // Even a valid saved package candidate cannot commit through a null-path handle:
        // the NotAPackage check precedes every commit condition and nothing changes.
        var candidateTracker = new GeospatialImportReportTracker();
        var (_, _, candidatePath) = ImportedSavedPackage(candidateTracker, "WbTrackerCandidate", Path.Combine(_scratchRoot, "legacy-candidate"));
        var candidate = EditorMap.OpenPackage(candidatePath);

        Assert.Equal(GeospatialImportReloadOutcome.NotAPackage, tracker.CommitReload(handle, candidate));
        Assert.NotSame(candidate, tracker.Document);
        Assert.Equal(GeospatialImportReloadOutcome.NotAPackage, tracker.CommitReload(handle, tracker.Document!));
    }

    [Fact]
    public void OldResult_CannotAttachToReopenedDocument()
    {
        var tracker = new GeospatialImportReportTracker();
        var (document, result, savedPath) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "old-result"));
        var handle = tracker.PlanPackageReload();
        var reopened = EditorMap.OpenPackage(savedPath);
        Assert.Equal(GeospatialImportReloadOutcome.ReloadedWithReport, tracker.CommitReload(handle!, reopened));

        var generationAfterReload = tracker.Generation;
        Assert.False(tracker.TryAttach(result, reopened, out var attached));
        Assert.Null(attached);
        Assert.NotNull(tracker.Current);
        Assert.Equal(generationAfterReload, tracker.Generation);

        // The result binds to its own document instance only, never to a reloaded one.
        Assert.False(tracker.TryAttach(result, document, out attached));
        Assert.Null(attached);
    }

    [Fact]
    public void ReportIdentity_SurvivesEditAndSave()
    {
        var tracker = new GeospatialImportReportTracker();
        var (document, _, savedPath) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "identity"));
        var report = tracker.Current!;
        var generationBefore = tracker.Generation;

        ApplyEdit(document);
        Assert.Same(report, tracker.Current);

        document.SaveAsPackage(savedPath);
        Assert.Same(report, tracker.Current);

        // Re-setting the same instance is a no-op and keeps the generation.
        tracker.SetDocument(document);
        Assert.Same(report, tracker.Current);
        Assert.Equal(generationBefore, tracker.Generation);
    }

    [Fact]
    public void PromptSaveToSamePath_KeepsIntentValid()
    {
        var tracker = new GeospatialImportReportTracker();
        var (document, _, savedPath) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "prompt-save"));

        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);

        // The prompt is answered with save: the same instance saves to the same path and
        // the intent stays current.
        ApplyEdit(document);
        document.SaveAsPackage(savedPath);
        Assert.True(tracker.IsReloadCurrent(handle!));

        var reopened = EditorMap.OpenPackage(savedPath);
        Assert.Equal(GeospatialImportReloadOutcome.ReloadedWithReport, tracker.CommitReload(handle!, reopened));
    }

    [Fact]
    public void PlanningAlone_ChangesNothing()
    {
        var tracker = new GeospatialImportReportTracker();
        ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "planning"));
        var documentBefore = tracker.Document;
        var reportBefore = tracker.Current;
        var generationBefore = tracker.Generation;
        var retainedBefore = tracker.RetainedAcrossReload;

        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);
        Assert.True(handle!.HasReport);

        Assert.Same(documentBefore, tracker.Document);
        Assert.Same(reportBefore, tracker.Current);
        Assert.Equal(generationBefore, tracker.Generation);
        Assert.Equal(retainedBefore, tracker.RetainedAcrossReload);
    }

    [Fact]
    public void ClearAfterPlanning_MakesIntentStale()
    {
        var tracker = new GeospatialImportReportTracker();
        var (_, _, savedPath) = ImportedSavedPackage(tracker, "WbTracker", Path.Combine(_scratchRoot, "clear-stale"));

        var handle = tracker.PlanPackageReload();
        Assert.NotNull(handle);
        Assert.True(tracker.IsReloadCurrent(handle));

        tracker.Clear();
        Assert.False(tracker.IsReloadCurrent(handle));

        var reopened = EditorMap.OpenPackage(savedPath);
        Assert.Equal(GeospatialImportReloadOutcome.Stale, tracker.CommitReload(handle!, reopened));
        Assert.Null(tracker.Document);
        Assert.Null(tracker.Current);
    }

    /// <summary>Applies a real one-cell elevation edit at the centre of the height grid.</summary>
    private static void ApplyEdit(EditorMap document)
    {
        var heightMap = document.MapFile.HeightMapData;
        var x = heightMap.Elevations.GetLength(0) / 2;
        var y = heightMap.Elevations.GetLength(1) / 2;
        document.UndoStack.Push(HeightMapEdit.Capture(
            heightMap,
            x,
            y,
            1,
            1,
            elevations => elevations[x, y] = elevations[x, y] == 42 ? (ushort)43 : (ushort)42,
            "reload-test raise"));
    }

    private (EditorMap Document, WorldBuilderGeospatialImportResult Result, string SavedPath) ImportedSavedPackage(
        GeospatialImportReportTracker tracker,
        string mapName,
        string savedPath)
    {
        var result = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, mapName, TestTextureMap.Default));
        var document = result.Document!;
        tracker.SetDocument(document);
        Assert.True(tracker.TryAttach(result, document, out var attached));
        Assert.NotNull(attached);
        document.SaveAsPackage(savedPath);

        return (document, result, savedPath);
    }
}
