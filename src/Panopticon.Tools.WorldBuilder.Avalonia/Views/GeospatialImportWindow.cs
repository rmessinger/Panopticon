using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Panopticon.Data;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tools.WorldBuilder.Avalonia.Views;

/// <summary>
/// Modal File > Import Geospatial Map dialog: manifest and options, live progress with
/// cancellation, and a pre-accept preview of the generated map. The candidate document is
/// handed to the main window only through <see cref="AcceptedDocument"/>; Cancel, Discard,
/// closing the dialog, and failures never touch the active document.
/// </summary>
public sealed class GeospatialImportWindow : WbDialog
{
    private readonly GameInstallation? _installation;
    private readonly string? _installationReason;
    private readonly WorldBuilderGeospatialImportSession _session = new();

    private readonly TextBox _manifestEntry = Entry();
    private readonly TextBox _mapNameEntry = Entry();
    private readonly TextBox _texturesEntry = Entry();
    private readonly TextBox _skirmishEntry = Entry();
    private readonly TextBlock _validationError = new()
    {
        IsVisible = false,
        Foreground = new SolidColorBrush(WbTheme.Error),
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
    };

    private readonly Grid _optionsPanel;
    private readonly StackPanel _progressPanel;
    private readonly Grid _previewPanel;
    private readonly StackPanel _outcomePanel;

    private readonly TextBlock _stageText = new()
    {
        Text = "Preparing…",
        FontSize = 14,
        Foreground = new SolidColorBrush(WbTheme.Text),
    };
    private readonly ProgressBar _progressBar = new() { Maximum = 5 };
    private readonly Button _cancelButton;

