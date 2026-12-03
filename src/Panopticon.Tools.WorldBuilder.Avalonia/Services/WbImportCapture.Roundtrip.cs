using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Terrain;
using Panopticon.Tools.WorldBuilder.Avalonia.Controls;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tools.WorldBuilder.Avalonia.Services;

/// <summary>
/// WP1043 roundtrip capture: the user-visible proof of the R4 milestone on ONE imported
/// document. Import through the real command, first Save As Package as setup only,
/// pointer edits through the viewport, edit-only undo and redo, a second save, a fresh
/// reopen, real play, waypoint identity on the edited package, and byte identity across
/// a cancelled import. Activated with --wb-import-roundtrip; inert otherwise.
/// </summary>
internal static partial class WbImportCapture
{
    private static string? RequestedRoundtripOutputDirectory;
    private static string? RequestedRoundtripManifestPath;

    // Open terrain: clear of the fixture buildings (100..220, 100..160) and (1400..1500,
    // 1400..1480) and the impassable plaza (1595..2005, 395..805); the mapped waypoints
    // sit at (1500, 300) and (2300, 900), far outside the brush footprint.
    private const float RoundtripBrushWorldX = 700f;

    private const float RoundtripBrushWorldY = 500f;

    private const float RoundtripPlaceWorldX = 760f;

    private const float RoundtripPlaceWorldY = 540f;

    private const string RoundtripRangerType = "AmericaInfantryRanger";

    // The user-visible stroke raises the centre by 300 elevation units, about 12 game
    // units at this map's vertical scale, taller than the generated buildings.
    private const int RoundtripBrushHeightDelta = 300;

    private const float RoundtripCameraSiteX = 730f;

    private const float RoundtripCameraSiteY = 523f;

    // Close zoom for the site framing through the existing camera input: wheel notches
    // at the viewport centre each raise the camera one increment closer (LookAtTranslator
    // maps positive wheel spin to TacticalView.ZoomIn), so the ~120-unit mound footprint
    // fills a good part of the frame at the default pitch. Reduce if the centre pick
    // drifts off the CenterOn target.
    private const int RoundtripZoomNotches = 9;

    /// <summary>Captures the roundtrip request before any window exists (the Request pattern).</summary>
    internal static void RequestRoundtrip(string outputDirectory, string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        RequestedRoundtripOutputDirectory = outputDirectory;
        RequestedRoundtripManifestPath = manifestPath;
    }

    /// <summary>Schedules the roundtrip capture once the main window is open; false when inert.</summary>
    internal static bool TryStartRoundtrip(MainWindow window)
    {
        if (RequestedRoundtripOutputDirectory is null || RequestedRoundtripManifestPath is null)
        {
            return false;
        }

        _ = Dispatcher.UIThread.InvokeAsync(
            () => RunRoundtripAsync(window, RequestedRoundtripOutputDirectory, RequestedRoundtripManifestPath),
            DispatcherPriority.Loaded);
        return true;
    }

