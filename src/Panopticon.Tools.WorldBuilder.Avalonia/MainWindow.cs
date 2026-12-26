using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Tools.WorldBuilder.Avalonia.Controls;
using Panopticon.Tools.WorldBuilder.Avalonia.Services;
using Panopticon.Tools.WorldBuilder.Avalonia.ViewModels;
using Panopticon.Tools.WorldBuilder.Avalonia.Views;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;
using Orientation = Avalonia.Layout.Orientation;

namespace Panopticon.Tools.WorldBuilder.Avalonia;

/// <summary>
/// Main editor shell: menu bar, toolbar, tool panel, 3D viewport, and status
/// bar, wired to the shared EditorViewModel and GameViewportRenderer.
/// </summary>
public sealed class MainWindow : Window
{
    private const int DefaultWidth = 1600;
    private const int DefaultHeight = 900;

    private readonly EditorViewModel _viewModel = new();
    private readonly GameViewportRenderer _viewportRenderer;
    private readonly WorldBuilderViewport _viewport;
    private readonly GameInstallation? _installation;
    private readonly string? _installationReason;
    private readonly StackPanel _leftPanelStack = new() { Spacing = 0 };
    private readonly ListBox _populationList = new() { MinHeight = 90, MaxHeight = 170 };
    private readonly TextBox _popDefinition = new() { Watermark = "Definition name" };
    private readonly TextBox _popOwner = new() { Watermark = "Owner", Width = 60 };
    private readonly TextBox _popWorldX = new() { Watermark = "World X", Width = 80 };
    private readonly TextBox _popWorldY = new() { Watermark = "World Y", Width = 80 };
    private readonly TextBlock _populationStatus = new()
    {
        Text = "Open a map to edit its scenario population.",
        TextWrapping = TextWrapping.Wrap,
        FontSize = 11,
        Foreground = new SolidColorBrush(WbTheme.Text),
    };
    private bool _populationRefreshing;
    private ImportReportWindow? _reportWindow;
    private readonly TextBlock _statusLabel = new()
    {
        Text = "Ready",
        Foreground = Brushes.White,
        FontSize = 12,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public MainWindow()
    {
        Title = "Panopticon World Builder";
        Width = DefaultWidth;
        Height = DefaultHeight;
        Background = new SolidColorBrush(WbTheme.Background);

        var resolution = WorldBuilderInstallationResolver.Resolve(WorldBuilderPreferences.SavedGeneralsPath);
        var installation = resolution.Installation;
        _installation = installation;
        _installationReason = resolution.Reason;
        _viewportRenderer = new GameViewportRenderer
        {
            Installation = installation,
        };

        _viewport = new WorldBuilderViewport
        {
            Renderer = _viewportRenderer,
        };
        _viewport.KeyEventReceived += keyEvent =>
        {
            if (keyEvent.IsDown)
            {
                HandleKeyboardShortcut(
                    keyEvent.Key,
                    keyEvent.Control,
                    keyEvent.Shift,
                    alt: false);
            }
        };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewportRenderer.LoadStatus += message => _viewModel.StatusMessage = message;
        Closed += OnClosed;

        if (resolution.Notice is { } notice)
        {
            Console.Error.WriteLine(notice);
            _viewModel.StatusMessage = notice;
        }

        if (installation is null)
        {
            _viewModel.StatusMessage = "Generals not found: the 3D viewport and terrain import are disabled.";
        }

        Content = BuildLayout(_viewport);
    }

    /// <summary>View model access for the scripted import capture.</summary>
    internal EditorViewModel ViewModel => _viewModel;

    /// <summary>Viewport renderer access for the scripted import capture.</summary>
    internal GameViewportRenderer ViewportRenderer => _viewportRenderer;

    /// <summary>Viewport control access for the scripted roundtrip capture.</summary>
    internal WorldBuilderViewport ViewportForCapture => _viewport;

    /// <summary>Why no Generals installation resolved; null when one did.</summary>
    internal string? InstallationReason => _installationReason;

    /// <summary>Opens the import dialog; shared by the menu path and the capture driver.</summary>
    internal GeospatialImportWindow CreateImportDialog() => new(_installation, _installationReason);

    /// <summary>
    /// Applies an accepted import to the active document: the unsaved-changes prompt,
    /// the kept-map status on decline, and the map swap. Nothing happens without
    /// <see cref="GeospatialImportWindow.AcceptedDocument"/>.
    /// </summary>
    internal async Task ApplyAcceptedImportAsync(GeospatialImportWindow dialog)
    {
        if (dialog.AcceptedDocument is not { } candidate)
        {
            switch (dialog.Outcome)
            {
                case GeospatialImportDialogOutcome.Discarded:
                    _viewModel.StatusMessage = "Import discarded: the current map was kept.";
                    break;

                case GeospatialImportDialogOutcome.Cancelled:
                    _viewModel.StatusMessage = "Import cancelled: the current map was kept.";
                    break;

                case GeospatialImportDialogOutcome.Failed:
                    _viewModel.StatusMessage = "Import failed: see the import dialog for diagnostics.";
                    break;
            }

            return; // Closed: leave the status unchanged.
        }

        if (!await PromptForUnsavedChangesAsync())
        {
            _viewModel.StatusMessage = "Import not applied: the current map was kept.";
            return;
        }

        _viewModel.CurrentMap = candidate;

        // The swap above cleared any previous report through the CurrentMap setter; the
        // attach then binds the report of the attempt that produced this document. A null
        // AcceptedResult (no typed result carried) binds nothing instead of throwing.
        if (dialog.AcceptedResult is { } acceptedResult)
        {
            _viewModel.AttachImportReport(acceptedResult, candidate);
        }

        _viewModel.StatusMessage = $"Imported: {dialog.AcceptedMapName} (unsaved)";
    }

    private Control BuildLayout(WorldBuilderViewport viewport)
    {
        var toolBar = BuildToolBar();
        var workArea = BuildWorkArea(viewport);
        var statusBar = BuildStatusBar();
        Grid.SetRow(toolBar, 0);
        Grid.SetRow(workArea, 1);
        Grid.SetRow(statusBar, 2);

        // The three section builders return wrapper grids; the row belongs on the wrapper,
        // not on the inner child, or every section stacks in row 0 of this root grid.
        return new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Children = { toolBar, workArea, statusBar },
        };
    }

