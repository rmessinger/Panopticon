using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tools.WorldBuilder.Avalonia.Views;

/// <summary>
/// WP1042: modeless Import Report window for the active document's typed
/// <see cref="GeospatialImportReport"/>. Content is rebuilt on every ShowReport call and
/// the window holds no report state of its own; a positioned diagnostic can ask the owner
/// to center the viewport through <see cref="CenterViewportRequested"/>. Dark theme like
/// the modal dialogs, but resizable and modeless.
/// </summary>
public sealed class ImportReportWindow : Window
{
    private GeospatialImportReportEntry[] _orderedEntries = [];
    private ListBox? _diagnosticsList;
    private Button? _centerButton;

    public ImportReportWindow()
    {
        Title = "Import Report";
        Width = 980;
        Height = 720;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(WbTheme.Panel);
        Foreground = new SolidColorBrush(WbTheme.Text);
    }

    /// <summary>Raised with the map position of the selected diagnostic; the owner centers its viewport.</summary>
    public event Action<double, double>? CenterViewportRequested;

    /// <summary>
    /// Attaches the owning main window; Avalonia's Owner is protected, so the
    /// object-initializer form is not reachable from outside this class.
    /// </summary>
    internal void AttachOwner(Window owner)
    {
        Owner = owner;
    }

    public void ShowReport(GeospatialImportReport? report)
    {
        ShowReport(report, null);
    }

    public void ShowReport(GeospatialImportReport? report, string? activeMapName)
    {
        ShowReport(report, activeMapName, retainedAcrossReload: false);
    }

    public void ShowReport(GeospatialImportReport? report, string? activeMapName, bool retainedAcrossReload)
    {
        Content = report is null
            ? BuildEmpty(activeMapName)
            : BuildReport(report, retainedAcrossReload);
    }

