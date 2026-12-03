using System.ComponentModel;
using System.Runtime.CompilerServices;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tools.WorldBuilder.Avalonia.ViewModels;

/// <summary>
/// Root view model for the editor. Holds active map, tool selection, undo/redo
/// state, and view-toggle booleans consumed by the viewport renderer.
/// </summary>
public sealed class EditorViewModel : INotifyPropertyChanged
{
    private EditorMap? _currentMap;
    private IEditorTool? _activeTool;
    private ScenarioPopulationDocument? _scenarioPopulation;
    private readonly GeospatialImportReportTracker _reportTracker = new();
    private string _statusMessage = "Ready";
    private bool _canUndo;
    private bool _canRedo;

    // View toggles (bound to View menu items)
    private bool _showGrid = true;
    private bool _showObjects = true;
    private bool _showWater = true;
    private bool _showWaypoints = true;
    private bool _isLockAngle;
    private bool _isTopDown;
    private bool _showPassability;

    // ── Tool instances ────────────────────────────────────────────────────────
    public SelectTool SelectTool { get; } = new SelectTool();
    public HeightBrushTool MoundTool { get; } = new HeightBrushTool { Mode = HeightBrushMode.Mound };
    public HeightBrushTool DigTool { get; } = new HeightBrushTool { Mode = HeightBrushMode.Dig };
    public HeightBrushTool SmoothTool { get; } = new HeightBrushTool { Mode = HeightBrushMode.Smooth };
    public MeshMoldTool MeshMoldTool { get; } = new MeshMoldTool();
    public PaintSingleTileTool PaintTileTool { get; } = new PaintSingleTileTool();
    public PaintLargeTileTool PaintLargeTileTool { get; } = new PaintLargeTileTool();
    public SpillPaintTool SpillPaintTool { get; } = new SpillPaintTool();
    public EyeDropperTool EyeDropperTool { get; } = new EyeDropperTool();
    public PlaceObjectTool PlaceObjectTool { get; } = new PlaceObjectTool();
    public WaypointTool WaypointTool { get; } = new WaypointTool();

    public DeleteTool DeleteTool { get; }

    public EditorViewModel()
    {
        DeleteTool = new DeleteTool(SelectTool);
    }

    public EditorMap? CurrentMap
    {
        get => _currentMap;
        set => ApplyCurrentMap(value, null);
    }

    /// <summary>
    /// The single commit path for the active document: rebinds the undo stack, resets the
    /// per-map companions, and hands the document to the report tracker. An ordinary set
    /// (null handle) clears the report when the instance differs; a reload commit keeps
    /// the report of the accepted import for the reloaded saved package.
    /// </summary>
    private void ApplyCurrentMap(EditorMap? value, GeospatialImportReloadHandle? reload)
    {
        if (_currentMap?.UndoStack is { } oldStack)
        {
            oldStack.StateChanged -= OnUndoStackStateChanged;
        }

        // CallerMemberName would capture ApplyCurrentMap here; the view binds to CurrentMap.
        SetField(ref _currentMap, value, nameof(CurrentMap));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(HasMap));

        if (_currentMap?.UndoStack is { } newStack)
        {
            newStack.StateChanged += OnUndoStackStateChanged;
        }

        // WI-A5-30: the population companion is per-map; a new map invalidates it.
        _scenarioPopulation = null;
        OnPropertyChanged(nameof(ScenarioPopulation));

        // WP1042: the import report binds to the document instance; an ordinary set to a
        // different document clears it, edits and Save As Package keep it, and an explicit
        // reload commit keeps it for the reloaded saved package.
        if (reload is null)
        {
            _reportTracker.SetDocument(value);
        }
        else
        {
            _reportTracker.SetDocument(value, reload);
        }

        OnPropertyChanged(nameof(ImportReport));
        OnPropertyChanged(nameof(ReportRetainedAcrossReload));