    private static async Task RunRoundtripAsync(
        MainWindow window,
        string outputDirectory,
        string manifestPath)
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        try
        {
            Directory.CreateDirectory(outputDirectory);

            // A rerun into a reused output directory must not mix runs: the frame ledger
            // appends and a previous failure's error file persists, so clear both first.
            var errorPath = Path.Combine(outputDirectory, "capture-error.txt");
            if (File.Exists(errorPath))
            {
                File.Delete(errorPath);
            }

            var ledgerPath = Path.Combine(outputDirectory, "roundtrip-frames", "state.txt");
            if (File.Exists(ledgerPath))
            {
                File.Delete(ledgerPath);
            }

            // The shared frame and state helpers resolve produced files against this path;
            // it stays null until now, so TryStart never schedules the other capture mode.
            RequestedOutputDirectory = outputDirectory;

            // a. Texture bindings for the dialog's real textures-file path; the fixture
            // maps its plaza zone to "paved", which the default map does not bind.
            var texturesPath = Path.Combine(outputDirectory, "textures.json");
            await File.WriteAllTextAsync(texturesPath, TexturesJson);
            Produced.Add($"{RelativePath(texturesPath)} {new FileInfo(texturesPath).Length} bytes");

            // Initialize and advance the renderer so its one-time boot and LoadStatus
            // messages cannot overwrite a later stage's status line, then record the
            // window before the import.
            await WaitForFramesAsync(window.ViewportRenderer, 3);
            await CaptureAsync(window, "roundtrip/initial.png");

            // c. Import through the real dialog exactly like the existing flow's first import.
            var importedDialog = window.CreateImportDialog();
            Task? importedDrive = null;
            importedDialog.Opened += (_, _) => importedDrive = DriveAcceptAsync(importedDialog, tag: string.Empty);
            importedDialog.ApplyOptions(manifestPath, "WbRoundtrip", texturesPath, null);
            await importedDialog.ShowDialog(window);
            await importedDrive!;
            await window.ApplyAcceptedImportAsync(importedDialog);

            var imported = window.ViewModel.CurrentMap
                ?? throw new InvalidOperationException("The accepted import did not leave an active document.");
            var reportAtImport = window.ViewModel.ImportReport;
            await WaitForFramesAsync(window.ViewportRenderer, 3);
            await CaptureAsync(window, "roundtrip-imported/main.png");

            var viewport = window.ViewportForCapture;
            var centre = ViewportCentreForCapture();
            var preSavePick = PickCentre(window);
            WriteState(
                outputDirectory,
                "roundtrip-imported",
                $"Status: {window.ViewModel.StatusMessage}",
                $"Title: {window.ViewModel.Title}",
                $"Dirty: {imported.IsDirty}",
                $"FilePath: {imported.FilePath ?? "none"}",
                $"IsPackage: {imported.IsPackage}",
                $"CanUndo: {window.ViewModel.CanUndo}",
                $"CanRedo: {window.ViewModel.CanRedo}",
                $"ReportBound: {reportAtImport is not null}",
                $"PreSaveSceneLoaded: {preSavePick is not null}",
                $"PreSaveCenterPick: {DescribeWorld(preSavePick)}");

            // d. Pre-save pointer attempt (feasibility record): the unsaved document has no
            // 3D scene, so the real viewport pointer path must not change a cell.
            window.ViewModel.MoundTool.Brush.RadiusCells = 5;
            window.ViewModel.MoundTool.Brush.Strength = 1f;
            window.ViewModel.MoundTool.Brush.HeightDelta = RoundtripBrushHeightDelta;
            window.ViewModel.ActiveTool = window.ViewModel.MoundTool;
            var preSaveHeights = (ushort[,])imported.MapFile.HeightMapData.Elevations.Clone();
            InjectClick(viewport, centre);
            await WaitForFramesAsync(window.ViewportRenderer, 3);
            var preSaveCellsChanged = CountChangedCells(preSaveHeights, imported.MapFile.HeightMapData.Elevations);
            if (preSaveCellsChanged != 0)
            {
                throw new InvalidOperationException(
                    $"The pre-save pointer edit changed {preSaveCellsChanged} cells; "
                    + "the refused unsaved document must not edit.");
            }

            AppendState(
                outputDirectory,
                "roundtrip-imported",
                $"PreSavePointerEditCellsChanged: {preSaveCellsChanged}",
                $"PreSaveCanUndo: {window.ViewModel.CanUndo}",
                $"EditPath: {viewport.LastPointerInjectionPathForCapture}");

            // e. First Save As Package (setup only): the same instance keeps its retention,
            // its empty history, and its report; the scene loads for the first time.
            var packageDirectory = Path.Combine(outputDirectory, "saved-package");
            window.SaveAsPackageForCapture(packageDirectory);
            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-first-save/viewport.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-first-save/viewport.png");
            await CaptureAsync(window, "roundtrip-first-save/main.png");

            var scenePick = PickCentre(window);
            var sameInstanceAtSave = ReferenceEquals(window.ViewModel.CurrentMap, imported);
            var reportSameInstance = ReferenceEquals(reportAtImport, window.ViewModel.ImportReport);
            var retentionOnInstance = imported.PackageContext?.Generated is not null;
            if (!sameInstanceAtSave)
            {
                throw new InvalidOperationException("The first package save replaced the imported document instance.");
            }

            if (imported.IsDirty)
            {
                throw new InvalidOperationException("The first package save left the document dirty.");
            }

            if (!reportSameInstance)
            {
                throw new InvalidOperationException("The first package save changed the bound report instance.");
            }

            if (scenePick is null)
            {
                throw new InvalidOperationException("The 3D scene did not load on the first package save.");
            }

            if (!retentionOnInstance)
            {
                throw new InvalidOperationException("The first package save dropped the retained generated content.");
            }

            WriteState(
                outputDirectory,
                "roundtrip-first-save",
                $"Status: {window.ViewModel.StatusMessage}",
                $"SameDocumentInstance: {sameInstanceAtSave}",
                $"Dirty: {imported.IsDirty}",
                $"CanUndo: {window.ViewModel.CanUndo}",
                $"CanRedo: {window.ViewModel.CanRedo}",
                $"ReportBound: {window.ViewModel.ImportReport is not null}",
                $"ReportSameInstance: {reportSameInstance}",
                $"ReportRetainedAcrossReload: {window.ViewModel.ReportRetainedAcrossReload}",
                $"SceneLoaded: {scenePick is not null}",
                $"RetentionOnInstance: {retentionOnInstance}",
                $"CurrentLogicFrame: {window.ViewportRenderer.CurrentLogicFrame}");

            // f. Pointer edits through the real viewport path: a mound stroke, then a placed
            // ranger, both at the injected clicks' picked world positions.
            if (!window.ViewportRenderer.CenterOn(RoundtripBrushWorldX, RoundtripBrushWorldY))
            {
                throw new InvalidOperationException("CenterOn(700, 500) failed although the scene is loaded.");
            }

            ZoomInAtCentre(window);

            // The tactical camera glides after a CenterOn and a zoom; let it settle
            // before the site capture and the stroke so the frames compare like for like.
            await RenderFramesAsync(window.ViewportRenderer, 40);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-edit/site-before.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-edit/site-before.png");
            var pickedWorld = PickCentre(window)
                ?? throw new InvalidOperationException("The terrain pick at the render centre returned null.");
            var pickDistance = DistanceXy(pickedWorld, RoundtripBrushWorldX, RoundtripBrushWorldY);
            if (pickDistance > 15f)
            {
                throw new InvalidOperationException(
                    $"After {RoundtripZoomNotches} wheel notches the centre pick landed {Format(pickDistance)} game units "
                    + $"from the CenterOn target: {DescribeWorld(pickedWorld)}.");
            }

            var uneditedHeights = (ushort[,])imported.MapFile.HeightMapData.Elevations.Clone();
            var uneditedObjectCount = imported.MapFile.ObjectsList.Objects.Length;
            InjectClick(viewport, centre);
            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-edit/after-mound.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-edit/after-mound.png");

            var border = (int)imported.MapFile.HeightMapData.BorderWidth;
            var brushCellI = (int)(pickedWorld.X / HeightMap.HorizontalScale) + border;
            var brushCellJ = (int)(pickedWorld.Y / HeightMap.HorizontalScale) + border;
            if (brushCellI != 70 || brushCellJ != 50)
            {
                throw new InvalidOperationException(
                    $"The brush centre cell moved to ({brushCellI}, {brushCellJ}); the site must stay (70, 50).");
            }

            var centerElevationBefore = uneditedHeights[brushCellI, brushCellJ];
            var centerElevationAfter = imported.MapFile.HeightMapData.Elevations[brushCellI, brushCellJ];
            var changedCells = CountChangedCells(uneditedHeights, imported.MapFile.HeightMapData.Elevations);
            if (changedCells <= 0)
            {
                throw new InvalidOperationException("The mound stroke through the viewport changed no cell.");
            }

            window.ViewModel.PlaceObjectTool.SelectedObjectType = RoundtripRangerType;
            window.ViewModel.ActiveTool = window.ViewModel.PlaceObjectTool;
            if (!window.ViewportRenderer.CenterOn(RoundtripPlaceWorldX, RoundtripPlaceWorldY))
            {
                throw new InvalidOperationException("CenterOn(760, 540) failed although the scene is loaded.");
            }

            ZoomInAtCentre(window);

            // Settle the camera at the object framing before the injection.
            await RenderFramesAsync(window.ViewportRenderer, 40);
            InjectClick(viewport, centre);
            await RenderFramesAsync(window.ViewportRenderer, 5);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-edit/after-object.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-edit/after-object.png");

            var authoredObject = imported.MapFile.ObjectsList.Objects
                .Single(mapObject => mapObject.TypeName == RoundtripRangerType);
            var objectDistance = DistanceXy(authoredObject.Position, RoundtripPlaceWorldX, RoundtripPlaceWorldY);
            if (objectDistance > 10f)
            {
                throw new InvalidOperationException(
                    $"After {RoundtripZoomNotches} wheel notches the placed ranger landed {Format(objectDistance)} game units "
                    + $"from the CenterOn target: {DescribeWorld(authoredObject.Position)}.");
            }

            if (imported.MapFile.ObjectsList.Objects.Length != uneditedObjectCount + 1)
            {
                throw new InvalidOperationException(
                    "The placed ranger did not add exactly one object: "
                    + $"{uneditedObjectCount} -> {imported.MapFile.ObjectsList.Objects.Length}.");
            }

            if (!window.ViewModel.CanUndo)
            {
                throw new InvalidOperationException("The edits did not make the document undoable.");
            }

            WriteState(
                outputDirectory,
                "roundtrip-edit",
                $"EditPath: {viewport.LastPointerInjectionPathForCapture}",
                $"Camera: default pitch; zoom via {RoundtripZoomNotches} wheel notches at the viewport centre (existing camera input)",
                $"PickedWorld: {DescribeWorld(pickedWorld)}",
                $"ChangedCells: {changedCells}",
                $"BrushHeightDelta: {RoundtripBrushHeightDelta}",
                $"BrushCenterCell: ({brushCellI}, {brushCellJ})",
                $"CenterElevationBefore: {centerElevationBefore}",
                $"CenterElevationAfter: {centerElevationAfter}",
                $"ObjectCountBefore: {uneditedObjectCount}",
                $"ObjectCountAfter: {imported.MapFile.ObjectsList.Objects.Length}",
                $"AuthoredObject: {authoredObject.TypeName} at {DescribeWorld(authoredObject.Position)}",
                $"CanUndo: {window.ViewModel.CanUndo}",
                $"CanRedo: {window.ViewModel.CanRedo}",
                $"Status: {window.ViewModel.StatusMessage}");

            // g. Edit-only undo: the ranger, then the mound; a third undo is a no-op.
            window.ViewModel.Undo();
            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-undo/after-undo-1.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-undo/after-undo-1.png");
            var objectCountAfterFirstUndo = imported.MapFile.ObjectsList.Objects.Length;
            var canUndoAfterFirst = window.ViewModel.CanUndo;
            if (objectCountAfterFirstUndo != uneditedObjectCount)
            {
                throw new InvalidOperationException(
                    "The first undo did not remove the placed ranger: "
                    + $"{objectCountAfterFirstUndo} objects vs {uneditedObjectCount} before.");
            }

            window.ViewModel.Undo();
            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-undo/after-undo-2.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-undo/after-undo-2.png");
            var afterTwoUndos = (ushort[,])imported.MapFile.HeightMapData.Elevations.Clone();
            var heightsRestored = SameHeights(uneditedHeights, imported.MapFile.HeightMapData.Elevations);
            var canUndoAfterSecond = window.ViewModel.CanUndo;
            if (!heightsRestored)
            {
                throw new InvalidOperationException("The second undo did not restore every elevation.");
            }

            if (canUndoAfterSecond)
            {
                throw new InvalidOperationException("The undo stack still reports edits after both undos.");
            }

            window.ViewModel.Undo();
            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-undo/after-undo-3.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-undo/after-undo-3.png");
            var undo2Sha = Sha256Of(Path.Combine(outputDirectory, "frames", "roundtrip-undo", "after-undo-2.png"));
            var undo3Sha = Sha256Of(Path.Combine(outputDirectory, "frames", "roundtrip-undo", "after-undo-3.png"));
            var extraUndoChangedNothing = SameHeights(afterTwoUndos, imported.MapFile.HeightMapData.Elevations)
                && imported.MapFile.ObjectsList.Objects.Length == uneditedObjectCount
                && !window.ViewModel.CanUndo;
            if (!extraUndoChangedNothing)
            {
                throw new InvalidOperationException("A further undo with an empty stack changed the document.");
            }

            // Observation only: the separately rendered frames may legitimately differ
            // through engine animation even when the document state is unchanged.
            var extraUndoFramesIdentical = undo2Sha == undo3Sha;

            WriteState(
                outputDirectory,
                "roundtrip-undo",
                $"CanUndoAfterFirst: {canUndoAfterFirst}",
                $"CanUndoAfterSecond: {canUndoAfterSecond}",
                $"HeightsRestored: {heightsRestored}",
                $"ObjectCount: {imported.MapFile.ObjectsList.Objects.Length}",
                $"ExtraUndoChangedNothing: {extraUndoChangedNothing}",
                $"ExtraUndoFramesIdentical: {extraUndoFramesIdentical}",
                $"AfterUndo2FrameSha256: {undo2Sha}",
                $"AfterUndo3FrameSha256: {undo3Sha}");

            // h. Redo twice: the mound, then the ranger, are back.
            window.ViewModel.Redo();
            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-redo/after-redo-1.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-redo/after-redo-1.png");
            var moundRestored = imported.MapFile.HeightMapData.Elevations[brushCellI, brushCellJ] == centerElevationAfter;
            if (!moundRestored)
            {
                throw new InvalidOperationException("The first redo did not restore the mound elevation.");
            }

            window.ViewModel.Redo();
            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-redo/after-redo-2.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-redo/after-redo-2.png");
            var objectRestored = imported.MapFile.ObjectsList.Objects.Any(
                mapObject => mapObject.TypeName == authoredObject.TypeName
                    && mapObject.Position == authoredObject.Position);
            if (!objectRestored)
            {
                throw new InvalidOperationException("The second redo did not restore the placed ranger.");
            }

            if (!window.ViewModel.CanUndo || window.ViewModel.CanRedo)
            {
                throw new InvalidOperationException(
                    $"Redo boundary wrong: CanUndo {window.ViewModel.CanUndo}, CanRedo {window.ViewModel.CanRedo}.");
            }

            WriteState(
                outputDirectory,
                "roundtrip-redo",
                $"CanUndo: {window.ViewModel.CanUndo}",
                $"CanRedo: {window.ViewModel.CanRedo}",
                $"CenterElevation: {imported.MapFile.HeightMapData.Elevations[brushCellI, brushCellJ]}",
                $"ObjectCount: {imported.MapFile.ObjectsList.Objects.Length}");

            // i. Second save of the same instance through the Save command.
            window.SaveForCapture();
            await RenderFramesAsync(window.ViewportRenderer, 5);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-second-save/viewport.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-second-save/viewport.png");
            var savedSameInstance = ReferenceEquals(window.ViewModel.CurrentMap, imported);
            if (window.ViewModel.StatusMessage != "Map saved.")
            {
                throw new InvalidOperationException($"The second save status was '{window.ViewModel.StatusMessage}'.");
            }

            if (!savedSameInstance || imported.IsDirty || !retentionOnInstance)
            {
                throw new InvalidOperationException(
                    $"The second save disturbed the instance: same {savedSameInstance}, "
                    + $"dirty {imported.IsDirty}, retention {retentionOnInstance}.");
            }

            WriteState(
                outputDirectory,
                "roundtrip-second-save",
                $"Status: {window.ViewModel.StatusMessage}",
                $"SameDocumentInstance: {savedSameInstance}",
                $"Dirty: {imported.IsDirty}",
                $"RetentionOnInstance: {retentionOnInstance}");

            // j. Cancellation byte identity with the retained edited instance active: its
            // serialization is the full package and must equal the saved package on disk.
            var snapshotADirectory = Path.Combine(outputDirectory, "snapshot-a");
            MapPackageConverter.SavePackage(
                imported.MapFile, snapshotADirectory, imported.MapIniContent, imported.MapStrContent, imported.PackageContext);
            var hashesA = ComputePackageHashes(snapshotADirectory);
            var savedPackageHashes = ComputePackageHashes(packageDirectory);
            var snapshotMatchesSavedPackage = hashesA.Count == savedPackageHashes.Count
                && !savedPackageHashes.Except(hashesA).Any();
            if (!snapshotMatchesSavedPackage)
            {
                throw new InvalidOperationException(
                    "The retained document's serialization does not equal the saved package: "
                    + $"snapshot {hashesA.Count} files, saved package {savedPackageHashes.Count} files.");
            }

            var cancelDialog = window.CreateImportDialog();
            Task? cancelDrive = null;
            cancelDialog.Opened += (_, _) => cancelDrive = DriveCancelAsync(cancelDialog);
            cancelDialog.ApplyOptions(manifestPath, "WbRoundtripCancel", texturesPath, null);
            await cancelDialog.ShowDialog(window);
            await cancelDrive!;
            await window.ApplyAcceptedImportAsync(cancelDialog);

            const string ExpectedCancelStatus = "Import cancelled: the current map was kept.";
            var cancelOutcome = cancelDialog.Outcome;
            var cancelSameInstance = ReferenceEquals(window.ViewModel.CurrentMap, imported);
            var retentionOnInstanceAtCancel = imported.PackageContext?.Generated is not null;
            if (cancelOutcome != GeospatialImportDialogOutcome.Cancelled)
            {
                throw new InvalidOperationException($"The cancel import ended in {cancelOutcome}.");
            }

            if (window.ViewModel.StatusMessage != ExpectedCancelStatus)
            {
                throw new InvalidOperationException($"The cancel status was '{window.ViewModel.StatusMessage}'.");
            }

            if (!cancelSameInstance || imported.IsDirty || !retentionOnInstanceAtCancel)
            {
                throw new InvalidOperationException(
                    $"The cancelled import disturbed the open retained document: same {cancelSameInstance}, "
                    + $"dirty {imported.IsDirty}, retention {retentionOnInstanceAtCancel}.");
            }

            var snapshotBDirectory = Path.Combine(outputDirectory, "snapshot-b");
            MapPackageConverter.SavePackage(
                imported.MapFile, snapshotBDirectory, imported.MapIniContent, imported.MapStrContent, imported.PackageContext);
            var hashesB = ComputePackageHashes(snapshotBDirectory);
            var byteIdentical = hashesA.Count == hashesB.Count && !hashesA.Except(hashesB).Any();
            if (!byteIdentical)
            {
                throw new InvalidOperationException("The open retained document changed across the cancelled import.");
            }

            await CaptureAsync(window, "roundtrip-cancel/main.png");
            WriteState(
                outputDirectory,
                "roundtrip-cancel",
                $"DialogOutcome: {cancelOutcome}",
                $"Status: {window.ViewModel.StatusMessage}",
                $"SameDocumentInstance: {cancelSameInstance}",
                $"RetentionOnInstance: {retentionOnInstanceAtCancel}",
                $"Dirty: {imported.IsDirty}",
                $"SnapshotMatchesSavedPackage: {snapshotMatchesSavedPackage}",
                $"ByteIdentical: {byteIdentical}",
                $"FileCount: {hashesA.Count}");

            // k. Fresh reopen through Reload Saved Package: a new instance carries the edits;
            // the retained report crosses the swap; no retained generated content binds.
            var reopenOutcome = window.ReloadCurrentPackageForCapture();
            if (reopenOutcome != GeospatialImportReloadOutcome.ReloadedWithReport)
            {
                throw new InvalidOperationException($"The reopen ended in {reopenOutcome}.");
            }

            await RenderFramesAsync(window.ViewportRenderer, 8);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-reopened/viewport.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-reopened/viewport.png");
            await CaptureAsync(window, "roundtrip-reopened/main.png");

            var reopened = window.ViewModel.CurrentMap
                ?? throw new InvalidOperationException("The reload left no active document.");
            var reopenedIsNewInstance = !ReferenceEquals(reopened, imported);
            if (!reopenedIsNewInstance)
            {
                throw new InvalidOperationException("The reopen kept the edited instance.");
            }

            if (reopened.IsDirty)
            {
                throw new InvalidOperationException("The reopened document is dirty.");
            }

            var reopenedCenterElevation = reopened.MapFile.HeightMapData.Elevations[brushCellI, brushCellJ];
            if (reopenedCenterElevation != centerElevationAfter)
            {
                throw new InvalidOperationException(
                    $"The reopened centre cell is {reopenedCenterElevation}, expected the authored {centerElevationAfter}.");
            }

            var reopenedObjectPresent = reopened.MapFile.ObjectsList.Objects.Any(
                mapObject => mapObject.TypeName == authoredObject.TypeName
                    && mapObject.Position == authoredObject.Position);
            if (!reopenedObjectPresent)
            {
                throw new InvalidOperationException("The reopened document lacks the authored ranger at its position.");
            }

            if (window.ViewModel.ImportReport is null || !window.ViewModel.ReportRetainedAcrossReload)
            {
                throw new InvalidOperationException(
                    $"The reopened report is bound {window.ViewModel.ImportReport is not null}, "
                    + $"retained {window.ViewModel.ReportRetainedAcrossReload}.");
            }

            var retentionOnReopened = reopened.PackageContext?.Generated is not null;
            if (retentionOnReopened)
            {
                throw new InvalidOperationException("The ordinary reopen unexpectedly carries retained content.");
            }

            window.ShowImportReportForCapture();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await CaptureAsync(window.ReportWindowForCapture!, "roundtrip-reopened/report.png");
            window.CloseImportReportForCapture();

            WriteState(
                outputDirectory,
                "roundtrip-reopened",
                $"Outcome: {reopenOutcome}",
                $"Status: {window.ViewModel.StatusMessage}",
                $"ReopenedIsNewInstance: {reopenedIsNewInstance}",
                $"Dirty: {reopened.IsDirty}",
                $"BrushCenterElevation: {reopenedCenterElevation}",
                $"AuthoredObjectPresent: {reopenedObjectPresent}",
                $"ReportBound: {window.ViewModel.ImportReport is not null}",
                $"ReportRetainedAcrossReload: {window.ViewModel.ReportRetainedAcrossReload}",
                $"RetentionOnReopenedInstance: {retentionOnReopened}",
                "ReopenedInstanceNote: an ordinary reopen carries no retained content; a further save "
                + "from the reopened document would drop the generated-only members (existing boundary, unchanged)");

            // Evidence framing: settle the camera between the mound and the ranger so the
            // reopened scene shows both authored edits; the play then runs from here.
            if (!window.ViewportRenderer.CenterOn(RoundtripCameraSiteX, RoundtripCameraSiteY))
            {
                throw new InvalidOperationException("CenterOn(730, 523) failed although the scene is loaded.");
            }

            ZoomInAtCentre(window);

            await RenderFramesAsync(window.ViewportRenderer, 40);
            CaptureFrameToFile(window.ViewportRenderer, "roundtrip-reopened/site.png");
            RecordFrameInLedger(outputDirectory, "roundtrip-reopened/site.png");

            // l. Real play: fixed-step logic advances exactly one frame per update.
            window.ViewportRenderer.EnableFixedLogicTimestep();
            var startLogicFrame = window.ViewportRenderer.CurrentLogicFrame;
            var playCounts = new List<int>();
            var playFrames = new List<string>();
            for (var n = 1; n <= 10; n++)
            {
                await RenderFramesAsync(window.ViewportRenderer, 30);
                var name = $"play/frame_{n * 30:D4}.png";
                CaptureFrameToFile(window.ViewportRenderer, name);
                RecordFrameInLedger(outputDirectory, name);
                playCounts.Add(window.ViewportRenderer.LoadedGameObjectCount);
                playFrames.Add(name);
            }

            var endLogicFrame = window.ViewportRenderer.CurrentLogicFrame;
            var playDelta = endLogicFrame - startLogicFrame;
            if (playDelta < 300)
            {
                throw new InvalidOperationException($"The fixed-step play advanced only {playDelta} logic frames.");
            }

            if (playCounts.Distinct().Count() != 1)
            {
                throw new InvalidOperationException(
                    "The loaded object count changed during play: " + string.Join(", ", playCounts));
            }

            WriteState(
                outputDirectory,
                "roundtrip-play",
                $"StartLogicFrame: {startLogicFrame}",
                $"EndLogicFrame: {endLogicFrame}",
                $"Delta: {playDelta}",
                $"Camera: default pitch; zoom via {RoundtripZoomNotches} wheel notches at the viewport centre (existing camera input)",
                $"CameraSite: {Format(RoundtripCameraSiteX)}, {Format(RoundtripCameraSiteY)}",
                $"GameObjectCounts: {string.Join(", ", playCounts)}",
                $"Frames: {string.Join(", ", playFrames)}");

            // m. Waypoint identity and generated-only members on the edited final package.
            var packageLines = await DescribePackage(packageDirectory);
            if (!packageLines.WaypointsIdentical)
            {
                throw new InvalidOperationException(
                    "The edited package's waypoints are not exactly Player_1_Start at (1500, 300) "
                    + "and Player_2_Start at (2300, 900).");
            }

            if (packageLines.GeneratedFiles.Count == 0)
            {
                throw new InvalidOperationException("The edited package carries no generated-only files.");
            }

            var stateLines = new List<string>(packageLines.Lines)
            {
                $"WaypointsIdentical: {packageLines.WaypointsIdentical}",
                $"GeneratedOnlyFiles: {packageLines.GeneratedFiles.Count}",
            };
            foreach (var file in packageLines.GeneratedFiles)
            {
                stateLines.Add($"GeneratedFile: {Sha256Of(Path.Combine(packageDirectory, file))[..8]} {file}");
            }

            WriteState(outputDirectory, "roundtrip-package", [.. stateLines]);

            // n. Manifest of every produced file, then a clean shutdown.
            File.WriteAllLines(Path.Combine(outputDirectory, "capture-manifest.txt"), Produced);
            Console.WriteLine($"Capture complete: {outputDirectory}");
            desktop.Shutdown();
        }
        catch (Exception exception)
        {
            try
            {
                Directory.CreateDirectory(outputDirectory);
                await File.WriteAllTextAsync(
                    Path.Combine(outputDirectory, "capture-error.txt"),
                    exception.ToString());
            }
            catch
            {
                // The error file is best effort; the exception still reaches the console.
            }

            Console.Error.WriteLine(exception);
            desktop.Shutdown(1);
        }
    }

    /// <summary>
    /// The viewport centre as a control-relative point: the renderer surface is fixed at
    /// the capture render size under Xvfb, so the rendered centre maps one to one into
    /// control coordinates and the camera-centered world point sits exactly there.
    /// </summary>
    private static Point ViewportCentreForCapture() => new(CaptureRenderWidth / 2, CaptureRenderHeight / 2);

    /// <summary>A left press and release at the given control-relative point, one injected click.</summary>
    private static void InjectClick(WorldBuilderViewport viewport, Point centre)
    {
        viewport.InjectPointerForCapture(PointerUpdateKind.LeftButtonPressed, centre);
        viewport.InjectPointerForCapture(PointerUpdateKind.LeftButtonReleased, centre);
    }

    /// <summary>Appends one frame-ledger line so a reviewer can see which frames are distinct.</summary>
    private static void RecordFrameInLedger(string outputDirectory, string relativePath)
    {
        AppendState(
            outputDirectory,
            "roundtrip-frames",
            $"Frame: {relativePath} | {Sha256Of(Path.Combine(outputDirectory, "frames", relativePath))}");
    }

    private static Vector3? PickCentre(MainWindow window) =>
        window.ViewportRenderer.PickTerrainPoint(CaptureRenderWidth / 2f, CaptureRenderHeight / 2f);

    private static string DescribeWorld(Vector3? world) => world is { } value
        ? $"{Format(value.X)}, {Format(value.Y)}, {Format(value.Z)}"
        : "none";

    private static string DescribeWorld(Vector3 world) =>
        $"{Format(world.X)}, {Format(world.Y)}, {Format(world.Z)}";

    /// <summary>
    /// The existing camera input for a closer view: wheel notches at the viewport centre
    /// through the renderer's public pointer path; the engine maps each positive spin to
    /// TacticalView.ZoomIn, raising the camera one increment closer at the default pitch.
    /// </summary>
    private static void ZoomInAtCentre(MainWindow window)
    {
        for (var notch = 0; notch < RoundtripZoomNotches; notch++)
        {
            window.ViewportRenderer.OnPointerEvent(new ViewportPointerEvent
            {
                Position = new Vector2(CaptureRenderWidth / 2f, CaptureRenderHeight / 2f),
                EventType = ViewportPointerEventType.Scroll,
                Button = ViewportMouseButton.None,
                ScrollDelta = 1f,
            });
        }
    }

    private static string Format(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static float DistanceXy(Vector3 position, float x, float y) =>
        MathF.Sqrt(((position.X - x) * (position.X - x)) + ((position.Y - y) * (position.Y - y)));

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

    /// <summary>The package manifest's waypoints and generated-only file list for the state file.</summary>
    private static async Task<PackageDescription> DescribePackage(string packageDirectory)
    {
        var manifestJsonPath = Path.Combine(packageDirectory, "manifest.json");
        var lines = new List<string>();
        var entries = new List<(string? Id, string? Name, double X, double Y)>();
        var manifestJson = JsonDocument.Parse(await File.ReadAllTextAsync(manifestJsonPath));
        using (manifestJson)
        {
            foreach (var waypoint in manifestJson.RootElement.GetProperty("waypoints").EnumerateArray())
            {
                var id = waypoint.GetProperty("stableId").GetString();
                var name = waypoint.GetProperty("name").GetString();
                var x = waypoint.GetProperty("x").GetProperty("value").GetDouble();
                var y = waypoint.GetProperty("y").GetProperty("value").GetDouble();
                entries.Add((id, name, x, y));
                lines.Add(
                    $"Waypoint: {id} | {name} | {FormatCoordinate(x)}, {FormatCoordinate(y)}");
            }
        }

        var waypointsIdentical = entries.Count == 2
            && HasWaypoint(entries, "Player_1_Start", 1500d, 300d)
            && HasWaypoint(entries, "Player_2_Start", 2300d, 900d);

        var generatedFiles = Directory.EnumerateFiles(packageDirectory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(packageDirectory, file).Replace('\\', '/'))
            .Where(relative => relative.StartsWith("layers/materials_", StringComparison.Ordinal)
                || relative.StartsWith("layers/masks_", StringComparison.Ordinal)
                || relative.StartsWith("layers/imagery_", StringComparison.Ordinal)
                || relative.StartsWith("vectors/", StringComparison.Ordinal)
                || relative.StartsWith("buildings/", StringComparison.Ordinal))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToList();

        return new PackageDescription(lines, waypointsIdentical, generatedFiles);
    }

    private static bool HasWaypoint(
        List<(string? Id, string? Name, double X, double Y)> entries,
        string name,
        double x,
        double y)
    {
        return entries.Any(entry => entry.Name == name
            && Math.Abs(entry.X - x) <= 0.01
            && Math.Abs(entry.Y - y) <= 0.01);
    }

    private static string FormatCoordinate(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Relative path to SHA256 for every file of a package snapshot, sorted by path.</summary>
    private static SortedDictionary<string, string> ComputePackageHashes(string directory)
    {
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            hashes[Path.GetRelativePath(directory, file).Replace('\\', '/')] = Sha256Of(file);
        }

        return hashes;
    }

    /// <summary>The package state lines plus the waypoint and generated-file verdicts.</summary>
    private sealed record PackageDescription(
        List<string> Lines,
        bool WaypointsIdentical,
        List<string> GeneratedFiles);
}
