using System.Numerics;
using Panopticon;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Mods.Generals;
using Panopticon.Terrain;
using Panopticon.Tools.WorldBuilder.Avalonia.ViewModels;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;
using Xunit.Abstractions;
using Environment = System.Environment;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Automated proof of the R4 milestone on ONE imported document: import through the
/// WorldBuilder pipeline, first Save As Package (setup only; the import-scoped document
/// and its retention survive on the instance), edits through the editor's tool surface
/// driven by pointer events with explicit world positions, edit-only undo and redo, a
/// second save of that same instance, reopen equality, stable supported generated assets,
/// waypoint identity on the edited final package, 300 fixed logic frames of real Game
/// play with package and scene invariants, and byte identity of the open retained
/// instance across an actually cancelled import (its serialization equals the saved
/// package).
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class WbImportRoundtripProofTests : IDisposable
{
    private const string RangerDefinitionName = "AmericaInfantryRanger";

    private const int ProofFrameCount = 300;

    private const int PlaySeed = 20261203;

    // Open terrain: clear of the fixture buildings (100..220, 100..160) and (1400..1500,
    // 1400..1480) and the impassable plaza (1595..2005, 395..805); the mapped waypoints sit
    // at (1500, 300) and (2300, 900), far outside the brush footprint.
    private const float BrushWorldX = 700f;

    private const float BrushWorldY = 500f;

    private const float PlaceWorldX = 760f;

    private const float PlaceWorldY = 540f;

    // The height brush stamp writes cells within RadiusCells of the centre; the stroke's
    // captured region reaches RadiusCells + 1, so this box bounds every cell the edit can touch.
    private const int BrushFootprintReach = 6;

    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "WbImportRoundtripProofTests-" + Guid.NewGuid().ToString("N"));

    private readonly ITestOutputHelper _output;

    public WbImportRoundtripProofTests(ITestOutputHelper output)
    {
        _output = output;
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
    public void Import_FirstSave_Edits_ThenSecondSave_ReopenEquality_StableGeneratedAssets_AndWaypointIdentity()
    {
        var record = Roundtrip(_scratchRoot);

        // (a) view-model undo boundary at the import swap: the prior document's edit is
        // unreachable, the imported document starts dirty, unsaved, package-addressed.
        Assert.True(record.DocumentDirtyAtImport);
        Assert.True(record.DocumentPackageAtImport);
        Assert.True(record.DocumentPathNullAtImport);
        Assert.False(record.VmCanUndoAtImport);
        Assert.False(record.DocumentCanUndoAtImport);
        Assert.NotNull(record.ImportReport);

        // (c) the first save is setup only: the same instance stays current, its retention
        // survives on the instance, and the report instance is unchanged.
        Assert.True(record.CurrentMapIsDocumentAtFirstSave);
        Assert.False(record.DocumentDirtyAtFirstSave);
        Assert.NotNull(record.GeneratedContentAtFirstSave);
        Assert.True(record.ReportInstanceKeptAtFirstSave);
        Assert.False(record.ReportRetainedAcrossReloadAtFirstSave);

        // (d) the tool edits landed.
        Assert.True(record.ChangedCells > 0, "the height brush stroke changed no cell.");
        Assert.Equal(record.UneditedObjectCount + 1, record.ObjectCountAfterEdits);
        Assert.True(record.VmCanUndoAfterEdits);

        // (e) edit-only undo and redo through the view model.
        Assert.Equal(record.UneditedObjectCount, record.ObjectCountAfterObjectUndo);
        Assert.True(record.HeightsRestoredByUndo);
        Assert.False(record.CanUndoAfterBothUndos);
        Assert.True(record.ExtraUndoChangedNothing);
        Assert.True(record.CanRedoAfterUndos);
        Assert.True(record.MoundRestoredByRedo);
        Assert.True(record.ObjectRestoredByRedo);
        Assert.True(record.VmCanUndoAfterRedos);

        // (f) second save of the same instance; the reopened package equals the edited state.
        var reopened = EditorMap.OpenPackage(record.PackageFinalPath);
        Assert.False(reopened.IsDirty);
        MapEquality.AssertSameMap(record.Document, reopened);
        Assert.Equal(record.AuthoredValue, reopened.MapFile.HeightMapData.Elevations[record.CenterI, record.CenterJ]);
        var reopenedObject = Assert.Single(
            reopened.MapFile.ObjectsList.Objects,
            mapObject => mapObject.TypeName == record.AuthoredObjectTypeName);
        Assert.Equal(record.AuthoredObjectPosition, reopenedObject.Position);
        Assert.Equal(record.Document.MapIniContent, reopened.MapIniContent);
        Assert.Equal(record.Document.MapStrContent, reopened.MapStrContent);

        // (g) stable generated assets across the edit; heights differ only in the brush footprint.
        GeneratedPackageParity.AssertGeneratedOnlyMembersIdentical(record.PackageFirstPath, record.PackageFinalPath, "first vs final");
        GeneratedPackageParity.AssertGeneratedMembersIdentical(record.ReferencePath, record.PackageFinalPath);
        GeneratedPackageParity.AssertRetainedMembers(
            PackageAssetHashes.Compute(record.ReferencePath),
            PackageAssetHashes.Compute(record.PackageFinalPath),
            "retained final");

        var firstHeights = EditorMap.OpenPackage(record.PackageFirstPath).MapFile.HeightMapData.Elevations;
        var finalHeights = reopened.MapFile.HeightMapData.Elevations;
        var differingInFootprint = 0;

        for (var j = 0; j < finalHeights.GetLength(1); j++)
        {
            for (var i = 0; i < finalHeights.GetLength(0); i++)
            {
                if (firstHeights[i, j] == finalHeights[i, j])
                {
                    continue;
                }

                var inFootprint = Math.Abs(i - record.CenterI) <= BrushFootprintReach
                    && Math.Abs(j - record.CenterJ) <= BrushFootprintReach;
                Assert.True(inFootprint, $"Heights differ outside the brush footprint at ({i}, {j}).");
                differingInFootprint++;
            }
        }

        Assert.Equal(record.ChangedCells, differingInFootprint);
        _output.WriteLine($"edit: {record.ChangedCells} cells changed, brush centre ({record.CenterI}, {record.CenterJ}), authored height {record.AuthoredValue}.");

        // (h) waypoint identity on the edited final package.
        GeneratedPackageParity.AssertMappedWaypointsIdentical(record.ReferencePath, record.PackageFinalPath, "reference vs final");
        GeneratedPackageParity.AssertMappedWaypointsIdentical(record.PackageFirstPath, record.PackageFinalPath, "first vs final");
        var waypoints = new PackageReader(record.PackageFinalPath).Read().Waypoints;
        Assert.NotNull(waypoints);
        var byName = waypoints.Waypoints.ToDictionary(waypoint => waypoint.Name);
        Assert.Equal(2, byName.Count);
        Assert.Equal(1500d, byName["Player_1_Start"].X.Value, 2);
        Assert.Equal(300d, byName["Player_1_Start"].Y.Value, 2);
        Assert.Equal(2300d, byName["Player_2_Start"].X.Value, 2);
        Assert.Equal(900d, byName["Player_2_Start"].Y.Value, 2);

        // (i) byte stability across independent imports.
        var second = Roundtrip(Path.Combine(_scratchRoot, "second-run"));
        var finalHashesA = PackageAssetHashes.Compute(record.PackageFinalPath);
        var finalHashesB = PackageAssetHashes.Compute(second.PackageFinalPath);
        var keys = finalHashesA.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.Equal(keys, finalHashesB.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList());
        GeneratedPackageParity.AssertSameHashes(finalHashesA, finalHashesB, keys, "independent final packages");
        _output.WriteLine($"independent imports: {keys.Count} files byte-identical in both final packages.");
    }

    [InstalledGeneralsFact]
    public void EditedPackage_LoadsThroughTheViewportPreviewPath_AndRuns300FixedLogicFrames_WithSceneInvariants()
    {
        var record = Roundtrip(_scratchRoot);
        var installation = GameInstallation.FindAll([GeneralsDefinition.Instance]).FirstOrDefault();
        Assert.True(
            installation is not null,
            "No Generals installation found; set CNC_GENERALS_PATH (the Program.cs pattern).");

        var play = PlayFixedFrames(installation!, _scratchRoot, record.PackageFinalPath, record);
        AssertSceneInvariants(play, record, "final");
        var delta = play.EndFrame - play.StartFrame;
        Assert.True(delta >= ProofFrameCount, $"The final package advanced only {delta} logic frames in {ProofFrameCount} updates.");
        Assert.True(delta == ProofFrameCount, $"Fixed-step mode must advance exactly one frame per update; got {delta} frames in {ProofFrameCount} updates.");
        _output.WriteLine(
            $"final package: {ProofFrameCount} updates advanced {delta} logic frames (frames {play.StartFrame} -> {play.EndFrame}); "
            + $"object count {play.Samples[0].ObjectCount} at every sample; ranger at {play.Samples[0].RangerTranslation}.");

        var replay = PlayFixedFrames(installation!, _scratchRoot, record.PackageFinalPath, record);
        AssertSceneInvariants(replay, record, "final replay");
        Assert.Equal(play.Samples, replay.Samples);
        Assert.Equal(delta, replay.EndFrame - replay.StartFrame);
        _output.WriteLine($"determinism: the second play sampled identical translations and the same {delta}-frame delta.");

        var baseline = PlayFixedFrames(installation!, _scratchRoot, record.PackageFirstPath, record);
        Assert.All(baseline.Samples, sample => Assert.Equal(0, sample.RangerCount));
        Assert.Equal(baseline.Samples[0].ObjectCount, baseline.Samples[^1].ObjectCount);
        Assert.Equal((uint)ProofFrameCount, baseline.EndFrame - baseline.StartFrame);
        _output.WriteLine($"baseline (unedited): {baseline.EndFrame - baseline.StartFrame} logic frames, zero rangers.");
    }

    [Fact]
    public void CancelledImport_LeavesTheOpenDocumentByteIdentical()
    {
        var record = Roundtrip(_scratchRoot);

        // The open document is the retained edited instance itself, not an ordinary reopen:
        // clean after the second save, still carrying the retained generated content, with
        // the two redone edits on its undo stack. Its serialization is the full package and
        // can be compared with the saved package on disk.
        var document = record.Document;
        var vm = new EditorViewModel();
        vm.CurrentMap = document;
        vm.StatusMessage = "Opened package";
        var reportBefore = vm.ImportReport;
        var canUndoBefore = vm.CanUndo;
        Assert.False(document.IsDirty);
        Assert.NotNull(document.PackageContext?.Generated);
        Assert.True(canUndoBefore);

        var snapshotADirectory = Path.Combine(_scratchRoot, "snapshot-a");
        MapPackageConverter.SavePackage(document.MapFile, snapshotADirectory, document.MapIniContent, document.MapStrContent, document.PackageContext);
        var hashesA = PackageAssetHashes.Compute(snapshotADirectory);
        var savedHashes = PackageAssetHashes.Compute(record.PackageFinalPath);
        var snapshotKeys = hashesA.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();
        Assert.Equal(savedHashes.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList(), snapshotKeys);
        GeneratedPackageParity.AssertSameHashes(savedHashes, hashesA, snapshotKeys, "serialized retained document vs saved package");
        _output.WriteLine($"snapshot a: {snapshotKeys.Count} files, hash-identical to the saved package.");

        // An actually cancelled import: the token is cancelled when the GenerateChunks stage
        // starts, through the same full internal overload the dialog drives.
        var tempRoot = Path.Combine(_scratchRoot, "temp-cancel");
        using var source = new CancellationTokenSource();
        var progress = new RecordingProgress(value =>
        {
            if (value.Kind == GeospatialImportProgressKind.StageStarted && value.Stage == GeospatialImportProgressStage.GenerateChunks)
            {
                source.Cancel();
            }
        });

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbCancelled", TestTextureMap.Default),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved,
            (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
            source.Token,
            progress);

        Assert.True(result.Cancelled);
        Assert.Equal(GeospatialImportProgressStage.GenerateChunks, result.CancelledAt);
        Assert.False(Directory.Exists(tempRoot));

        // The dialog semantics for a cancelled outcome: only the status changes; the
        // retained instance keeps its undo history, its retention, and its report.
        vm.StatusMessage = "Import cancelled: the current map was kept.";
        Assert.True(ReferenceEquals(vm.CurrentMap, document));
        Assert.False(document.IsDirty);
        Assert.Equal(canUndoBefore, vm.CanUndo);
        Assert.NotNull(document.PackageContext?.Generated);
        Assert.True(ReferenceEquals(reportBefore, vm.ImportReport), "the cancelled import changed the attached report.");

        var snapshotBDirectory = Path.Combine(_scratchRoot, "snapshot-b");
        MapPackageConverter.SavePackage(document.MapFile, snapshotBDirectory, document.MapIniContent, document.MapStrContent, document.PackageContext);
        var hashesB = PackageAssetHashes.Compute(snapshotBDirectory);

        Assert.Equal(snapshotKeys, hashesB.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList());
        GeneratedPackageParity.AssertSameHashes(hashesA, hashesB, snapshotKeys, "open retained document across cancelled import");
        Assert.True(
            File.ReadAllBytes(Path.Combine(snapshotADirectory, "manifest.json"))
                .SequenceEqual(File.ReadAllBytes(Path.Combine(snapshotBDirectory, "manifest.json"))),
            "manifest.json bytes differ across the cancelled import.");
        _output.WriteLine($"cancelled import: {snapshotKeys.Count} files byte-identical across snapshots a and b.");
    }

    /// <summary>
    /// Performs the one-document flow on a fresh view model and records every boundary
    /// observation: import through the WorldBuilder pipeline, first Save As Package (setup
    /// only), tool-surface edits, edit-only undo and redo through the view model, and the
    /// second save of that same instance.
    /// </summary>
    private RoundtripRecord Roundtrip(string scratchRoot)
    {
        var reference = GeneratedPackageParity.ReferencePackage(_fixture, scratchRoot);
        var result = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbRoundtrip", TestTextureMap.Default));
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.ToString())));
        var document = result.Document!;

        // (a) the import lands through the view model the way MainWindow applies it; a prior
        // document holding one real edit must not bleed into the imported document.
        var vm = new EditorViewModel();
        var prior = EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10, GeneralsMapDefaults.DefaultTextureName));
        vm.CurrentMap = prior;
        PushPriorEdit(prior);
        Assert.True(vm.CanUndo, "the prior document's edit did not raise CanUndo.");

        vm.CurrentMap = document;
        var documentDirtyAtImport = document.IsDirty;
        var documentPackageAtImport = document.IsPackage;
        var documentPathNullAtImport = document.FilePath is null;
        var vmCanUndoAtImport = vm.CanUndo;
        var documentCanUndoAtImport = document.UndoStack.CanUndo;
        Assert.True(vm.AttachImportReport(result, document));
        var importReport = vm.ImportReport;
        Assert.NotNull(importReport);

        // (b) the unedited imported document equals the converter-output reference package.
        MapEquality.AssertSameMap(document, EditorMap.OpenPackage(reference));

        // First save: setup only; the import-scoped document and its retention survive on the instance.
        var packageFirst = Path.Combine(scratchRoot, "package-first");
        document.SaveAsPackage(packageFirst);

        var currentMapIsDocumentAtFirstSave = ReferenceEquals(vm.CurrentMap, document);
        var documentDirtyAtFirstSave = document.IsDirty;
        var generatedContentAtFirstSave = document.PackageContext?.Generated;
        var reportInstanceKeptAtFirstSave = ReferenceEquals(importReport, vm.ImportReport);
        var reportRetainedAcrossReloadAtFirstSave = vm.ReportRetainedAcrossReload;

        var heightMapData = document.MapFile.HeightMapData;
        var uneditedHeights = (ushort[,])heightMapData.Elevations.Clone();
        var uneditedObjectCount = document.MapFile.ObjectsList.Objects.Length;

        // (d) edits through the editor's tool surface: pointer events with explicit world
        // positions, the ScreenshotPackageEditWorkflow pattern.
        var border = (int)heightMapData.BorderWidth;
        var brush = new HeightBrushTool
        {
            Mode = HeightBrushMode.Mound,
            Brush = { RadiusCells = 5, Strength = 1f, HeightDelta = 40 },
        };
        var brushWorld = new Vector3(BrushWorldX, BrushWorldY, 0f);
        brush.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, brushWorld), document);
        brush.OnPointerUp(PointerEvent(ViewportPointerEventType.Up, brushWorld), document);

        var centerI = (int)(brushWorld.X / HeightMap.HorizontalScale) + border;
        var centerJ = (int)(brushWorld.Y / HeightMap.HorizontalScale) + border;
        var authoredValue = heightMapData.Elevations[centerI, centerJ];

        var placer = new PlaceObjectTool { SelectedObjectType = RangerDefinitionName };
        var placeWorld = new Vector3(PlaceWorldX, PlaceWorldY, 0f);
        placer.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, placeWorld), document);

        var authoredObject = Assert.Single(
            document.MapFile.ObjectsList.Objects,
            mapObject => mapObject.TypeName == RangerDefinitionName);
        var changedCells = CountChangedCells(uneditedHeights, heightMapData.Elevations);
        var vmCanUndoAfterEdits = vm.CanUndo;
        var objectCountAfterEdits = document.MapFile.ObjectsList.Objects.Length;

        // (e) edit-only undo and redo through the view model; the flow continues from the
        // edited state so the second save carries both edits.
        vm.Undo();
        var objectCountAfterObjectUndo = document.MapFile.ObjectsList.Objects.Length;
        vm.Undo();
        var heightsRestoredByUndo = SameHeights(uneditedHeights, heightMapData.Elevations);
        var canUndoAfterBothUndos = vm.CanUndo;

        vm.Undo(); // a further undo with an empty stack changes nothing and must not throw.
        var extraUndoChangedNothing = SameHeights(uneditedHeights, heightMapData.Elevations)
            && document.MapFile.ObjectsList.Objects.Length == uneditedObjectCount;
        var canRedoAfterUndos = vm.CanRedo;

        vm.Redo();
        var moundRestoredByRedo = heightMapData.Elevations[centerI, centerJ] == authoredValue;
        vm.Redo();
        var objectRestoredByRedo = document.MapFile.ObjectsList.Objects.Any(
            mapObject => mapObject.TypeName == authoredObject.TypeName && mapObject.Position == authoredObject.Position);
        var vmCanUndoAfterRedos = vm.CanUndo;

        // Second save of the same instance.
        var packageFinal = Path.Combine(scratchRoot, "package-final");
        document.SaveAsPackage(packageFinal);

        return new RoundtripRecord(
            reference,
            packageFirst,
            packageFinal,
            document,
            vm,
            importReport,
            documentDirtyAtImport,
            documentPackageAtImport,
            documentPathNullAtImport,
            vmCanUndoAtImport,
            documentCanUndoAtImport,
            currentMapIsDocumentAtFirstSave,
            documentDirtyAtFirstSave,
            generatedContentAtFirstSave,
            reportInstanceKeptAtFirstSave,
            reportRetainedAcrossReloadAtFirstSave,
            uneditedHeights,
            uneditedObjectCount,
            centerI,
            centerJ,
            authoredValue,
            authoredObject.TypeName,
            authoredObject.Position,
            changedCells,
            objectCountAfterEdits,
            vmCanUndoAfterEdits,
            objectCountAfterObjectUndo,
            heightsRestoredByUndo,
            canUndoAfterBothUndos,
            extraUndoChangedNothing,
            canRedoAfterUndos,
            moundRestoredByRedo,
            objectRestoredByRedo,
            vmCanUndoAfterRedos);
    }

    /// <summary>
    /// Boots a real Game on the saved package (the runtime's directory-package load branch)
    /// and plays it in the engine's fixed-step mode: exactly one logic frame advances per
    /// Update call regardless of wall-clock time, the mode the viewport renderer and the
    /// deterministic proofs use. Scene2D windows are popped, one throwaway update flushes
    /// the accumulator left by the map load, and the scene is sampled at frames
    /// 0, 100, 200 and 300.
    /// </summary>
    private PlayResult PlayFixedFrames(
        GameInstallation installation,
        string scratchRoot,
        string packagePath,
        RoundtripRecord record)
    {
        var userRoot = Path.Combine(scratchRoot, "user-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(userRoot);

        using var game = new Game(
            installation,
            null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            null!);

        game.StartSinglePlayerGame(packagePath, PlaySeed);

        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.StartRun();
        game.EnableFixedLogicTimestep();

        while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
        {
            game.Scene2D.WndWindowManager.PopWindow();
        }

        // One throwaway frame flushes the fixed-timestep accumulator left over from map load.
        game.Update(Array.Empty<InputMessage>());

        var startFrame = game.GameLogic.CurrentFrame.Value;
        var samples = new List<SceneSample> { SampleScene(game, 0, record) };

        for (var frame = 1; frame <= ProofFrameCount; frame++)
        {
            game.Update(Array.Empty<InputMessage>());

            if (frame % 100 == 0)
            {
                samples.Add(SampleScene(game, frame, record));
            }
        }

        return new PlayResult(samples, startFrame, game.GameLogic.CurrentFrame.Value);
    }

    private void AssertSceneInvariants(PlayResult play, RoundtripRecord record, string label)
    {
        var firstCount = play.Samples[0].ObjectCount;

        foreach (var sample in play.Samples)
        {
            Assert.True(sample.RangerCount == 1, $"[{label}] frame {sample.Frame}: {sample.RangerCount} rangers.");
            Assert.True(sample.RangerAlive, $"[{label}] frame {sample.Frame}: the ranger is not alive.");
            Assert.True(
                Math.Abs(sample.RangerTranslation.X - record.AuthoredObjectPosition.X) <= 0.5f,
                $"[{label}] frame {sample.Frame}: ranger X {sample.RangerTranslation.X} vs authored {record.AuthoredObjectPosition.X}.");
            Assert.True(
                Math.Abs(sample.RangerTranslation.Y - record.AuthoredObjectPosition.Y) <= 0.5f,
                $"[{label}] frame {sample.Frame}: ranger Y {sample.RangerTranslation.Y} vs authored {record.AuthoredObjectPosition.Y}.");
            Assert.Equal(record.AuthoredValue, sample.BrushElevation);
            Assert.Equal(firstCount, sample.ObjectCount);
        }
    }

    private static SceneSample SampleScene(Game game, int frame, RoundtripRecord record)
    {
        var objects = game.Scene3D.GameObjects.Objects.ToArray();
        var ranger = objects.FirstOrDefault(gameObject => gameObject.Definition.Name == RangerDefinitionName);
        return new SceneSample(
            frame,
            objects.Length,
            objects.Count(gameObject => gameObject.Definition.Name == RangerDefinitionName),
            ranger?.Translation ?? default,
            ranger is { } present && !present.IsEffectivelyDead,
            game.TerrainLogic.HeightMap.GetElevation(record.CenterI, record.CenterJ));
    }

    /// <summary>Pushes one real one-cell elevation edit on the prior document's undo stack.</summary>
    private static void PushPriorEdit(EditorMap prior)
    {
        var heightMap = prior.MapFile.HeightMapData;
        var x = heightMap.Elevations.GetLength(0) / 2;
        var y = heightMap.Elevations.GetLength(1) / 2;
        prior.UndoStack.Push(HeightMapEdit.Capture(
            heightMap,
            x,
            y,
            1,
            1,
            elevations => elevations[x, y] = elevations[x, y] == 42 ? (ushort)43 : (ushort)42,
            "roundtrip-proof prior edit"));
    }

    private static ViewportPointerEvent PointerEvent(ViewportPointerEventType eventType, Vector3 worldPosition) => new()
    {
        Position = new Vector2(worldPosition.X, worldPosition.Y),
        EventType = eventType,
        Button = ViewportMouseButton.Left,
        WorldPosition = worldPosition,
    };

    private static int CountChangedCells(ushort[,] before, ushort[,] after)
    {
        var count = 0;

        for (var j = 0; j < after.GetLength(1); j++)
        {
            for (var i = 0; i < after.GetLength(0); i++)
            {
                if (before[i, j] != after[i, j])
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static bool SameHeights(ushort[,] expected, ushort[,] actual)
    {
        if (expected.GetLength(0) != actual.GetLength(0) || expected.GetLength(1) != actual.GetLength(1))
        {
            return false;
        }

        for (var j = 0; j < actual.GetLength(1); j++)
        {
            for (var i = 0; i < actual.GetLength(0); i++)
            {
                if (expected[i, j] != actual[i, j])
                {
                    return false;
                }
            }
        }

        return true;
    }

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

    /// <summary>The one-document flow's paths, live document, and per-stage boundary observations.</summary>
    private sealed record RoundtripRecord(
        string ReferencePath,
        string PackageFirstPath,
        string PackageFinalPath,
        EditorMap Document,
        EditorViewModel Vm,
        GeospatialImportReport ImportReport,
        bool DocumentDirtyAtImport,
        bool DocumentPackageAtImport,
        bool DocumentPathNullAtImport,
        bool VmCanUndoAtImport,
        bool DocumentCanUndoAtImport,
        bool CurrentMapIsDocumentAtFirstSave,
        bool DocumentDirtyAtFirstSave,
        GeneratedPackageContent? GeneratedContentAtFirstSave,
        bool ReportInstanceKeptAtFirstSave,
        bool ReportRetainedAcrossReloadAtFirstSave,
        ushort[,] UneditedHeights,
        int UneditedObjectCount,
        int CenterI,
        int CenterJ,
        ushort AuthoredValue,
        string AuthoredObjectTypeName,
        Vector3 AuthoredObjectPosition,
        int ChangedCells,
        int ObjectCountAfterEdits,
        bool VmCanUndoAfterEdits,
        int ObjectCountAfterObjectUndo,
        bool HeightsRestoredByUndo,
        bool CanUndoAfterBothUndos,
        bool ExtraUndoChangedNothing,
        bool CanRedoAfterUndos,
        bool MoundRestoredByRedo,
        bool ObjectRestoredByRedo,
        bool VmCanUndoAfterRedos);

    private sealed record SceneSample(
        int Frame,
        int ObjectCount,
        int RangerCount,
        Vector3 RangerTranslation,
        bool RangerAlive,
        int BrushElevation);

    private sealed record PlayResult(List<SceneSample> Samples, uint StartFrame, uint EndFrame);
}