    private readonly TextBlock _summaryText = new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(WbTheme.Text),
    };

    private readonly TextBlock _outcomeText = new()
    {
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(WbTheme.Text),
    };

    private readonly Image _terrainImage = PreviewImage();
    private readonly Image _imageryImage = PreviewImage();
    private readonly TextBlock _waypointHint = Hint(
        "Mapped package waypoints are not shown in the editor; Save As Package of the imported document re-emits them unchanged.");
    private readonly TextBlock _imageryEmptyText = new()
    {
        Text = "No imagery in this package",
        FontSize = 13,
        Foreground = new SolidColorBrush(WbTheme.TextDim),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsVisible = false,
    };
    private WriteableBitmap? _terrainBitmap;
    private WriteableBitmap? _imageryBitmap;
    private string _manifestPath = string.Empty;
    private string? _mapName;
    private bool _isClosed;
    private readonly TaskCompletionSource<GeospatialImportSessionState> _previewShown =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<GeospatialImportSessionState> _outcomeShown =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _previewRendered =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// The staged document, non-null only after the user clicked Accept inside the dialog;
    /// every other exit (Cancel, Discard, close, failure) leaves it null.
    /// </summary>
    public EditorMap? AcceptedDocument { get; private set; }

    /// <summary>
    /// WP1042: the typed import result behind the accepted document, set together with
    /// <see cref="AcceptedDocument"/>; the main window binds its report from this result.
    /// </summary>
    public WorldBuilderGeospatialImportResult? AcceptedResult { get; private set; }

    /// <summary>The map name from the options, or the manifest file name without extension.</summary>
    public string AcceptedMapName { get; private set; } = string.Empty;

    /// <summary>How the dialog ended; Closed until an outcome is reached.</summary>
    public GeospatialImportDialogOutcome Outcome { get; private set; }

    /// <summary>Raised on the UI thread for every progress notification while the dialog is open.</summary>
    internal event Action<GeospatialImportProgress>? ProgressReported;

    /// <summary>Completes when the preview panel is shown, carrying the previewing state.</summary>
    internal Task PreviewShown => _previewShown.Task;

    /// <summary>Completes when the cancelled or failed outcome panel is shown.</summary>
    internal Task OutcomeShown => _outcomeShown.Task;

    /// <summary>Completes after the overview bitmaps are assigned and a render pass settled.</summary>
    internal Task PreviewRendered => _previewRendered.Task;

    /// <summary>Fills the options entries for scripted runs; no validation happens here.</summary>
    internal void ApplyOptions(string manifestPath, string? mapName, string? textureMapPath, string? skirmish)
    {
        _manifestEntry.Text = manifestPath;
        _mapNameEntry.Text = mapName ?? string.Empty;
        _texturesEntry.Text = textureMapPath ?? string.Empty;
        _skirmishEntry.Text = skirmish ?? string.Empty;
    }

    public GeospatialImportWindow(GameInstallation? installation, string? installationReason = null)
        : base("Import Geospatial Map", 1000, 700)
    {
        _installation = installation;
        _installationReason = installationReason;
        _cancelButton = BuildCancelButton();
        _optionsPanel = BuildOptionsPanel();
        _progressPanel = BuildProgressPanel();
        _previewPanel = BuildPreviewPanel();
        _outcomePanel = BuildOutcomePanel();

        Content = new Grid
        {
            Children =
            {
                _optionsPanel,
                _progressPanel,
                _previewPanel,
                _outcomePanel,
            },
        };
        ShowPanel(_optionsPanel);

        Closed += (_, _) =>
        {
            _isClosed = true;
            _session.Close();
            _terrainBitmap?.Dispose();
            _imageryBitmap?.Dispose();
        };
    }

    // ── Options panel ──────────────────────────────────────────────────────

    private Grid BuildOptionsPanel()
    {
        var manifestBrowse = SecondaryButton("Browse…");
        manifestBrowse.Click += async (_, _) => await BrowseJsonAsync(_manifestEntry, "Geospatial Import Manifest");

        var texturesBrowse = SecondaryButton("Browse…");
        texturesBrowse.Click += async (_, _) => await BrowseJsonAsync(_texturesEntry, "Texture Map JSON");

        var cancel = SecondaryButton("Cancel");
        cancel.Click += (_, _) => Close();

        var import = PrimaryButton("Import");
        import.Click += OnImportClicked;

        return new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children =
            {
                new ScrollViewer
                {
                    Content = new StackPanel
                    {
                        Margin = new Thickness(24),
                        Spacing = 14,
                        Children =
                        {
                            Heading("Import Geospatial Map"),
                            OptionRow("Manifest", PathRow(_manifestEntry, manifestBrowse)),
                            OptionRow(
                                "Map name",
                                _mapNameEntry,
                                Hint("Optional. Default: the manifest file name without extension.")),
                            OptionRow(
                                "Texture map JSON",
                                PathRow(_texturesEntry, texturesBrowse),
                                Hint("Optional. Default: the textures of the installed Generals, as the GeoImport CLI resolves them.")),
                            OptionRow(
                                "Skirmish slots",
                                _skirmishEntry,
                                Hint("Optional. Semicolon-separated faction:x,y pairs in game units, for example FactionAmerica:100,100;FactionGLA:300,300.")),
                            _validationError,
                        },
                    },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(24),
                    Children = { cancel, import },
                },
            },
        };
    }

    private static StackPanel OptionRow(string label, Control content, Control? hint = null)
    {
        var row = new StackPanel
        {
            Spacing = 4,
            Children = { Label(label), content },
        };

        if (hint is not null)
        {
            row.Children.Add(hint);
        }

        return row;
    }

    private static Grid PathRow(TextBox entry, Button browse)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,Auto"),
        };
        Grid.SetColumn(entry, 0);
        Grid.SetColumn(browse, 2);
        row.Children.Add(entry);
        row.Children.Add(browse);
        return row;
    }

    private async Task BrowseJsonAsync(TextBox target, string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(title) { Patterns = ["*.json"] },
            ],
        });

        if (files.Count == 1)
        {
            target.Text = files[0].Path.LocalPath;
        }
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        await RunImportAsync();
    }

    /// <summary>
    /// Runs the import through the real dialog panels: options validation, progress with
    /// cancellation, then preview or outcome. Returns the settled session state, or Idle
    /// when a guard (blank options, second run) kept the dialog on the options panel.
    /// </summary>
    internal async Task<GeospatialImportSessionState> RunImportAsync()
    {
        if (!TryBuildOptions(out var options, out var error))
        {
            _validationError.Text = error;
            _validationError.IsVisible = true;
            return GeospatialImportSessionState.Idle;
        }

        _validationError.IsVisible = false;
        ShowPanel(_progressPanel);

        // Created on the UI thread, so Report posts back to the UI thread.
        var progress = new Progress<GeospatialImportProgress>(OnProgress);
        if (!_session.Start(options, progress))
        {
            ShowPanel(_optionsPanel);
            _validationError.Text = "Another import is already running in this dialog.";
            _validationError.IsVisible = true;
            return GeospatialImportSessionState.Idle;
        }

        var state = await _session.Completion!;
        if (_isClosed)
        {
            // The dialog was closed while the run was in flight; the session discarded
            // the outcome, and no control of the closed window may be touched.
            return state;
        }

        switch (state)
        {
            case GeospatialImportSessionState.Previewing:
                ShowPreview();
                break;

            case GeospatialImportSessionState.Cancelled:
                Outcome = GeospatialImportDialogOutcome.Cancelled;
                ShowCancelled();
                break;

            default:
                // Failed also covers a session fault; the session settles faults as Failed.
                Outcome = GeospatialImportDialogOutcome.Failed;
                ShowFailed();
                break;
        }

        return state;
    }

    private bool TryBuildOptions(out WorldBuilderGeospatialImportOptions options, out string error)
    {
        options = null!;
        error = string.Empty;

        var manifestPath = _manifestEntry.Text?.Trim() ?? string.Empty;
        if (manifestPath.Length == 0)
        {
            error = "A manifest file is required.";
            return false;
        }

        IReadOnlyList<GeneratedMapSkirmishSlot>? slots = null;
        if (!string.IsNullOrWhiteSpace(_skirmishEntry.Text))
        {
            if (!GeneralsGeneratedMapSkirmishConfiguration.TryParse(_skirmishEntry.Text, out var parsed, out var skirmishError))
            {
                error = skirmishError;
                return false;
            }

            slots = parsed;
        }

        var mapName = NullIfBlank(_mapNameEntry.Text);
        var texturesPath = NullIfBlank(_texturesEntry.Text);
        if (_installation is not { } installation)
        {
            error = "The terrain texture catalog needs a Generals installation. " +
                (_installationReason ?? "No Generals installation was found.") +
                " Set CNC_GENERALS_PATH, or save the path in Help > Settings and restart.";
            return false;
        }

        var diagnostics = new GeoDiagnosticBag();
        var textureMap = texturesPath is not null
            ? WorldBuilderGeospatialImportTextureMaps.CreateFromFile(texturesPath, installation, diagnostics)
            : WorldBuilderGeospatialImportTextureMaps.CreateDefault(installation, diagnostics);

        if (textureMap is null)
        {
            error = string.Join(
                "\n",
                diagnostics.Items.Select(d => $"{d.Stage} {d.Code}: {d.Message}"));
            return false;
        }

        _manifestPath = manifestPath;
        _mapName = mapName;
        options = new WorldBuilderGeospatialImportOptions(manifestPath, mapName, textureMap, slots);

        return true;
    }

    private static string? NullIfBlank(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    // ── Progress panel ─────────────────────────────────────────────────────

    private StackPanel BuildProgressPanel()
    {
        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 14,
            MinWidth = 480,
            Children =
            {
                Heading("Import Geospatial Map"),
                _stageText,
                _progressBar,
                _cancelButton,
            },
        };
    }

    private Button BuildCancelButton()
    {
        var cancel = SecondaryButton("Cancel");
        cancel.Click += (_, _) =>
        {
            cancel.IsEnabled = false;
            cancel.Content = "Cancelling…";
            _session.Cancel();
        };

        return cancel;
    }

    private void OnProgress(GeospatialImportProgress progress)
    {
        if (_isClosed)
        {
            return;
        }

        if (progress.Kind != GeospatialImportProgressKind.StageStarted || progress.Stage is not { } stage)
        {
            ProgressReported?.Invoke(progress);
            return;
        }

        _progressBar.Value += 1;
        _stageText.Text = DescribeStage(stage);
        ProgressReported?.Invoke(progress);
    }

    private static string DescribeStage(GeospatialImportProgressStage stage)
    {
        return stage switch
        {
            GeospatialImportProgressStage.ReadSources => "Reading sources…",
            GeospatialImportProgressStage.GenerateChunks => "Generating chunks…",
            GeospatialImportProgressStage.WritePayload => "Writing payload…",
            GeospatialImportProgressStage.Convert => "Converting package…",
            GeospatialImportProgressStage.OpenPackage => "Opening package…",
            _ => stage.ToString(),
        };
    }

    // ── Preview panel ──────────────────────────────────────────────────────

    private Grid BuildPreviewPanel()
    {
        var accept = PrimaryButton("Accept");
        accept.Click += OnAcceptClicked;

        var discard = SecondaryButton("Discard");
        discard.Click += (_, _) =>
        {
            Outcome = GeospatialImportDialogOutcome.Discarded;
            _session.Discard();
            Close();
        };

        var terrainCard = Card("Terrain (elevations)", _terrainImage);
        var imageryCard = Card(
            "Imagery (retained)",
            new Grid { Children = { _imageryImage, _imageryEmptyText } });
        Grid.SetColumn(terrainCard, 0);
        Grid.SetColumn(imageryCard, 2);

        var summaryScroll = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 10,
                Children = { _summaryText, _waypointHint },
            },
        };
        Grid.SetColumn(summaryScroll, 4);

        var overviewLayout = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*,12,340"),
            Children = { terrainCard, imageryCard, summaryScroll },
        };
        Grid.SetRow(overviewLayout, 0);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 0, 16, 16),
            Children = { discard, accept },
        };
        Grid.SetRow(buttons, 1);

        return new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children = { overviewLayout, buttons },
        };
    }

    private static Image PreviewImage()
    {
        return new Image
        {
            Stretch = Stretch.Uniform,
            MaxWidth = 260,
            MaxHeight = 470,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private void ShowPreview()
    {
        // The candidate is an unsaved package document, which the runtime renderer refuses
        // for the 3D preview; the overview renders exactly what the document holds instead.
        var overview = GeospatialImportOverview.FromDocument(_session.Candidate!, 512);
        _terrainBitmap = ToBitmap(overview.Width, overview.Height, overview.TerrainRgba);
        _terrainImage.Source = _terrainBitmap;

        if (overview.ImageryRgba is { } imagery)
        {
            _imageryBitmap = ToBitmap(overview.ImageryWidth, overview.ImageryHeight, imagery);
            _imageryImage.Source = _imageryBitmap;
            _imageryImage.IsVisible = true;
            _imageryEmptyText.IsVisible = false;
        }
        else
        {
            _imageryImage.IsVisible = false;
            _imageryEmptyText.IsVisible = true;
        }

        _summaryText.Text = BuildSummaryText();
        ShowPanel(_previewPanel);
        _previewShown.TrySetResult(GeospatialImportSessionState.Previewing);
        _ = CompletePreviewRenderedAsync();
    }

    private async Task CompletePreviewRenderedAsync()
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            _previewRendered.TrySetResult();
        }
        catch (Exception exception)
        {
            _previewRendered.TrySetException(exception);
        }
    }

    private static WriteableBitmap ToBitmap(int width, int height, byte[] rgba)
    {
        // The overview buffer is RGBA; the bitmap layout is BGRA.
        var bgra = new byte[rgba.Length];
        for (var offset = 0; offset + 3 < rgba.Length; offset += 4)
        {
            bgra[offset] = rgba[offset + 2];
            bgra[offset + 1] = rgba[offset + 1];
            bgra[offset + 2] = rgba[offset];
            bgra[offset + 3] = rgba[offset + 3];
        }

        var bitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        using var frame = bitmap.Lock();
        Marshal.Copy(bgra, 0, frame.Address, bgra.Length);
        return bitmap;
    }

    private string BuildSummaryText()
    {
        var result = _session.Result!;
        var summary = GeospatialImportPreviewSummary.FromResult(result);
        var invariant = CultureInfo.InvariantCulture;
        var lines = new List<string>
        {
            $"Lattice: {summary.LatticeWidth} x {summary.LatticeHeight} points",
            $"Extent: {summary.ExtentXGameUnits.ToString("0.#", invariant)} x {summary.ExtentYGameUnits.ToString("0.#", invariant)} game units",
            $"Chunks: {summary.ChunkCount} ({summary.ChunksX} x {summary.ChunksY})",
            $"Objects: {summary.ObjectCount}",
            $"Editor-visible waypoints: {summary.EditorVisibleWaypointCount}",
            $"Imagery: {(summary.HasImagery ? "yes" : "no")}",
            $"Buildings: {(summary.HasBuildings ? "yes" : "no")}",
            $"{summary.ErrorCount} error(s), {summary.WarningCount} warning(s)",
        };

        lines.AddRange(result.ImportDiagnostics
            .Take(8)
            .Select(d => $"{d.Stage} {d.Code}: {d.Message}"));

        lines.Add($"{summary.Limitations.Count} limitation(s)");

        return string.Join("\n", lines);
    }

    // ── Outcome panel ──────────────────────────────────────────────────────

    private StackPanel BuildOutcomePanel()
    {
        var close = SecondaryButton("Close");
        close.Click += (_, _) => Close();

        return new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 14,
            MinWidth = 480,
            Children =
            {
                Heading("Import Geospatial Map"),
                _outcomeText,
                close,
            },
        };
    }

    private void ShowCancelled()
    {
        var stage = _session.Result?.CancelledAt;
        _outcomeText.Text = stage is { } at
            ? $"Import cancelled.\n\nThe import was cancelled during the {at} stage."
            : "Import cancelled.\n\nThe import was cancelled before any stage started.";
        ShowPanel(_outcomePanel);
        _outcomeShown.TrySetResult(GeospatialImportSessionState.Cancelled);
    }

    private void ShowFailed()
    {
        var lines = new List<string> { "Import failed." };
        var result = _session.Result;
        if (result is not null)
        {
            lines.AddRange(result.Diagnostics
                .Where(d => d.Stage != GeospatialImportStage.Cleanup)
                .Select(d => $"{d.Stage} {d.Code}: {d.Message}"));

            if (!result.TempDirectoriesRemoved)
            {
                lines.AddRange(result.Diagnostics
                    .Where(d => d.Stage == GeospatialImportStage.Cleanup)
                    .Select(d => d.SourcePath is { } path
                        ? $"Temporary directory not removed: {path}"
                        : $"Temporary directory not removed: {d.Message}"));
            }
        }
        else if (_session.Fault is { } fault)
        {
            lines.Add(fault.Message);
        }

        _outcomeText.Text = string.Join("\n", lines);
        ShowPanel(_outcomePanel);
        _outcomeShown.TrySetResult(GeospatialImportSessionState.Failed);
    }

    // ── Accept and layout helpers ──────────────────────────────────────────

    private void OnAcceptClicked(object? sender, EventArgs e)
    {
        // The session drops its result when the candidate is handed over, so the typed
        // result behind the accepted document is read before Accept().
        var result = _session.Result;
        var candidate = _session.Accept();
        if (candidate is null)
        {
            // The candidate was already dropped; nothing may be handed over.
            return;
        }

        AcceptedDocument = candidate;
        AcceptedResult = result;
        AcceptedMapName = _mapName is { Length: > 0 } name
            ? name
            : Path.GetFileNameWithoutExtension(_manifestPath);
        Outcome = GeospatialImportDialogOutcome.Accepted;
        Close();
    }

    private void ShowPanel(Control panel)
    {
        _optionsPanel.IsVisible = panel == _optionsPanel;
        _progressPanel.IsVisible = panel == _progressPanel;
        _previewPanel.IsVisible = panel == _previewPanel;
        _outcomePanel.IsVisible = panel == _outcomePanel;
    }
}