    private Control BuildEmpty(string? activeMapName)
    {
        _diagnosticsList = null;
        _centerButton = null;
        _orderedEntries = [];

        return new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 12,
                Margin = new Thickness(16),
                Children =
                {
                    Heading("Import Report"),
                    Card(
                        "No report",
                        new StackPanel
                        {
                            Spacing = 8,
                            Children =
                            {
                                Hint(
                                    "No import report for this map. Reports exist only for maps "
                                    + "imported in this session and are not saved with the package."),
                                Hint($"Active map: {activeMapName ?? "none"}"),
                            },
                        }),
                },
            },
        };
    }

    private Control BuildReport(GeospatialImportReport report, bool retainedAcrossReload)
    {
        _diagnosticsList = null;
        _centerButton = null;
        var invariant = CultureInfo.InvariantCulture;

        var summary = new StackPanel { Spacing = 4 };
        foreach (var line in SummaryLines(report, invariant))
        {
            summary.Children.Add(BodyText(line));
        }

        var diagnosticsContent = BuildDiagnostics(report);

        var checks = new StackPanel { Spacing = 4 };
        if (report.ValidationChecks.Count == 0)
        {
            checks.Children.Add(Hint("No control points were declared in the manifest."));
        }
        else
        {
            foreach (var check in report.ValidationChecks)
            {
                checks.Children.Add(BodyText(DescribeCheck(check, invariant)));
            }
        }

        var panel = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(16),
            Children =
            {
                Heading($"Import Report: {report.MapName}"),
                Card("Summary", summary),
                Card("Diagnostics", diagnosticsContent),
                Card("Limitations", ListOrHint(report.Limitations, "No limitations were recorded.")),
                Card("Control-point checks", checks),
                Hint(
                    "Reports stay with the document imported in this session. Reload Saved Package "
                    + "keeps the report for the reloaded package; opening or creating any other map "
                    + "clears it."),
            },
        };

        if (retainedAcrossReload)
        {
            // The historical note rides directly under the heading, before the first card.
            panel.Children.Insert(
                1,
                Hint("This report describes the import accepted in this session, not the current contents of the package on disk."));
        }

        return new ScrollViewer { Content = panel };
    }

    private static List<string> SummaryLines(GeospatialImportReport report, CultureInfo invariant)
    {
        var terrain = report.TerrainSampling;
        var lines = new List<string>
        {
            $"terrain samples {terrain.SampleCount} ({terrain.FailedSampleCount} failed, "
                + $"{terrain.NoDataFillCount} no-data fills, {terrain.OutsideFillCount} outside fills)",
            $"chunks {terrain.ChunkCount}",
            $"heights {FormatNumber(report.MinHeightGameUnits, invariant)} to "
                + $"{FormatNumber(report.MaxHeightGameUnits, invariant)} game units",
            $"features {report.FeatureCount}",
            $"impassable cells {report.ImpassableCellCount}",
            $"unbuildable cells {report.UnbuildableCellCount}",
            $"passability rule applications {report.PassabilityRuleApplicationCount}",
            $"playable forced cells {report.PlayableForcedCellCount}",
            SamplingLine("imagery", report.ImagerySampling),
            SamplingLine("classification", report.ClassificationSampling),
            $"payload SHA-256 {report.PayloadSha256Hex ?? "none"}",
            $"{report.ErrorCount} error(s), {report.WarningCount} warning(s)",
        };

        return lines;
    }

    private static string SamplingLine(string label, GeospatialImportSamplingSummary? sampling)
    {
        return sampling is not { } summary
            ? $"{label} samples none"
            : $"{label} samples {summary.SampleCount} ({summary.FailedSampleCount} failed, "
                + $"{summary.NoDataFillCount} no-data fills, {summary.OutsideFillCount} outside fills)";
    }

    private Control BuildDiagnostics(GeospatialImportReport report)
    {
        var content = new StackPanel { Spacing = 8 };

        if (report.Entries.Count == 0)
        {
            content.Children.Add(Hint("No diagnostics were recorded for this import."));
            return content;
        }

        // Severity order Error, Warning, Info; OrderBy is stable, so each group keeps
        // the pipeline order of the report.
        _orderedEntries = report.Entries
            .OrderByDescending(entry => (int)entry.Severity)
            .ToArray();

        _diagnosticsList = new ListBox
        {
            MinHeight = 160,
            MaxHeight = 280,
        };
        foreach (var entry in _orderedEntries)
        {
            _diagnosticsList.Items.Add(new TextBlock
            {
                Text = DescribeEntry(entry),
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(WbTheme.Text),
            });
        }

        _diagnosticsList.SelectionChanged += OnDiagnosticsSelectionChanged;
        content.Children.Add(_diagnosticsList);

        _centerButton = SecondaryButton("Center viewport");
        _centerButton.IsEnabled = false;
        _centerButton.Click += OnCenterClicked;
        content.Children.Add(_centerButton);

        return content;
    }

    private static string DescribeEntry(GeospatialImportReportEntry entry)
    {
        // Conversion findings carry Stage Conversion, so repeating it after the source
        // reads as a stutter; the stage token is kept only when it adds information.
        var stage = entry.Stage.ToString() == entry.Source.ToString()
            ? string.Empty
            : $" | {entry.Stage}";
        var text = $"{entry.Severity} | {entry.Source}{stage} | {entry.Code}: {entry.Message}";
        return entry.StableIds.Count > 0 ? $"{text} (features {string.Join(", ", entry.StableIds)})" : text;
    }

    private static string DescribeCheck(GeospatialImportValidationCheck check, CultureInfo invariant)
    {
        return $"{check.Category} / {check.Name}: {check.Status} (expected "
            + $"{FormatNumber(check.Expected, invariant)}, actual {FormatNumber(check.Actual, invariant)}, "
            + $"tolerance {FormatNumber(check.Tolerance, invariant)} {check.Units ?? "none"})";
    }

    private void OnDiagnosticsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_centerButton is not null)
        {
            _centerButton.IsEnabled = SelectedEntry() is { } entry && entry.Positions.Count > 0;
        }
    }

    private void OnCenterClicked(object? sender, EventArgs e)
    {
        if (SelectedEntry() is { } entry && entry.Positions.Count > 0)
        {
            CenterViewportRequested?.Invoke(entry.Positions[0].X, entry.Positions[0].Y);
        }
    }

    private GeospatialImportReportEntry? SelectedEntry()
    {
        return _diagnosticsList?.SelectedIndex is { } index && index >= 0 && index < _orderedEntries.Length
            ? _orderedEntries[index]
            : null;
    }

    private static Control ListOrHint(IReadOnlyList<string> items, string emptyHint)
    {
        var panel = new StackPanel { Spacing = 4 };
        if (items.Count == 0)
        {
            panel.Children.Add(Hint(emptyHint));
            return panel;
        }

        foreach (var item in items)
        {
            panel.Children.Add(BodyText(item));
        }

        return panel;
    }

    private static TextBlock BodyText(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(WbTheme.Text),
        };
    }

    private static string FormatNumber(double? value, CultureInfo invariant)
    {
        return value is { } number ? number.ToString("0.##", invariant) : "none";
    }

    private static TextBlock Heading(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 18,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(WbTheme.Text),
            Margin = new Thickness(0, 0, 0, 8),
        };
    }

    private static TextBlock Hint(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)),
        };
    }

    private static Button SecondaryButton(string text)
    {
        return new Button
        {
            Content = text,
            Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)),
            Foreground = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
            MinWidth = 96,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    private static Border Card(string title, Control content)
    {
        return new Border
        {
            BorderBrush = new SolidColorBrush(WbTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(WbTheme.Surface),
            Padding = new Thickness(16),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontWeight = FontWeight.Bold,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
                    },
                    content,
                },
            },
        };
    }
}