        RefreshUndoState();
    }

    /// <summary>
    /// WP1042: typed import report bound to the active document, or null when no import
    /// attempt is attached for it.
    /// </summary>
    public GeospatialImportReport? ImportReport => _reportTracker.Current;

    /// <summary>WP1023: whether the current report survived an explicit Reload Saved Package and is historical.</summary>
    public bool ReportRetainedAcrossReload => _reportTracker.RetainedAcrossReload;

    /// <summary>Captures an explicit reload intent for the current saved package before any prompt or load.</summary>
    public GeospatialImportReloadHandle? PlanPackageReload() => _reportTracker.PlanPackageReload();

    /// <summary>The fault of the last failed reload load; null when the last load succeeded or never ran.</summary>
    public Exception? ReloadFault { get; private set; }

    /// <summary>
    /// WP1023: reloads the planned saved package through the explicit handle. The intent
    /// is validated before the load and again after it, so a map changed in between
    /// discards the candidate and leaves the current map, its report, and the status
    /// untouched; a failed load changes nothing and reports its fault.
    /// </summary>
    public GeospatialImportReloadOutcome ReloadCurrentPackage(GeospatialImportReloadHandle handle)
    {
        if (!_reportTracker.IsReloadCurrent(handle))
        {
            return GeospatialImportReloadOutcome.Stale; // changed since planning (for example a prompt-time save)
        }

        EditorMap reloaded;

        try
        {
            reloaded = EditorMap.OpenPackage(handle.SavedPackagePath!);
        }
        catch (Exception ex)
        {
            ReloadFault = ex;
            return GeospatialImportReloadOutcome.LoadFailed; // nothing changed
        }

        if (!_reportTracker.IsReloadCurrent(handle))
        {
            return GeospatialImportReloadOutcome.Stale; // changed during the load: discard the candidate
        }

        ReloadFault = null;
        ApplyCurrentMap(reloaded, handle); // the only commit

        return _reportTracker.Current is not null
            ? GeospatialImportReloadOutcome.ReloadedWithReport
            : GeospatialImportReloadOutcome.Reloaded;
    }

    /// <summary>
    /// WP1042: attaches the result's report when it produced exactly this document and the
    /// document is still the active one; raises ImportReport either way so the report
    /// window can fall back to its empty state.
    /// </summary>
    public bool AttachImportReport(WorldBuilderGeospatialImportResult result, EditorMap document)
    {
        var attached = _reportTracker.TryAttach(result, document, out _);
        OnPropertyChanged(nameof(ImportReport));
        return attached;
    }

    /// <summary>WI-A5-30: scenario-population companion for the current map, if opened.</summary>
    public ScenarioPopulationDocument? ScenarioPopulation => _scenarioPopulation;

    public void EnsureScenarioPopulation()
    {
        if (_currentMap is not null && _scenarioPopulation is null)
        {
            _scenarioPopulation = ScenarioPopulationDocument.Open(_currentMap);
            OnPropertyChanged(nameof(ScenarioPopulation));
        }
    }

    public void SaveScenarioPopulation()
    {
        if (_scenarioPopulation is { } document)
        {
            document.Save();
            StatusMessage = $"Scenario population saved ({document.Editor.Placements.Count} placements).";
        }
    }

    public bool HasMap => _currentMap is not null;

    public string Title => _currentMap?.FilePath is { } path
        ? $"Panopticon World Builder — {Path.GetFileName(path)}{(_currentMap.IsDirty ? " *" : "")}"
        : "Panopticon World Builder";

    public IEditorTool? ActiveTool
    {
        get => _activeTool;
        set => SetField(ref _activeTool, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetField(ref _statusMessage, value);
    }

    public bool CanUndo
    {
        get => _canUndo;
        private set => SetField(ref _canUndo, value);
    }

    public bool CanRedo
    {
        get => _canRedo;
        private set => SetField(ref _canRedo, value);
    }

    /// <summary>Increments on every change of the current document's undo stack.</summary>
    public int UndoStateVersion { get; private set; }

    public bool ShowGrid
    {
        get => _showGrid;
        set => SetField(ref _showGrid, value);
    }

    public bool ShowObjects
    {
        get => _showObjects;
        set => SetField(ref _showObjects, value);
    }

    public bool ShowWater
    {
        get => _showWater;
        set => SetField(ref _showWater, value);
    }

    public bool ShowWaypoints
    {
        get => _showWaypoints;
        set => SetField(ref _showWaypoints, value);
    }

    public bool IsLockAngle
    {
        get => _isLockAngle;
        set => SetField(ref _isLockAngle, value);
    }

    public bool IsTopDown
    {
        get => _isTopDown;
        set => SetField(ref _isTopDown, value);
    }

    public bool ShowPassability
    {
        get => _showPassability;
        set => SetField(ref _showPassability, value);
    }

    public void Undo()
    {
        _currentMap?.UndoStack.Undo();
        _currentMap?.MarkDirty();
        OnPropertyChanged(nameof(Title));
    }

    public void Redo()
    {
        _currentMap?.UndoStack.Redo();
        _currentMap?.MarkDirty();
        OnPropertyChanged(nameof(Title));
    }

    public void DeleteSelected()
    {
        if (_currentMap is not null)
        {
            DeleteTool.DeleteSelected(_currentMap);
        }
    }

    private void OnUndoStackStateChanged(object? sender, EventArgs e)
    {
        UndoStateVersion++;
        RefreshUndoState();
        OnPropertyChanged(nameof(UndoStateVersion));
    }

    private void RefreshUndoState()
    {
        CanUndo = _currentMap?.UndoStack.CanUndo ?? false;
        CanRedo = _currentMap?.UndoStack.CanRedo ?? false;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }
}
