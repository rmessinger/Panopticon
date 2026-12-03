using Panopticon.Data.Map;
using Panopticon.Tools.WorldBuilder.Avalonia.ViewModels;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the undo-state version at the real view-model seam, with a real imported
/// document: zero after the import is applied, unchanged by saving, exactly one step per
/// pushed edit, Undo, and Redo, and one property-changed notification per step and none
/// for a save. MainWindow relays the notification to RequestTerrainReload so the 3D
/// terrain follows history-only edits.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class EditorViewModelUndoStateTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "EditorViewModelUndoStateTests-" + Guid.NewGuid().ToString("N"));

    public EditorViewModelUndoStateTests()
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
    public void UndoStateVersion_IsZeroAfterImport_UnchangedBySave_AndStepsOncePerEditUndoAndRedo()
    {
        var vm = new EditorViewModel();
        var document = ApplyImport(vm, "WbUndoState");
        Assert.Equal(0, vm.UndoStateVersion);

        var notifications = TrackUndoStateVersionNotifications(vm);

        ApplyEdit(document);
        Assert.Equal(1, vm.UndoStateVersion);

        vm.Undo();
        Assert.Equal(2, vm.UndoStateVersion);

        vm.Redo();
        Assert.Equal(3, vm.UndoStateVersion);

        var path = Path.Combine(_scratchRoot, "undo-state-save");
        document.SaveAsPackage(path);
        Assert.Equal(3, vm.UndoStateVersion);

        Assert.Equal(3, notifications.Count);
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
            "undo-state-test raise"));
    }

    private static List<int> TrackUndoStateVersionNotifications(EditorViewModel vm)
    {
        var count = new List<int>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.UndoStateVersion))
            {
                count.Add(vm.UndoStateVersion);
            }
        };

        return count;
    }
}
