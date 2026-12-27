using System.Collections.Generic;
using Panopticon.Data.Map;
using Panopticon.Mods.Generals;
using Panopticon.Tools.WorldBuilder.Avalonia.ViewModels;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the reload lifecycle at the real view-model seam, with real imports and real
/// package files: a retained reload keeps the exact report instance across the document
/// swap, a stale reload after a newer import or a newer ordinary open preserves the newer
/// map, report and status with no notifications, a failed load changes nothing and leaves
/// the intent usable, planning alone (a declined prompt) changes nothing, a prompt-time
/// save to the same path keeps the intent valid, a non-package plan refuses before any
/// load, and stale and failed completions leave the seeded status untouched when they run
/// through the same status step the menu handler uses.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class EditorViewModelReloadTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "EditorViewModelReloadTests-" + Guid.NewGuid().ToString("N"));

    public EditorViewModelReloadTests()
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
    public void Reload_RetainsTheSameReportInstance_AfterEditAndSave()
    {
        var vm = new EditorViewModel();
        var document = ApplyImport(vm, "WbReloadA");
        var report = vm.ImportReport;
        Assert.NotNull(report);
        Assert.False(vm.CanUndo);

        ApplyEdit(document);
        Assert.True(vm.CanUndo);
        Assert.Same(report, vm.ImportReport);

        var path = Path.Combine(_scratchRoot, "retained-instance");
        document.SaveAsPackage(path);
        Assert.Same(report, vm.ImportReport);
        Assert.False(vm.ReportRetainedAcrossReload);

        var handle = vm.PlanPackageReload();
        Assert.NotNull(handle);
        Assert.Equal(Path.GetFullPath(path), handle!.SavedPackagePath);

        var changes = TrackChanges(vm);
        Assert.Equal(GeospatialImportReloadOutcome.ReloadedWithReport, CompleteReload(vm, handle));
        Assert.NotSame(document, vm.CurrentMap);
        Assert.True(vm.CurrentMap!.IsPackage);
        Assert.Equal(Path.GetFullPath(path), Path.GetFullPath(vm.CurrentMap.FilePath!));
        Assert.Same(report, vm.ImportReport);
        Assert.True(vm.ReportRetainedAcrossReload);
        Assert.Null(vm.ReloadFault);
        Assert.Equal("Reloaded package: retained-instance (import report retained)", vm.StatusMessage);
        Assert.Equal(1, changes.Count(name => name == nameof(EditorViewModel.CurrentMap)));
        Assert.Equal(1, changes.Count(name => name == nameof(EditorViewModel.ImportReport)));
        Assert.Equal(1, changes.Count(name => name == nameof(EditorViewModel.ReportRetainedAcrossReload)));
    }

    [Fact]
    public void Reload_StaleAfterNewerImport_PreservesNewerMapReportAndStatus()
    {
        var vm = new EditorViewModel();
        var documentA = ApplyImport(vm, "WbReloadA2");
        var pathA = Path.Combine(_scratchRoot, "stale-vm-a");
        documentA.SaveAsPackage(pathA);
        var handleA = vm.PlanPackageReload();
        Assert.NotNull(handleA);

        var documentB = ApplyImport(vm, "WbReloadB");
        vm.StatusMessage = "Imported: WbReloadB (unsaved)";
        var reportB = vm.ImportReport;
        Assert.NotNull(reportB);

        var changes = TrackChanges(vm);
        Assert.Equal(GeospatialImportReloadOutcome.Stale, CompleteReload(vm, handleA!));
        Assert.Same(documentB, vm.CurrentMap);
        Assert.Same(reportB, vm.ImportReport);
        Assert.Equal("Imported: WbReloadB (unsaved)", vm.StatusMessage);
        Assert.False(vm.ReportRetainedAcrossReload);
        Assert.Null(vm.ReloadFault);
        Assert.Empty(changes);
    }

    [Fact]
    public void Reload_StaleAfterNewerOrdinaryOpen_PreservesNewerMapAndStatus()
    {
        var vm = new EditorViewModel();
        var documentA = ApplyImport(vm, "WbReloadA3");
        var pathA = Path.Combine(_scratchRoot, "stale-vm-open");
        documentA.SaveAsPackage(pathA);
        var handleA = vm.PlanPackageReload();
        Assert.NotNull(handleA);

        var otherResult = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbReloadOther", TestTextureMap.Default));
        Assert.True(otherResult.Success);
        var otherPath = Path.Combine(_scratchRoot, "stale-vm-other");
        otherResult.Document!.SaveAsPackage(otherPath);

        var opened = EditorMap.OpenPackage(otherPath);
        vm.CurrentMap = opened;
        vm.StatusMessage = "Opened package: other";

        var changes = TrackChanges(vm);
        Assert.Equal(GeospatialImportReloadOutcome.Stale, CompleteReload(vm, handleA!));
        Assert.Same(opened, vm.CurrentMap);
        Assert.Null(vm.ImportReport);
        Assert.Equal("Opened package: other", vm.StatusMessage);
        Assert.Empty(changes);
    }

    [Fact]
    public void Reload_LoadFailed_ChangesNothing_AndTheIntentStaysUsable()
    {
        var vm = new EditorViewModel();
        var document = ApplyImport(vm, "WbReloadA4");
        var path = Path.Combine(_scratchRoot, "load-failed");
        document.SaveAsPackage(path);
        var handle = vm.PlanPackageReload();
        Assert.NotNull(handle);
        var report = vm.ImportReport;
        var statusBefore = vm.StatusMessage;

        Directory.Move(path, path + ".moved");
        var changes = TrackChanges(vm);
        Assert.Equal(GeospatialImportReloadOutcome.LoadFailed, CompleteReload(vm, handle!));
        Assert.NotNull(vm.ReloadFault);
        Assert.Same(document, vm.CurrentMap);
        Assert.Same(report, vm.ImportReport);
        Assert.Equal(statusBefore, vm.StatusMessage);
        Assert.Empty(changes);

        Directory.Move(path + ".moved", path);
        Assert.Equal(GeospatialImportReloadOutcome.ReloadedWithReport, vm.ReloadCurrentPackage(handle!));
        Assert.Same(report, vm.ImportReport);
    }

    [Fact]
    public void Reload_DeclinedPrompt_PlanningAloneChangesNothing()
    {
        var vm = new EditorViewModel();
        var document = ApplyImport(vm, "WbReloadA5");
        var path = Path.Combine(_scratchRoot, "declined");
        document.SaveAsPackage(path);
        ApplyEdit(document);
        Assert.True(vm.CanUndo);

        var report = vm.ImportReport;
        var retainedBefore = vm.ReportRetainedAcrossReload;
        var statusBefore = vm.StatusMessage;
        var canUndoBefore = vm.CanUndo;

        // The prompt is declined, so ReloadCurrentPackage is never called; planning alone
        // captures an intent and must not touch anything.
        var handle = vm.PlanPackageReload();
        Assert.NotNull(handle);

        var changes = TrackChanges(vm);
        Assert.Same(document, vm.CurrentMap);
        Assert.Same(report, vm.ImportReport);
        Assert.Equal(retainedBefore, vm.ReportRetainedAcrossReload);
        Assert.Equal(statusBefore, vm.StatusMessage);
        Assert.Equal(canUndoBefore, vm.CanUndo);
        Assert.Empty(changes);
    }

    [Fact]
    public void Reload_DirtyPromptSaveToSamePath_StillReloads()
    {
        var vm = new EditorViewModel();
        var document = ApplyImport(vm, "WbReloadA6");
        var path = Path.Combine(_scratchRoot, "prompt-save");
        document.SaveAsPackage(path);
        ApplyEdit(document);
        var report = vm.ImportReport;

        var handle = vm.PlanPackageReload();
        Assert.NotNull(handle);

        // The prompt is answered with save: the same instance saves to the same path, so
        // the intent stays current and the reload commits.
        document.SaveAsPackage(path);
        Assert.Equal(GeospatialImportReloadOutcome.ReloadedWithReport, vm.ReloadCurrentPackage(handle!));
        Assert.Same(report, vm.ImportReport);
    }

    [Fact]
    public void Reload_NotASavedPackage_ChangesNothing()
    {
        var vm = new EditorViewModel();
        Assert.Null(vm.PlanPackageReload());

        var newMap = EditorMap.CreateNew(MapFile.CreateEmpty(30, 30, 0, 10, GeneralsMapDefaults.DefaultTextureName));
        vm.CurrentMap = newMap;
        var handle = vm.PlanPackageReload();
        Assert.NotNull(handle);
        Assert.Null(handle!.SavedPackagePath);
        vm.StatusMessage = "Ready";

        var changes = TrackChanges(vm);

        // Current behavior: the view model refuses before any load (a null-path handle is
        // never current); MainWindow reports NotAPackage from the null plan before calling it.
        Assert.Equal(GeospatialImportReloadOutcome.Stale, vm.ReloadCurrentPackage(handle));
        Assert.Same(newMap, vm.CurrentMap);
        Assert.Empty(changes);
    }

    /// <summary>Applies an import the way MainWindow does after an accepted import.</summary>
    private EditorMap ApplyImport(EditorViewModel vm, string mapName)
    {
        var result = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, mapName, TestTextureMap.Default));
        Assert.True(result.Success);
        vm.CurrentMap = result.Document!;
        Assert.True(vm.AttachImportReport(result, result.Document!));

        return result.Document!;
    }

    /// <summary>
    /// Reproduces the menu handler's post-prompt step exactly: the view-model commit and
    /// the status description, so a stale or failed completion must leave a seeded status
    /// untouched.
    /// </summary>
    private static GeospatialImportReloadOutcome CompleteReload(EditorViewModel vm, GeospatialImportReloadHandle handle)
    {
        var outcome = vm.ReloadCurrentPackage(handle);
        if (GeospatialImportReloadStatus.Describe(outcome, handle.SavedPackagePath) is { } status)
        {
            vm.StatusMessage = status;
        }

        return outcome;
    }

    /// <summary>
    /// Pushes a real one-cell elevation edit on the document's undo stack at the centre of
    /// the height grid; the new value differs from the current one.
    /// </summary>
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

    private static List<string?> TrackChanges(EditorViewModel vm)
    {
        var names = new List<string?>();
        vm.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }
}