    private Control BuildToolBar()
    {
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 2),
        };

        void AddTool(string text, string tooltip, IEditorTool tool)
        {
            var button = new Button
            {
                Content = text,
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(WbTheme.Text),
                FontSize = 14,
                Padding = new Thickness(6, 2),
                Margin = new Thickness(1, 0),
                MinWidth = 28,
                Height = 28,
                Tag = tool,
            };
            ToolTip.SetTip(button, tooltip);
            button.Click += (_, _) => _viewModel.ActiveTool = tool;
            toolbar.Children.Add(button);
        }

        void AddSeparator()
        {
            toolbar.Children.Add(new Border
            {
                Width = 1,
                Background = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)),
                Margin = new Thickness(4, 2),
            });
        }

        AddTool("↖", "Select / Arrow tool", _viewModel.SelectTool);
        AddSeparator();
        AddTool("▲", "Mound (raise terrain)", _viewModel.MoundTool);
        AddTool("▼", "Dig (lower terrain)", _viewModel.DigTool);
        AddTool("〜", "Smooth Height", _viewModel.SmoothTool);
        AddSeparator();
        AddTool("🖌", "Paint Texture", _viewModel.PaintTileTool);
        AddTool("💧", "Eye Dropper", _viewModel.EyeDropperTool);
        AddSeparator();
        AddTool("📦", "Place Object", _viewModel.PlaceObjectTool);
        AddTool("📍", "Waypoint", _viewModel.WaypointTool);

        var border = new Border
        {
            Background = new SolidColorBrush(WbTheme.Toolbar),
            BorderBrush = new SolidColorBrush(WbTheme.Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(4, 2),
            Child = toolbar,
        };
        Grid.SetRow(border, 0);

        // Menus live in the native menu bar; attach both to the layout grid.
        var grid = new Grid { Children = { border } };
        return grid;
    }

    private Control BuildWorkArea(WorldBuilderViewport viewport)
    {
        var leftPanel = new Border
        {
            Background = new SolidColorBrush(WbTheme.Panel),
            BorderBrush = new SolidColorBrush(WbTheme.Border),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer
            {
                Content = _leftPanelStack,
            },
        };

        // WI-A5-30: spatial population authoring rides the shared controller beside the map
        // tools; terrain and map edits stay in EditorMap.
        _leftPanelStack.Children.Add(BuildPopulationPanel());

        var viewportHost = new Border
        {
            Background = new SolidColorBrush(WbTheme.ViewportBack),
            Child = _installation is null ? BuildViewportWithoutGenerals(viewport) : viewport,
        };

        var workArea = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("240,*,0"),
            Children =
            {
                leftPanel,
            },
        };
        Grid.SetColumn(viewportHost, 1);
        workArea.Children.Add(viewportHost);

        var container = new Grid();
        Grid.SetRow(workArea, 1);
        container.Children.Add(workArea);
        return container;
    }

    /// <summary>
    /// Layers the reason the 3D scene is unavailable over the viewport. The viewport stays enabled so the
    /// tool shortcuts still reach the window; the banner ignores pointer input.
    /// </summary>
    private Control BuildViewportWithoutGenerals(WorldBuilderViewport viewport)
    {
        var banner = new Border
        {
            Background = new SolidColorBrush(WbTheme.Panel),
            BorderBrush = new SolidColorBrush(WbTheme.Border),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 12),
            Margin = new Thickness(24),
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = "3D viewport disabled: it needs a Generals installation.",
                        FontWeight = FontWeight.Bold,
                        FontSize = 14,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = new SolidColorBrush(WbTheme.Text),
                    },
                    new TextBlock
                    {
                        Text = _installationReason ?? "No Generals installation was found.",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = new SolidColorBrush(WbTheme.Text),
                    },
                    new TextBlock
                    {
                        Text = "Set CNC_GENERALS_PATH, or save the path in Help > Settings and restart.",
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = new SolidColorBrush(WbTheme.TextDim),
                    },
                },
            },
        };

        return new Grid { Children = { viewport, banner } };
    }

    /// <summary>
    /// WI-A5-30: left-panel section for scenario population authoring. Every operation routes
    /// through the shared <see cref="Panopticon.Tools.WorldBuilder.Core.ScenarioPopulationDocument"/>
    /// (and its InitialPopulationEditor); nothing here touches EditorMap state.
    /// </summary>
    private Control BuildPopulationPanel()
    {
        _populationList.SelectionChanged += (_, _) =>
        {
            if (!_populationRefreshing && _viewModel.ScenarioPopulation is { } document)
            {
                document.Select(_populationList.SelectedIndex);
            }
        };

        var addButton = new Button { Content = "Add" };
        addButton.Click += (_, _) => RunPopulationOperation(document =>
        {
            return int.TryParse(_popOwner.Text, out var owner)
                && float.TryParse(_popWorldX.Text, System.Globalization.CultureInfo.InvariantCulture, out var x)
                && float.TryParse(_popWorldY.Text, System.Globalization.CultureInfo.InvariantCulture, out var y)
                && document.AddAtWorld(_popDefinition.Text.Trim(), owner, x, y);
        });

        var moveButton = new Button { Content = "Move Selected" };
        moveButton.Click += (_, _) => RunPopulationOperation(document =>
        {
            return float.TryParse(_popWorldX.Text, System.Globalization.CultureInfo.InvariantCulture, out var x)
                && float.TryParse(_popWorldY.Text, System.Globalization.CultureInfo.InvariantCulture, out var y)
                && document.MoveSelectedToWorld(x, y);
        });

        var ownerButton = new Button { Content = "Change Owner" };
        ownerButton.Click += (_, _) => RunPopulationOperation(document =>
        {
            return int.TryParse(_popOwner.Text, out var owner) && document.ChangeOwnerSelected(owner);
        });

        var deleteButton = new Button { Content = "Delete Selected" };
        deleteButton.Click += (_, _) => RunPopulationOperation(document => document.DeleteSelected());

        var saveButton = new Button { Content = "Save" };
        saveButton.Click += (_, _) =>
        {
            _viewModel.SaveScenarioPopulation();
            RefreshPopulationPanel();
        };

        return new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(8),
            Children =
            {
                new TextBlock
                {
                    Text = "Scenario population",
                    FontWeight = FontWeight.Bold,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(WbTheme.Text),
                },
                _populationList,
                _popDefinition,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { _popOwner, _popWorldX, _popWorldY },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { addButton, moveButton, ownerButton },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { deleteButton, saveButton },
                },
                _populationStatus,
            },
        };
    }

    private void RunPopulationOperation(Func<Panopticon.Tools.WorldBuilder.Core.ScenarioPopulationDocument, bool> operation)
    {
        _viewModel.EnsureScenarioPopulation();
        if (_viewModel.ScenarioPopulation is not { } document)
        {
            return;
        }

        var succeeded = operation(document);
        if (!succeeded && document.LastDiagnostics is { Count: > 0 } diagnostics)
        {
            _viewModel.StatusMessage = "Population edit rejected: " + diagnostics[0];
        }

        RefreshPopulationPanel();
    }

    private void RefreshPopulationPanel()
    {
        _populationRefreshing = true;
        try
        {
            var document = _viewModel.ScenarioPopulation;
            _populationList.IsEnabled = document is not null;
            _populationList.ItemsSource = document is null ? null : DescribePlacements(document);

            if (document is null)
            {
                _populationStatus.Text = "Open a map to edit its scenario population.";
                return;
            }

            _populationList.SelectedIndex = document.Editor.SelectedIndex;
            _populationStatus.Text = document.LastDiagnostics is { Count: > 0 } diagnostics
                ? string.Join("; ", diagnostics)
                : $"{document.Editor.Placements.Count} placement(s){(document.IsDirty ? " (unsaved)" : "")}";
        }
        finally
        {
            _populationRefreshing = false;
        }
    }

    private static IReadOnlyList<string> DescribePlacements(
        Panopticon.Tools.WorldBuilder.Core.ScenarioPopulationDocument document)
    {
        var lines = new List<string>();
        for (var i = 0; i < document.Editor.Placements.Count; i++)
        {
            var placement = document.Editor.Placements[i];
            var where = placement.Position is Panopticon.Tools.ReplaySketch.Model.NormalizedPosition normalized
                ? DescribeWorld(document, normalized)
                : "landmark-relative";
            lines.Add($"#{i} P{placement.PlayerIndex} {placement.DefinitionName} @ {where}");
        }

        return lines;
    }

    private static string DescribeWorld(
        Panopticon.Tools.WorldBuilder.Core.ScenarioPopulationDocument document,
        Panopticon.Tools.ReplaySketch.Model.NormalizedPosition position)
    {
        var (worldX, worldY) = document.NormalizedToWorld(position);
        var format = System.Globalization.CultureInfo.InvariantCulture;
        return $"({worldX.ToString("0", format)}, {worldY.ToString("0", format)})";
    }

    private Control BuildStatusBar()
    {
        var border = new Border
        {
            Background = new SolidColorBrush(WbTheme.Accent),
            Padding = new Thickness(8, 2),
            Child = _statusLabel,
        };
        var container = new Grid();
        Grid.SetRow(border, 2);
        container.Children.Add(border);
        return container;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        NativeMenu.SetMenu(this, BuildNativeMenu());
        Services.WbImportCapture.TryStart(this);
        Services.WbImportCapture.TryStartRoundtrip(this);
    }

    private NativeMenu BuildNativeMenu()
    {
        var menu = new NativeMenu();

        var file = HeaderMenu("File");
        file.Menu!.Items.Add(Item("New Map…", "Ctrl+N", OnMenuNew));
        file.Menu!.Items.Add(Item("Open Map…", "Ctrl+O", OnMenuOpen));
        file.Menu!.Items.Add(Item("Open Package…", null, OnMenuOpenPackage));
        file.Menu!.Items.Add(Item("Import Geospatial Map…", null, OnMenuImportGeospatial));
        file.Menu!.Items.Add(new NativeMenuItemSeparator());
        file.Menu!.Items.Add(Item("Save", "Ctrl+S", OnMenuSave));
        file.Menu!.Items.Add(Item("Save As…", "Ctrl+Shift+S", OnMenuSaveAs));
        file.Menu!.Items.Add(Item("Save As Package…", null, OnMenuSaveAsPackage));
        file.Menu!.Items.Add(Item("Reload Saved Package", null, OnMenuReloadPackage));
        file.Menu!.Items.Add(new NativeMenuItemSeparator());
        file.Menu!.Items.Add(Item("Exit", null, OnMenuExit));
        menu.Items.Add(file);

        var edit = HeaderMenu("Edit");
        edit.Menu!.Items.Add(Item("Undo", "Ctrl+Z", (_, _) => _viewModel.Undo()));
        edit.Menu!.Items.Add(Item("Redo", "Ctrl+Y", (_, _) => _viewModel.Redo()));
        edit.Menu!.Items.Add(new NativeMenuItemSeparator());
        edit.Menu!.Items.Add(Item("Select All", null, (_, _) => _viewModel.ActiveTool = _viewModel.SelectTool));
        edit.Menu!.Items.Add(Item("Delete Selected", null, (_, _) => _viewModel.DeleteSelected()));
        edit.Menu!.Items.Add(new NativeMenuItemSeparator());
        edit.Menu!.Items.Add(Item("Map Settings…", null, (_, _) => ShowOwnedDialog(new MapSettingsWindow(_viewModel.CurrentMap))));
        menu.Items.Add(edit);

        var view = HeaderMenu("View");
        view.Menu!.Items.Add(Toggle("Show Grid", () => _viewModel.ShowGrid, v => _viewModel.ShowGrid = v));
        view.Menu!.Items.Add(Toggle("Show Objects", () => _viewModel.ShowObjects, v => _viewModel.ShowObjects = v));
        view.Menu!.Items.Add(Toggle("Show Water", () => _viewModel.ShowWater, v => _viewModel.ShowWater = v));
        view.Menu!.Items.Add(Toggle("Show Waypoints", () => _viewModel.ShowWaypoints, v => _viewModel.ShowWaypoints = v));
        view.Menu!.Items.Add(new NativeMenuItemSeparator());
        view.Menu!.Items.Add(Toggle("Lock Camera Angle", () => _viewModel.IsLockAngle, v => _viewModel.IsLockAngle = v));
        view.Menu!.Items.Add(Toggle("Top-Down View", () => _viewModel.IsTopDown, v => _viewModel.IsTopDown = v));
        view.Menu!.Items.Add(new NativeMenuItemSeparator());
        view.Menu!.Items.Add(Toggle("Show Passability (Ctrl+I)", () => _viewModel.ShowPassability, v => _viewModel.ShowPassability = v));
        menu.Items.Add(view);

        var windows = HeaderMenu("Windows");
        windows.Menu!.Items.Add(Item("Scripts…", null, async (_, _) =>
            await AppMessageBox.ShowAsync(this, "Scripts", "Scripts Editor not yet implemented.")));
        windows.Menu!.Items.Add(Item("Teams…", null, (_, _) => ShowOwnedDialog(new TeamsWindow(_viewModel.CurrentMap))));
        windows.Menu!.Items.Add(Item("Player List…", null, (_, _) => ShowOwnedDialog(new PlayerListWindow(_viewModel.CurrentMap))));
        windows.Menu!.Items.Add(new NativeMenuItemSeparator());
        windows.Menu!.Items.Add(Item("Map INI Editor…", null, (_, _) => ShowOwnedDialog(new MapIniWindow(_viewModel.CurrentMap))));
        windows.Menu!.Items.Add(Item("Map String Table…", null, (_, _) => ShowOwnedDialog(new MapStrEditorWindow(_viewModel.CurrentMap))));
        windows.Menu!.Items.Add(Item("Import Report…", null, OnMenuImportReport));
        menu.Items.Add(windows);

        var help = HeaderMenu("Help");
        help.Menu!.Items.Add(Item("Settings…", null, (_, _) => ShowOwnedDialog(new SettingsWindow())));
        help.Menu!.Items.Add(new NativeMenuItemSeparator());
        help.Menu!.Items.Add(Item("About…", null, async (_, _) =>
            await AppMessageBox.ShowAsync(
                this,
                "About Panopticon World Builder",
                "Panopticon World Builder\nVersion 0.1 (pre-release)\n\nhttps://github.com/Panopticon/Panopticon")));
        menu.Items.Add(help);

        return menu;
    }

    private static NativeMenuItem HeaderMenu(string header)
    {
        return new NativeMenuItem
        {
            Header = header,
            Menu = new NativeMenu(),
        };
    }

    private static NativeMenuItem Item(
        string header, string? gesture, EventHandler handler)
    {
        var item = new NativeMenuItem
        {
            Header = header,
        };
        if (gesture is not null)
        {
            item.Gesture = KeyGesture.Parse(gesture);
        }

        item.Click += handler;
        return item;
    }

    private static NativeMenuItem Toggle(
        string header,
        Func<bool> get,
        Action<bool> set)
    {
        var item = new NativeMenuItem
        {
            Header = header,
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = get(),
        };
        item.Click += (_, _) =>
        {
            set(!get());
            item.IsChecked = get();
        };
        return item;
    }

    private async void ShowOwnedDialog(Window dialog)
    {
        await dialog.ShowDialog(this);
    }

    // ── Import Report window (WP1042) ─────────────────────────────────────

    private void OnMenuImportReport(object? sender, EventArgs e)
    {
        ShowImportReportForCapture();
    }

    /// <summary>
    /// Opens the single modeless Import Report window, or activates and refreshes it when
    /// already open; shared by the Windows menu path and the capture driver.
    /// </summary>
    internal void ShowImportReportForCapture()
    {
        if (_reportWindow is null)
        {
            _reportWindow = new ImportReportWindow();
            _reportWindow.AttachOwner(this);
            _reportWindow.CenterViewportRequested += OnReportCenterViewportRequested;
            _reportWindow.Closed += (_, _) => _reportWindow = null;
        }
        else
        {
            _reportWindow.Activate();
        }

        _reportWindow.ShowReport(_viewModel.ImportReport, ActiveMapDisplayName(), _viewModel.ReportRetainedAcrossReload);
        _reportWindow.Show();
    }

    internal void CloseImportReportForCapture()
    {
        _reportWindow?.Close();
    }

    /// <summary>
    /// Reloads the active document in the viewport the way a reopen would, without
    /// changing the document instance; capture driver seam.
    /// </summary>
    internal void ReloadViewportForCapture()
    {
        if (_viewModel.CurrentMap is { } map)
        {
            _viewportRenderer.LoadMap(map);
        }
    }

    /// <summary>
    /// Opens a saved package directory through the existing open path; the document
    /// change clears the import report through the view model. Capture driver seam.
    /// </summary>
    internal void LoadPackageForCapture(string packageDirectory)
    {
        _viewModel.CurrentMap = EditorMap.OpenPackage(packageDirectory);
        _viewModel.StatusMessage = $"Opened package: {Path.GetFileName(packageDirectory)}";
    }

    /// <summary>
    /// WP1023: runs the explicit Reload Saved Package path for the capture driver (the
    /// saved document is clean, so no prompt applies); NotAPackage when nothing is planned.
    /// </summary>
    internal GeospatialImportReloadOutcome ReloadCurrentPackageForCapture()
    {
        var handle = _viewModel.PlanPackageReload();
        return handle is null
            ? GeospatialImportReloadOutcome.NotAPackage
            : CompleteReload(handle);
    }

    /// <summary>WP1023: captures the reload intent for the capture driver before any step that could invalidate it.</summary>
    internal GeospatialImportReloadHandle? PlanPackageReloadForCapture() => _viewModel.PlanPackageReload();

    /// <summary>
    /// WP1023: runs the post-prompt part of the menu handler on a planned intent, the same
    /// status step included.
    /// </summary>
    internal GeospatialImportReloadOutcome ReloadPlannedPackageForCapture(GeospatialImportReloadHandle handle)
    {
        return CompleteReload(handle);
    }

    internal ImportReportWindow? ReportWindowForCapture => _reportWindow;

    private void OnReportCenterViewportRequested(double x, double y)
    {
        if (_viewportRenderer.CenterOn(x, y))
        {
            _viewModel.StatusMessage = $"Viewport centered on report entry ({x:0}, {y:0}).";
        }
        else
        {
            _viewModel.StatusMessage = "No 3D scene is loaded; save the map as a package to center the viewport.";
        }
    }

    private string? ActiveMapDisplayName()
    {
        if (_viewModel.CurrentMap is not { } map)
        {
            return null;
        }

        return map.PackageContext?.Identity?.Name
            ?? (map.FilePath is { } path ? Path.GetFileName(path) : null);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorViewModel.StatusMessage):
                _statusLabel.Text = _viewModel.StatusMessage;
                break;

            case nameof(EditorViewModel.Title):
                Title = _viewModel.Title;
                break;

            case nameof(EditorViewModel.CurrentMap) when _viewModel.CurrentMap is not null:
                _viewportRenderer.LoadMap(_viewModel.CurrentMap);
                _viewModel.EnsureScenarioPopulation();
                RefreshPopulationPanel();
                break;

            case nameof(EditorViewModel.ScenarioPopulation):
                RefreshPopulationPanel();
                break;

            case nameof(EditorViewModel.ImportReport):
                _reportWindow?.ShowReport(_viewModel.ImportReport, ActiveMapDisplayName(), _viewModel.ReportRetainedAcrossReload);
                break;

            case nameof(EditorViewModel.ActiveTool):
                _viewportRenderer.ActiveTool = _viewModel.ActiveTool;
                _viewModel.StatusMessage = _viewModel.ActiveTool?.Name ?? "Ready";
                break;

            case nameof(EditorViewModel.UndoStateVersion):
                _viewportRenderer.RequestTerrainReload();
                break;

            case nameof(EditorViewModel.ShowGrid):
                _viewportRenderer.ShowGrid = _viewModel.ShowGrid;
                break;

            case nameof(EditorViewModel.ShowObjects):
                _viewportRenderer.ShowObjects = _viewModel.ShowObjects;
                break;

            case nameof(EditorViewModel.ShowWater):
                _viewportRenderer.ShowWater = _viewModel.ShowWater;
                break;

            case nameof(EditorViewModel.ShowWaypoints):
                _viewportRenderer.ShowWaypoints = _viewModel.ShowWaypoints;
                break;

            case nameof(EditorViewModel.ShowPassability):
                _viewportRenderer.ShowPassability = _viewModel.ShowPassability;
                break;

            case nameof(EditorViewModel.IsLockAngle):
                _viewportRenderer.IsLockAngle = _viewModel.IsLockAngle;
                break;

            case nameof(EditorViewModel.IsTopDown):
                _viewportRenderer.IsTopDown = _viewModel.IsTopDown;
                break;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewportRenderer.Dispose();
    }

    // ── File menu ──────────────────────────────────────────────────────────

    private async void OnMenuNew(object? sender, EventArgs e)
    {
        if (!await PromptForUnsavedChangesAsync())
        {
            return;
        }

        var wizard = new NewMapWizardWindow();
        wizard.MapCreated += OnNewMapCreated;
        await wizard.ShowDialog(this);
    }

    private void OnNewMapCreated(object? sender, EditorMap map)
    {
        _viewModel.CurrentMap = map;
        _viewModel.StatusMessage = "New map created.";
    }

    private async void OnMenuOpen(object? sender, EventArgs e)
    {
        if (!await PromptForUnsavedChangesAsync())
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Map File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Generals Map") { Patterns = ["*.map"] },
            ],
        });

        if (files.Count != 1)
        {
            return;
        }

        var path = files[0].Path.LocalPath;
        try
        {
            await using var stream = File.OpenRead(path);
            var mapFile = MapFile.FromStream(stream);
            var editorMap = EditorMap.Open(mapFile, path);
            _viewModel.CurrentMap = editorMap;
            _viewModel.StatusMessage = $"Opened: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            await AppMessageBox.ShowAsync(this, "Open Error", ex.Message);
        }
    }

    private async void OnMenuOpenPackage(object? sender, EventArgs e)
    {
        if (!await PromptForUnsavedChangesAsync())
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Map Package",
            AllowMultiple = false,
        });

        if (folders.Count != 1)
        {
            return;
        }

        var path = folders[0].Path.LocalPath;
        try
        {
            var editorMap = EditorMap.OpenPackage(path);
            _viewModel.CurrentMap = editorMap;
            _viewModel.StatusMessage = $"Opened package: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            await AppMessageBox.ShowAsync(this, "Open Package Error", ex.Message);
        }
    }

    private async void OnMenuImportGeospatial(object? sender, EventArgs e)
    {
        var dialog = CreateImportDialog();
        await dialog.ShowDialog(this);
        await ApplyAcceptedImportAsync(dialog);
    }

    private async void OnMenuSave(object? sender, EventArgs e)
    {
        if (_viewModel.CurrentMap is null)
        {
            return;
        }

        if (_viewModel.CurrentMap.FilePath is null)
        {
            if (_viewModel.CurrentMap.IsPackage)
            {
                await OnMenuSaveAsPackageAsync();
            }
            else
            {
                await OnMenuSaveAsAsync();
            }

            return;
        }

        try
        {
            SaveActiveDocument();
        }
        catch (Exception ex)
        {
            await AppMessageBox.ShowAsync(this, "Save Error", ex.Message);
        }
    }

    /// <summary>The Save command's body for a document that already has a path.</summary>
    private void SaveActiveDocument()
    {
        _viewModel.CurrentMap!.Save();
        _viewModel.StatusMessage = "Map saved.";
    }

    /// <summary>Runs the Save command's body without dialogs; capture seam.</summary>
    internal void SaveForCapture() => SaveActiveDocument();

    private async void OnMenuSaveAsPackage(object? sender, EventArgs e) => await OnMenuSaveAsPackageAsync();

    /// <summary>
    /// The part of Reload Saved Package after the prompt: the view model commits and a
    /// non-null description becomes the status, so a stale reload leaves the newer map,
    /// its report, and the status untouched; a failed load is reported as a dialog by the
    /// caller.
    /// </summary>
    private GeospatialImportReloadOutcome CompleteReload(GeospatialImportReloadHandle handle)
    {
        var outcome = _viewModel.ReloadCurrentPackage(handle);
        if (GeospatialImportReloadStatus.Describe(outcome, handle.SavedPackagePath) is { } status)
        {
            _viewModel.StatusMessage = status;
        }

        return outcome;
    }

    /// <summary>
    /// WP1023: File > Reload Saved Package. The intent is captured before the
    /// unsaved-changes prompt and validated again after the load, so a stale reload
    /// discards the candidate and leaves the newer map, report, and status intact.
    /// </summary>
    private async void OnMenuReloadPackage(object? sender, EventArgs e)
    {
        var handle = _viewModel.PlanPackageReload(); // intent captured before the prompt
        if (handle is null || handle.SavedPackagePath is null)
        {
            _viewModel.StatusMessage = "Reload Saved Package requires the current map to be a saved package.";
            return;
        }

        if (!await PromptForUnsavedChangesAsync())
        {
            return; // decline: nothing changes
        }

        var outcome = CompleteReload(handle);
        if (outcome is GeospatialImportReloadOutcome.LoadFailed)
        {
            await AppMessageBox.ShowAsync(this, "Reload Error", _viewModel.ReloadFault?.Message ?? "The package could not be reloaded.");
        }
    }

    private async Task OnMenuSaveAsPackageAsync()
    {
        if (_viewModel.CurrentMap is null)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Save Map As Package",
            AllowMultiple = false,
        });

        if (folders.Count != 1)
        {
            return;
        }

        try
        {
            var path = folders[0].Path.LocalPath;
            SaveAsPackageTo(path);
            _viewModel.StatusMessage = $"Saved package: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            await AppMessageBox.ShowAsync(this, "Save As Package Error", ex.Message);
        }
    }

    /// <summary>
    /// Saves the active document as a package at the given path. The 3D preview loads
    /// saved packages only, so the first package save of a document also loads the scene
    /// on the same document instance while the undo history and the bound import report
    /// stay as they are; a document that already has a path is saved without a reload.
    /// </summary>
    private void SaveAsPackageTo(string path)
    {
        var map = _viewModel.CurrentMap!;
        var isFirstPackageSave = map.FilePath is null;
        map.SaveAsPackage(path);
        if (isFirstPackageSave)
        {
            _viewportRenderer.LoadMap(map);
        }
    }

    /// <summary>Runs Save As Package to a fixed directory without dialogs; capture seam.</summary>
    internal void SaveAsPackageForCapture(string directory)
    {
        SaveAsPackageTo(directory);
        _viewModel.StatusMessage = $"Saved package: {Path.GetFileName(directory)}";
    }

    private async void OnMenuSaveAs(object? sender, EventArgs e) => await OnMenuSaveAsAsync();

    private async Task OnMenuSaveAsAsync()
    {
        if (_viewModel.CurrentMap is null)
        {
            return;
        }

        var defaultName = _viewModel.CurrentMap.FilePath is { } existing
            ? Path.GetFileName(existing)
            : "untitled.map";

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Map As",
            SuggestedFileName = defaultName,
            FileTypeChoices =
            [
                new FilePickerFileType("Generals Map") { Patterns = ["*.map"] },
            ],
        });

        if (file is null)
        {
            return;
        }

        try
        {
            var path = file.Path.LocalPath;
            _viewModel.CurrentMap.SaveAs(path);
            _viewModel.StatusMessage = $"Saved: {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            await AppMessageBox.ShowAsync(this, "Save As Error", ex.Message);
        }
    }

    private async void OnMenuExit(object? sender, EventArgs e)
    {
        if (!await PromptForUnsavedChangesAsync())
        {
            return;
        }

        Close();
    }

    private async Task<bool> PromptForUnsavedChangesAsync()
    {
        if (_viewModel.CurrentMap?.IsDirty != true)
        {
            return true;
        }

        return await AppMessageBox.ShowAsync(
            this,
            "Unsaved Changes",
            "The current map has unsaved changes. Continue and discard them?",
            "Discard",
            "Cancel");
    }

    // ── Keyboard shortcuts ─────────────────────────────────────────────────

    public void HandleKeyboardShortcut(string key, bool ctrl, bool shift, bool alt)
    {
        if (ctrl)
        {
            switch (key.ToUpperInvariant())
            {
                case "Z":
                    if (shift)
                    {
                        _viewModel.Redo();
                    }
                    else
                    {
                        _viewModel.Undo();
                    }

                    return;

                case "Y":
                    _viewModel.Redo();
                    return;

                case "S":
                    if (shift)
                    {
                        _ = OnMenuSaveAsAsync();
                    }
                    else
                    {
                        OnMenuSave(null, EventArgs.Empty);
                    }

                    return;

                case "N":
                    OnMenuNew(null, EventArgs.Empty);
                    return;

                case "O":
                    OnMenuOpen(null, EventArgs.Empty);
                    return;

                case "I":
                    _viewModel.ShowPassability = !_viewModel.ShowPassability;
                    return;
            }
        }

        if (!ctrl && !shift && !alt)
        {
            switch (key.ToUpperInvariant())
            {
                case "A":
                    _viewModel.ActiveTool = _viewModel.SelectTool;
                    return;

                case "H":
                    _viewModel.ActiveTool = _viewModel.MoundTool;
                    return;

                case "D":
                    _viewModel.ActiveTool = _viewModel.DigTool;
                    return;

                case "T":
                    _viewModel.ActiveTool = _viewModel.PaintTileTool;
                    return;

                case "P":
                    _viewModel.ActiveTool = _viewModel.PlaceObjectTool;
                    return;

                case "DELETE":
                case "BACKSPACE":
                    _viewModel.DeleteSelected();
                    return;
            }
        }
    }
}
