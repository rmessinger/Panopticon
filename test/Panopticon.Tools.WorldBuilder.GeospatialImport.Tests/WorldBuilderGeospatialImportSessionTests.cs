using Panopticon.Content.Importing.Maps;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Mods.Generals;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;
using Xunit.Abstractions;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Serializes every test that uses the default import temp root: the public importer
/// overload creates temporary roots under Path.GetTempPath(), which the import tests
/// enumerate before and after a run.
/// </summary>
[CollectionDefinition("WorldBuilderGeospatialImportSerial", DisableParallelization = true)]
public sealed class WorldBuilderGeospatialImportSerialCollection
{
    public const string Name = "WorldBuilderGeospatialImportSerial";
}

/// <summary>
/// Proves the staged import session: the candidate is isolated from any active document and
/// only handed over by Accept, a run settles into Previewing/Cancelled/Failed with progress
/// forwarded only while current, and late or superseded completions after Close are
/// discarded and cannot surface.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class WorldBuilderGeospatialImportSessionTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "WorldBuilderGeospatialImportSessionTests-" + Guid.NewGuid().ToString("N"));

    private readonly ITestOutputHelper _output;

    public WorldBuilderGeospatialImportSessionTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_scratchRoot);
    }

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
    public async Task Start_RunsToPreviewing_AndExposesCandidate()
    {
        using var session = new WorldBuilderGeospatialImportSession();
        var recording = new RecordingProgress();

        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), recording));
        Assert.Equal(1, session.Generation);
        Assert.True(session.IsRunning);
        Assert.False(session.IsClosed);

        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        var candidate = session.Candidate;
        Assert.NotNull(candidate);
        Assert.True(candidate.IsDirty);
        Assert.Null(candidate.FilePath);
        Assert.True(candidate.IsPackage);
        Assert.False(candidate.UndoStack.CanUndo);
        Assert.False(session.IsRunning);
        Assert.True(session.Result!.Success);
        Assert.Contains(recording.Notifications, value => value.Kind == GeospatialImportProgressKind.Completed);
    }

    [Fact]
    public async Task Start_WhileRunning_ReturnsFalse()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new WorldBuilderGeospatialImportSession((_, _, _) =>
        {
            gate.Task.Wait(TimeSpan.FromSeconds(60));

            return Succeeded(NewSyntheticDocument());
        });

        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));
        Assert.False(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));

        gate.TrySetResult();
        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        session.Close();
        Assert.True(session.IsClosed);
    }

    [Fact]
    public async Task Accept_ReturnsCandidateExactlyOnce()
    {
        using var session = NewSuccessfulSession();
        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));

        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        var candidate = session.Candidate;
        Assert.NotNull(candidate);

        var accepted = session.Accept();
        Assert.Same(candidate, accepted);
        Assert.Equal(GeospatialImportSessionState.Accepted, session.State);
        Assert.Null(session.Accept());
        Assert.Null(session.Candidate);
        Assert.Null(session.Result);
    }

    [Fact]
    public async Task Discard_DropsCandidate()
    {
        using var session = NewSuccessfulSession();
        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));

        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        Assert.True(session.Discard());
        Assert.Equal(GeospatialImportSessionState.Discarded, session.State);
        Assert.Null(session.Candidate);
        Assert.Null(session.Result);
        Assert.False(session.Discard());
    }

    [Fact]
    public async Task Cancel_DuringProgress_SettlesCancelled_WithoutCandidate()
    {
        using var session = new WorldBuilderGeospatialImportSession();
        var recording = new RecordingProgress(value =>
        {
            if (value.Kind == GeospatialImportProgressKind.StageStarted && value.Stage == GeospatialImportProgressStage.GenerateChunks)
            {
                session.Cancel();
            }
        });

        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), recording));

        Assert.Equal(GeospatialImportSessionState.Cancelled, await session.Completion!);

        Assert.True(session.Result!.Cancelled);
        Assert.Null(session.Candidate);
        Assert.Equal(GeospatialImportSessionState.Cancelled, session.State);
    }

    [Fact]
    public async Task Close_WhileRunning_DiscardsLateCompletion()
    {
        var reference = BuildReferencePackage();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new WorldBuilderGeospatialImportSession((_, _, _) =>
        {
            gate.Task.Wait(TimeSpan.FromSeconds(60));

            return Succeeded(EditorMap.OpenPackageAsUnsaved(reference));
        });

        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));
        session.Close();

        gate.TrySetResult();

        Assert.Equal(GeospatialImportSessionState.Closed, await session.Completion!);
        Assert.True(session.IsClosed);
        Assert.Equal(GeospatialImportSessionState.Closed, session.State);
        Assert.Null(session.Result);
        Assert.Null(session.Candidate);
    }

    [Fact]
    public async Task Close_SuppressesLateProgressNotifications()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new WorldBuilderGeospatialImportSession((options, _, progress) =>
        {
            gate.Task.Wait(TimeSpan.FromSeconds(60));
            progress?.Report(new GeospatialImportProgress(GeospatialImportProgressStage.Convert, GeospatialImportProgressKind.StageStarted));

            return Cancelled(options.ManifestPath);
        });

        var recording = new RecordingProgress();
        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), recording));
        session.Close();

        gate.TrySetResult();

        Assert.Equal(GeospatialImportSessionState.Closed, await session.Completion!);
        Assert.Empty(recording.Notifications);
    }

    [Fact]
    public async Task Start_AfterClose_ReturnsFalse()
    {
        using var session = NewSuccessfulSession();
        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));

        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        session.Close();
        Assert.True(session.IsClosed);
        Assert.False(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));
        Assert.Equal(1, session.Generation);
    }

    [Fact]
    public async Task NewSession_GenerationStartsAtOne()
    {
        using var session = NewSuccessfulSession();
        Assert.Equal(0, session.Generation);
        Assert.Equal(GeospatialImportSessionState.Idle, session.State);
        Assert.Null(session.Completion);
        Assert.Null(session.Result);
        Assert.Null(session.Candidate);

        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));
        Assert.Equal(1, session.Generation);

        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        Assert.True(session.Discard());
        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));
        Assert.Equal(2, session.Generation);
        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);
    }

    [Fact]
    public async Task RunnerException_SettlesFailed_WithFault()
    {
        var thrown = new InvalidOperationException("boom");
        using var session = new WorldBuilderGeospatialImportSession((_, _, _) => throw thrown);

        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));

        Assert.Equal(GeospatialImportSessionState.Failed, await session.Completion!);

        Assert.Same(thrown, session.Fault);
        Assert.Equal(GeospatialImportSessionState.Failed, session.State);
        Assert.Null(session.Result);
        Assert.Null(session.Candidate);
        Assert.False(session.IsRunning);
    }

    [Fact]
    public async Task MissingManifest_SettlesFailed_WithTypedDiagnostics()
    {
        using var session = new WorldBuilderGeospatialImportSession();

        Assert.True(session.Start(new(Path.Combine(_scratchRoot, "missing.json"), "WbImport", TestTextureMap.Default)));

        Assert.Equal(GeospatialImportSessionState.Failed, await session.Completion!);

        Assert.Null(session.Fault);
        Assert.NotNull(session.Result);
        Assert.False(session.Result!.Success);
        Assert.NotEmpty(session.Result.Diagnostics);
        Assert.All(session.Result.Diagnostics, diagnostic => Assert.Equal(GeospatialImportStage.Manifest, diagnostic.Stage));
        Assert.Null(session.Candidate);
    }

    [Fact]
    public async Task Session_NeverTouchesTheActiveDocument()
    {
        var reference = BuildReferencePackage();
        var active = EditorMap.OpenPackage(reference);
        var border = (int)active.MapFile.HeightMapData.BorderWidth;
        var cellI = 30 + border;
        var cellJ = 30 + border;
        var oldValue = active.MapFile.HeightMapData.Elevations[cellI, cellJ];
        active.MarkDirty();
        active.UndoStack.Push(new HeightEdit(active, cellI, cellJ, oldValue, (ushort)(oldValue + 7)));
        Assert.True(active.UndoStack.CanUndo);

        var dirty = active.IsDirty;
        var canUndo = active.UndoStack.CanUndo;
        var mapFile = active.MapFile;
        var elevation = active.MapFile.HeightMapData.Elevations[cellI, cellJ];

        using var session = new WorldBuilderGeospatialImportSession();
        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));

        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        var accepted = session.Accept();
        Assert.NotNull(accepted);

        Assert.Equal(dirty, active.IsDirty);
        Assert.Equal(canUndo, active.UndoStack.CanUndo);
        Assert.True(ReferenceEquals(active.MapFile, mapFile));
        Assert.Equal(elevation, active.MapFile.HeightMapData.Elevations[cellI, cellJ]);
        Assert.NotSame(active, accepted);
        Assert.False(accepted.UndoStack.CanUndo);
    }

    [Fact]
    public async Task PreviewSummary_FromSuccessfulResult_ReportsExtentChunksAndDiagnostics()
    {
        using var session = new WorldBuilderGeospatialImportSession();
        Assert.True(session.Start(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)));

        Assert.Equal(GeospatialImportSessionState.Previewing, await session.Completion!);

        var result = session.Result!;
        var heights = result.Document!.MapFile.HeightMapData;
        var objects = result.Document.MapFile.ObjectsList.Objects;
        var summary = GeospatialImportPreviewSummary.FromResult(result);

        Assert.Equal((int)heights.Width, summary.LatticeWidth);
        Assert.Equal((int)heights.Height, summary.LatticeHeight);
        Assert.Equal((summary.LatticeWidth - 1) * 10d, summary.ExtentXGameUnits);
        Assert.Equal((summary.LatticeHeight - 1) * 10d, summary.ExtentYGameUnits);
        Assert.Equal(2, summary.ChunksX);
        Assert.Equal(2, summary.ChunksY);
        Assert.Equal(4, summary.ChunkCount);
        Assert.Equal(objects.Length, summary.ObjectCount);

        // Empirically verified: the converter places waypoint-typed ObjectsList entries only
        // for declared skirmish slots (AssetReference with Waypoint.ObjectTypeName and
        // waypointID/waypointName); mapped waypoint features become the interchange
        // WaypointSet and never materialize into the document, so this fixture document
        // carries no objects at all and the waypoint count is 0.
        Assert.Empty(objects);
        Assert.Equal(0, summary.EditorVisibleWaypointCount);

        var expectedErrors = result.ImportDiagnostics.Count(diagnostic => diagnostic.Severity == GeoSeverity.Error)
            + result.Diagnostics.Count(diagnostic => diagnostic.Stage != GeospatialImportStage.Cleanup);
        var expectedWarnings = result.ImportDiagnostics.Count(diagnostic => diagnostic.Severity == GeoSeverity.Warning);
        Assert.Equal(expectedErrors, summary.ErrorCount);
        Assert.Equal(expectedWarnings, summary.WarningCount);

        Assert.True(summary.HasImagery);
        Assert.True(summary.HasBuildings);
        Assert.NotEmpty(summary.Limitations);

        using var source = new CancellationTokenSource();
        source.Cancel();
        var cancelled = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), source.Token);
        Assert.True(cancelled.Cancelled);
        Assert.Throws<ArgumentException>(() => GeospatialImportPreviewSummary.FromResult(cancelled));
    }

    [Fact]
    public void TextureMaps_CreateDefault_ResolvesCatalogFromInstallation()
    {
        var installation = InstallationLocators.FindAllInstallations(GeneralsDefinition.Instance).FirstOrDefault();

        if (installation is null)
        {
            _output.WriteLine("No installed Generals installation was found; the default texture map was not resolved.");

            return;
        }

        var bag = new GeoDiagnosticBag();
        var textureMap = WorldBuilderGeospatialImportTextureMaps.CreateDefault(installation, bag);

        Assert.NotNull(textureMap);
        Assert.False(bag.HasErrors);
    }

    [Fact]
    public void CreateFromFile_RejectsOversizedFile()
    {
        var path = Path.Combine(_scratchRoot, "textures-oversized.json");
        File.WriteAllBytes(path, new byte[WorldBuilderGeospatialImportTextureMaps.MaxTexturesFileBytes + 1]);

        var bag = new GeoDiagnosticBag();

        // The installation stays null: the size bound is checked before the catalog loads.
        var textureMap = WorldBuilderGeospatialImportTextureMaps.CreateFromFile(path, null!, bag);

        Assert.Null(textureMap);
        var diagnostic = Assert.Single(bag.Items);
        Assert.Equal(WorldBuilderGeospatialImportTextureMaps.TexturesFileTooLarge, diagnostic.Code);
        Assert.Equal(GeoStage.Write, diagnostic.Stage);
        Assert.Equal(GeoSeverity.Error, diagnostic.Severity);
        Assert.Contains("1048576", diagnostic.Message);
    }

    private WorldBuilderGeospatialImportSession NewSuccessfulSession() =>
        new((_, _, _) => Succeeded(NewSyntheticDocument()));

    private static EditorMap NewSyntheticDocument() => EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10, GeneralsMapDefaults.DefaultTextureName));

    private static WorldBuilderGeospatialImportResult Succeeded(EditorMap document) =>
        WorldBuilderGeospatialImportResult.Succeeded(document, [], [], null, [], []);

    private static WorldBuilderGeospatialImportResult Cancelled(string manifestPath) =>
        WorldBuilderGeospatialImportResult.CreateCancelled(null, manifestPath, [], [], []);

    private string BuildReferencePackage()
    {
        var payloadDirectory = Path.Combine(_scratchRoot, "payload-" + Guid.NewGuid().ToString("N"));
        var import = GeospatialImporter.Run(_fixture.ManifestPath, payloadDirectory);
        Assert.True(import.Success, Format(import.Diagnostics));

        var openBag = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payloadDirectory, openBag);
        Assert.NotNull(reader);

        var conversion = GeneratedMapPackageConverter.Convert(
            reader,
            "WbImport",
            Path.Combine(_scratchRoot, "reference-package-" + Guid.NewGuid().ToString("N")),
            TestTextureMap.Default,
            null);
        Assert.True(conversion.Success, string.Join(Environment.NewLine, conversion.Diagnostics));

        return conversion.PackageRoot!;
    }

    private static string Format(IReadOnlyList<GeoDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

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
