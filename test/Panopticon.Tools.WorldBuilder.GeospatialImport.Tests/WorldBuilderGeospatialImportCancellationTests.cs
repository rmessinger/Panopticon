using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the import bridge's cancellation contract: every cancellation enters through a
/// deterministic seam (a progress notification, the package opener, or a payload reader
/// decorator), yields a cancelled result with no document, removes the temporary root,
/// and never touches the caller's current document. An unrelated cancellation is not
/// masked, and a cancellation seen after the commit boundary is late.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class WorldBuilderGeospatialImportCancellationTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "WorldBuilderGeospatialImportCancellationTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        RestoreDirectoryPermissions(_scratchRoot);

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
    public void PreCancelledToken_ReturnsCancelledBeforeAnyStage_CreatesNoTemporaryRoot_PostsCancelledTerminal()
    {
        var before = TempImportRoots();
        using var source = new CancellationTokenSource();
        source.Cancel();
        var progress = new RecordingProgress();

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), source.Token, progress);

        Assert.Equal(before, TempImportRoots());
        Assert.True(result.Cancelled);
        Assert.Null(result.CancelledAt);
        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.True(result.TempDirectoriesRemoved);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(GeospatialImportDiagnosticCodes.Cancelled, diagnostic.Code);
        Assert.Equal(GeospatialImportStage.Import, diagnostic.Stage);
        Assert.Equal(_fixture.ManifestPath, diagnostic.SourcePath);

        Assert.Equal(
            new[] { new GeospatialImportProgress(null, GeospatialImportProgressKind.Cancelled) },
            progress.Notifications);
    }

    [Fact]
    public void CancelAtStage_ReadSources_ReturnsCancelled_RemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-read-sources");

        var result = RunCancelledAtStage(GeospatialImportProgressStage.ReadSources, tempRoot, out var openerCalls, out var progress);

        AssertCancelledAtStage(result, GeospatialImportProgressStage.ReadSources, GeospatialImportStage.Import, tempRoot, openerCalls, progress);
    }

    [Fact]
    public void CancelAtStage_GenerateChunks_ReturnsCancelled_RemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-generate-chunks");

        var result = RunCancelledAtStage(GeospatialImportProgressStage.GenerateChunks, tempRoot, out var openerCalls, out var progress);

        AssertCancelledAtStage(result, GeospatialImportProgressStage.GenerateChunks, GeospatialImportStage.Import, tempRoot, openerCalls, progress);
    }

    [Fact]
    public void CancelAtStage_WritePayload_ReturnsCancelled_RemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-write-payload");

        var result = RunCancelledAtStage(GeospatialImportProgressStage.WritePayload, tempRoot, out var openerCalls, out var progress);

        AssertCancelledAtStage(result, GeospatialImportProgressStage.WritePayload, GeospatialImportStage.Import, tempRoot, openerCalls, progress);
    }

    [Fact]
    public void CancelAtStage_Convert_ReturnsCancelled_RemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-convert");

        var result = RunCancelledAtStage(GeospatialImportProgressStage.Convert, tempRoot, out var openerCalls, out var progress);

        AssertCancelledAtStage(result, GeospatialImportProgressStage.Convert, GeospatialImportStage.Conversion, tempRoot, openerCalls, progress);
    }

    [Fact]
    public void CancelAtStage_OpenPackage_ReturnsCancelled_RemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-open-package");

        var result = RunCancelledAtStage(GeospatialImportProgressStage.OpenPackage, tempRoot, out var openerCalls, out var progress);

        AssertCancelledAtStage(result, GeospatialImportProgressStage.OpenPackage, GeospatialImportStage.PackageOpen, tempRoot, openerCalls, progress);
    }

    [Fact]
    public void Cancel_InsideConversionChunkLoop_IsObservedAfterConversion_AndCleanedUp()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-chunk-loop");
        using var source = new CancellationTokenSource();
        var progress = new RecordingProgress();

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            _ => throw new InvalidOperationException("The package opener must not run after a cancelled conversion."),
            (path, bag, token) =>
            {
                var inner = GeneratedMapPayloadReader.Open(path, bag, null, token);
                return inner is null ? null : new CancellingPayloadReader(inner, source, cancelOnReadTerrainCall: 2);
            },
            source.Token,
            progress);

        Assert.True(result.Cancelled);
        Assert.Equal(GeospatialImportProgressStage.Convert, result.CancelledAt);
        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.Equal(GeospatialImportStage.Conversion, result.Diagnostics[0].Stage);
        Assert.Equal(GeospatialImportDiagnosticCodes.Cancelled, result.Diagnostics[0].Code);
        Assert.False(Directory.Exists(tempRoot));

        var terminal = progress.Notifications[^1];
        Assert.Equal(GeospatialImportProgressKind.Cancelled, terminal.Kind);
        Assert.Equal(GeospatialImportProgressStage.Convert, terminal.Stage);
    }

    [Fact]
    public void Cancel_AfterActualOpen_DiscardsDocument_AndRemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-after-open");
        using var source = new CancellationTokenSource();
        var openerCalls = 0;
        var progress = new RecordingProgress();

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            packageDirectory =>
            {
                openerCalls++;
                var document = EditorMap.OpenPackageAsUnsaved(packageDirectory);
                source.Cancel();
                return document;
            },
            (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
            source.Token,
            progress);

        Assert.True(result.Cancelled);
        Assert.Equal(GeospatialImportProgressStage.OpenPackage, result.CancelledAt);
        Assert.Null(result.Document);
        Assert.Equal(1, openerCalls);
        Assert.False(Directory.Exists(tempRoot));

        var terminal = progress.Notifications[^1];
        Assert.Equal(GeospatialImportProgressKind.Cancelled, terminal.Kind);
        Assert.Equal(GeospatialImportProgressStage.OpenPackage, terminal.Stage);
    }

    [Fact]
    public void CancelledRuns_LeaveCurrentDocumentUntouched()
    {
        var reference = BuildReferencePackage();
        var current = EditorMap.OpenPackage(reference);
        var border = (int)current.MapFile.HeightMapData.BorderWidth;
        var cellI = 30 + border;
        var cellJ = 30 + border;
        var oldValue = current.MapFile.HeightMapData.Elevations[cellI, cellJ];
        current.MarkDirty();
        current.UndoStack.Push(new HeightEdit(current, cellI, cellJ, oldValue, (ushort)(oldValue + 7)));

        var dirty = current.IsDirty;
        var canUndo = current.UndoStack.CanUndo;
        var canRedo = current.UndoStack.CanRedo;
        var mapFile = current.MapFile;
        var elevation = current.MapFile.HeightMapData.Elevations[cellI, cellJ];

        RunCancelledAtStage(
            GeospatialImportProgressStage.GenerateChunks,
            Path.Combine(_scratchRoot, "temp-current-doc-chunks"),
            out _,
            out _);
        RunCancelAfterOpen(Path.Combine(_scratchRoot, "temp-current-doc-open"));

        Assert.Equal(dirty, current.IsDirty);
        Assert.Equal(canUndo, current.UndoStack.CanUndo);
        Assert.Equal(canRedo, current.UndoStack.CanRedo);
        Assert.True(ReferenceEquals(current.MapFile, mapFile));
        Assert.Equal(elevation, current.MapFile.HeightMapData.Elevations[cellI, cellJ]);
    }

    [Fact]
    public void Cancel_WithCleanupFailure_PostsNoTerminalNotification_ReportsSurvivingPaths()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel-cleanup");

        try
        {
            var locked = Path.Combine(tempRoot, "locked");
            Directory.CreateDirectory(locked);
            File.WriteAllText(Path.Combine(locked, "keep.txt"), "x");
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            using var source = new CancellationTokenSource();
            var progress = new RecordingProgress(value =>
            {
                if (value.Kind == GeospatialImportProgressKind.StageStarted && value.Stage == GeospatialImportProgressStage.Convert)
                {
                    source.Cancel();
                }
            });

            var result = WorldBuilderGeospatialImporter.Run(
                new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
                tempRoot,
                EditorMap.OpenPackageAsUnsaved,
                (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
                source.Token,
                progress);

            Assert.True(result.Cancelled);
            Assert.False(result.TempDirectoriesRemoved);
            Assert.Contains(
                result.Diagnostics,
                diagnostic =>
                    diagnostic.Stage == GeospatialImportStage.Cleanup
                    && diagnostic.Code == GeospatialImportDiagnosticCodes.CleanupFailed
                    && Path.Exists(diagnostic.SourcePath));
            Assert.DoesNotContain(
                progress.Notifications,
                value => value.Kind is GeospatialImportProgressKind.Completed or GeospatialImportProgressKind.Cancelled);

            var last = progress.Notifications[^1];
            Assert.Equal(GeospatialImportProgressKind.StageStarted, last.Kind);
            Assert.Equal(GeospatialImportProgressStage.Convert, last.Stage);
        }
        finally
        {
            RestoreDirectoryPermissions(tempRoot);
        }
    }

    [Fact]
    public void UnrelatedOperationCanceledException_IsNotMasked_AndTempRootIsRemoved()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-unrelated-oce");

        Assert.ThrowsAny<OperationCanceledException>(
            () => WorldBuilderGeospatialImporter.Run(
                new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
                tempRoot,
                _ => throw new OperationCanceledException("unrelated"),
                (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
                CancellationToken.None,
                null));

        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void Cancel_FromCompletedNotification_IsLate_AndDoesNotChangeTheResult()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-late-cancel");
        using var source = new CancellationTokenSource();
        var progress = new RecordingProgress(value =>
        {
            if (value.Kind == GeospatialImportProgressKind.Completed)
            {
                source.Cancel();
            }
        });

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved,
            (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
            source.Token,
            progress);

        Assert.True(result.Success, Format(result.Diagnostics));
        Assert.NotNull(result.Document);
        Assert.False(result.Cancelled);
        Assert.True(result.TempDirectoriesRemoved);
        Assert.Equal(GeospatialImportProgressKind.Completed, progress.Notifications[^1].Kind);
    }

    /// <summary>
    /// Runs the full internal overload and cancels the source from the stage-start
    /// notification of the given stage; returns the result, the package opener call
    /// count, and the recording progress.
    /// </summary>
    private WorldBuilderGeospatialImportResult RunCancelledAtStage(
        GeospatialImportProgressStage cancelAtStage,
        string tempRoot,
        out int openerCalls,
        out RecordingProgress progress)
    {
        using var source = new CancellationTokenSource();
        var calls = 0;
        progress = new RecordingProgress(value =>
        {
            if (value.Kind == GeospatialImportProgressKind.StageStarted && value.Stage == cancelAtStage)
            {
                source.Cancel();
            }
        });

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            packageDirectory =>
            {
                calls++;
                return EditorMap.OpenPackageAsUnsaved(packageDirectory);
            },
            (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
            source.Token,
            progress);

        openerCalls = calls;
        return result;
    }

    private WorldBuilderGeospatialImportResult RunCancelAfterOpen(string tempRoot)
    {
        using var source = new CancellationTokenSource();

        return WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            packageDirectory =>
            {
                var document = EditorMap.OpenPackageAsUnsaved(packageDirectory);
                source.Cancel();
                return document;
            },
            (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
            source.Token,
            new RecordingProgress());
    }

    private static void AssertCancelledAtStage(
        WorldBuilderGeospatialImportResult result,
        GeospatialImportProgressStage stage,
        GeospatialImportStage expectedDiagnosticStage,
        string tempRoot,
        int openerCalls,
        RecordingProgress progress)
    {
        Assert.True(result.Cancelled);
        Assert.Equal(stage, result.CancelledAt);
        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.True(result.TempDirectoriesRemoved);
        Assert.False(Directory.Exists(tempRoot));
        Assert.Equal(0, openerCalls);

        var diagnostic = result.Diagnostics[0];
        Assert.Equal(GeospatialImportDiagnosticCodes.Cancelled, diagnostic.Code);
        Assert.Equal(expectedDiagnosticStage, diagnostic.Stage);
        Assert.DoesNotContain(result.Diagnostics, entry => entry.Stage == GeospatialImportStage.Cleanup);

        var stages = Enum.GetValues<GeospatialImportProgressStage>();
        var expected = stages
            .Take(Array.IndexOf(stages, stage) + 1)
            .Select(value => new GeospatialImportProgress(value, GeospatialImportProgressKind.StageStarted))
            .Append(new GeospatialImportProgress(stage, GeospatialImportProgressKind.Cancelled));

        Assert.Equal(expected, progress.Notifications);
    }

    private string BuildReferencePackage()
    {
        var payloadDirectory = Path.Combine(_scratchRoot, "payload");
        var import = GeospatialImporter.Run(_fixture.ManifestPath, payloadDirectory);
        Assert.True(import.Success, Format(import.Diagnostics));

        var openBag = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payloadDirectory, openBag);
        Assert.NotNull(reader);

        var conversion = GeneratedMapPackageConverter.Convert(
            reader,
            "WbImport",
            Path.Combine(_scratchRoot, "reference-package"),
            TestTextureMap.Default,
            null);
        Assert.True(conversion.Success, string.Join(Environment.NewLine, conversion.Diagnostics));

        return conversion.PackageRoot!;
    }

    private static string Format(IReadOnlyList<GeospatialImportDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => diagnostic.ToString()));

    private static string Format(IReadOnlyList<GeoDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

    private static string[] TempImportRoots() =>
        Directory.GetDirectories(Path.GetTempPath(), "panopticon-worldbuilder-import-*")
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

    private static void RestoreDirectoryPermissions(string root)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(root))
        {
            return;
        }

        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            TrySetMode(directory, mode);
        }

        TrySetMode(root, mode);
    }

    private static void TrySetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class HeightEdit(EditorMap map, int i, int j, ushort oldValue, ushort newValue) : IMapEdit
    {
        public void Apply()
        {
            map.MapFile.HeightMapData.Elevations[i, j] = newValue;
            map.MarkDirty();
        }

        public void Revert()
        {
            map.MapFile.HeightMapData.Elevations[i, j] = oldValue;
        }
    }
}
