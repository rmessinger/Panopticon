using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Panopticon.Geospatial;
using Panopticon.Graphics;
using Panopticon.Tools.WorldBuilder.Avalonia.Views;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tools.WorldBuilder.Avalonia.Services;

/// <summary>
/// Scripted self-capture for the File > Import Geospatial Map command: drives the real
/// import dialog and main window under Xvfb and writes PNG frames for every stage (main
/// window, progress, preview, accepted, discard, the real unsaved-changes prompt declined,
/// cancel, error) plus a text dump of the native menu, so screenshot and GIF evidence can
/// be produced per docs/screenshots.md. Activated with --wb-import-capture; inert otherwise.
/// </summary>
internal static partial class WbImportCapture
{
    /// <summary>
    /// Texture bindings for the capture imports. The fixture maps its plaza zone to the
    /// "paved" material, which the CLI default map (grass/dirt/rock/sand) does not bind,
    /// so the capture supplies the same binding the unit tests use; both names resolve
    /// against the real install catalog.
    /// </summary>
    private const string TexturesJson = """{"grass":"GrassType1","paved":"AsphaltType1"}""";

    /// <summary>Render size for the driver-driven main viewport frames under Xvfb.</summary>
    private const uint CaptureRenderWidth = 1280;

    private const uint CaptureRenderHeight = 800;

    private static string? RequestedOutputDirectory;
    private static string? RequestedManifestPath;
    private static readonly List<string> Produced = [];

    public static void Request(string outputDirectory, string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        RequestedOutputDirectory = outputDirectory;
        RequestedManifestPath = manifestPath;
    }

    /// <summary>Schedules the capture once the main window is open; false when inert.</summary>
    public static bool TryStart(MainWindow window)
    {
        if (RequestedOutputDirectory is null || RequestedManifestPath is null)
        {
            return false;
        }

        _ = Dispatcher.UIThread.InvokeAsync(
            () => RunAsync(window, RequestedOutputDirectory, RequestedManifestPath),
            DispatcherPriority.Loaded);
        return true;
    }

    private static async Task RunAsync(
        MainWindow window,
        string outputDirectory,
        string manifestPath)
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
        try
        {
            Directory.CreateDirectory(outputDirectory);

            // a. Empty editor: menu dump, one-time renderer initialization, initial window.
            DumpMenu(window, Path.Combine(outputDirectory, "menu.txt"));

            // Initialize and advance the renderer before any import so its one-time boot and
            // LoadStatus message cannot overwrite the accepted import's status line later.
            await WaitForFramesAsync(window.ViewportRenderer, 3);
            Console.WriteLine(
                $"capture: main window Bounds {window.Bounds.Width}x{window.Bounds.Height}, "
                + $"ClientSize {window.ClientSize.Width}x{window.ClientSize.Height}");
            await CaptureAsync(window, "initial/main.png");

            // a2. Empty-state report: the modeless Import Report window before any import
            // bound a report to a document.
            window.ShowImportReportForCapture();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await CaptureAsync(window.ReportWindowForCapture!, "report-empty/window.png");
            window.CloseImportReportForCapture();

            // The fixture binds plaza to the "paved" material; write the texture bindings
            // the default map lacks so the capture imports through the dialog's real
            // textures-file path.
            var texturesPath = Path.Combine(outputDirectory, "textures.json");
            await File.WriteAllTextAsync(texturesPath, TexturesJson);
            Produced.Add($"{RelativePath(texturesPath)} {new FileInfo(texturesPath).Length} bytes");

            // b. Accepted: import, preview, Accept, apply without a prompt (empty document).
            var acceptedDialog = window.CreateImportDialog();
            Task? acceptedDrive = null;
            acceptedDialog.Opened += (_, _) => acceptedDrive = DriveAcceptAsync(acceptedDialog, tag: string.Empty);
            acceptedDialog.ApplyOptions(manifestPath, "WbImportCapture", texturesPath, null);
            await acceptedDialog.ShowDialog(window);
            await acceptedDrive!;
            await window.ApplyAcceptedImportAsync(acceptedDialog);
            await WaitForFramesAsync(window.ViewportRenderer, 3);
            await CaptureAsync(window, "accepted/main.png");
            WriteState(outputDirectory, "accepted", window.ViewModel.StatusMessage, window.ViewModel.Title);

            // a3. Accepted report: the report bound to the accepted document, shown in the
            // modeless window. Selecting the first row exercises the selection path; the
            // fixture carries no positioned entry, so no centering follows.
            window.ShowImportReportForCapture();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await CaptureAsync(window.ReportWindowForCapture!, "report/window.png");
            var reportList = window.ReportWindowForCapture!
                .GetVisualDescendants()
                .OfType<ListBox>()
                .FirstOrDefault();
            if (reportList is { ItemCount: > 0 })
            {
                reportList.SelectedIndex = 0;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            }

            WriteReportState(outputDirectory, window.ViewModel.ImportReport);
            window.CloseImportReportForCapture();

            // c. Discard: preview, then Discard; nothing touches the active document.
            var beforeDiscard = window.ViewModel.CurrentMap;
            var discardDialog = window.CreateImportDialog();
            Task? discardDrive = null;
            discardDialog.Opened += (_, _) => discardDrive = DriveDiscardAsync(discardDialog);
            discardDialog.ApplyOptions(manifestPath, "WbImportCapture", texturesPath, null);
            await discardDialog.ShowDialog(window);
            await discardDrive!;
            await window.ApplyAcceptedImportAsync(discardDialog);
            await WaitForFramesAsync(window.ViewportRenderer, 3);
            await CaptureAsync(window, "discard/main.png");
            WriteState(
                outputDirectory,
                "discard",
                window.ViewModel.StatusMessage,
                ReferenceState("CurrentMap before", beforeDiscard),
                ReferenceState("CurrentMap after", window.ViewModel.CurrentMap),
                $"CurrentMap unchanged: {ReferenceEquals(beforeDiscard, window.ViewModel.CurrentMap)}");

            // d. Declined prompt: accept a second import, decline the real unsaved-changes
            // prompt, and keep the current map.
            var beforeDecline = window.ViewModel.CurrentMap;
            var declineDialog = window.CreateImportDialog();
            Task? declineDrive = null;
            declineDialog.Opened += (_, _) => declineDrive = DriveAcceptAsync(declineDialog, tag: "-decline");
            declineDialog.ApplyOptions(manifestPath, "WbImportCapture", texturesPath, null);
            await declineDialog.ShowDialog(window);
            await declineDrive!;

            var promptSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            WatchForPrompt(desktop, promptSeen, "Cancel", "prompt/prompt.png");
            await window.ApplyAcceptedImportAsync(declineDialog);
            await promptSeen.Task;
            await WaitForFramesAsync(window.ViewportRenderer, 3);
            await CaptureAsync(window, "declined/main.png");
            WriteState(
                outputDirectory,
                "declined",
                window.ViewModel.StatusMessage,
                ReferenceState("CurrentMap before", beforeDecline),
                ReferenceState("CurrentMap after", window.ViewModel.CurrentMap),
                $"CurrentMap unchanged: {ReferenceEquals(beforeDecline, window.ViewModel.CurrentMap)}");

            // e. Cancel: request cancellation during GenerateChunks, close the outcome.
            var beforeCancel = window.ViewModel.CurrentMap;
            var cancelDialog = window.CreateImportDialog();
            Task? cancelDrive = null;
            cancelDialog.Opened += (_, _) => cancelDrive = DriveCancelAsync(cancelDialog);
            cancelDialog.ApplyOptions(manifestPath, "WbImportCapture", texturesPath, null);
            await cancelDialog.ShowDialog(window);
            await cancelDrive!;
            await window.ApplyAcceptedImportAsync(cancelDialog);
            await CaptureAsync(window, "cancelled/main.png");
            WriteState(
                outputDirectory,
                "cancelled",
                window.ViewModel.StatusMessage,
                ReferenceState("CurrentMap", window.ViewModel.CurrentMap));

            // f. Error: a manifest path that does not exist fails the import.
            var beforeError = window.ViewModel.CurrentMap;
            var errorDialog = window.CreateImportDialog();
            Task? errorDrive = null;
            errorDialog.Opened += (_, _) => errorDrive = DriveErrorAsync(errorDialog);
            errorDialog.ApplyOptions(Path.Combine(outputDirectory, "missing-manifest.json"), null, null, null);
            await errorDialog.ShowDialog(window);
            await errorDrive!;
            await window.ApplyAcceptedImportAsync(errorDialog);
            await CaptureAsync(window, "error/main.png");
            WriteState(
                outputDirectory,
                "error",
                window.ViewModel.StatusMessage,
                ReferenceState("CurrentMap before", beforeError),
                ReferenceState("CurrentMap after", window.ViewModel.CurrentMap),
                $"Dialog outcome: {errorDialog.Outcome}");
            if (window.ViewModel.StatusMessage != "Import failed: see the import dialog for diagnostics.")
            {
                throw new InvalidOperationException(
                    $"The error scenario status was '{window.ViewModel.StatusMessage}'.");
            }

            if (!ReferenceEquals(beforeError, window.ViewModel.CurrentMap))
            {
                throw new InvalidOperationException("The error scenario replaced the current map.");
            }

            if (errorDialog.Outcome != GeospatialImportDialogOutcome.Failed)
            {
                throw new InvalidOperationException($"The error scenario ended in the {errorDialog.Outcome} state.");
            }

            // h. Report lower panel: the active document is still the first accepted import
            // with its bound report. Scroll the report window to its end so the Limitations
            // and control-point sections are evidenced, and record that the lower panel
            // shows the no-control-points hint.
            var boundReport = window.ViewModel.ImportReport
                ?? throw new InvalidOperationException("The accepted import's report is no longer bound.");
            window.ShowImportReportForCapture();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            var reportScroller = window.ReportWindowForCapture!.Content as ScrollViewer
                ?? throw new InvalidOperationException("The report window content is not a ScrollViewer.");
            reportScroller.ScrollToEnd();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await CaptureAsync(window.ReportWindowForCapture, "report/window-lower.png");
            if (boundReport.Limitations.Count == 0)
            {
                throw new InvalidOperationException("The bound report carries no limitations; the lower panel cannot be evidenced.");
            }

            if (boundReport.ValidationChecks.Count != 0)
            {
                throw new InvalidOperationException("The bound report carries validation checks; the no-control-points hint is not shown.");
            }

            AppendState(
                outputDirectory,
                "report",
                $"LowerPanel: limitations {boundReport.Limitations.Count} present, validation checks 0 "
                + "(the control-point card shows the no-control-points hint)");
            window.CloseImportReportForCapture();

            // h2. Unrelated package: a second import of the same manifest, saved straight
            // to disk and never set as the active document, so the active document stays
            // dirty and the scene state is untouched; the retention block opens it as the
            // unrelated ordinary open.
            var unrelatedPackageDirectory = Path.Combine(outputDirectory, "unrelated-package");
            if (window.ViewportRenderer.Installation is not { } installation)
            {
                throw new InvalidOperationException(
                    "No Generals installation: the unrelated package cannot be imported. "
                    + (window.InstallationReason ?? "No Generals installation was found."));
            }

            var textureDiagnostics = new GeoDiagnosticBag();
            var unrelatedTextureMap = WorldBuilderGeospatialImportTextureMaps.CreateFromFile(
                texturesPath, installation, textureDiagnostics)
                ?? throw new InvalidOperationException(
                    "The capture texture map could not be loaded: "
                    + string.Join("; ", textureDiagnostics.Items.Select(d => $"{d.Code}: {d.Message}")));
            var unrelated = WorldBuilderGeospatialImporter.Run(
                new WorldBuilderGeospatialImportOptions(manifestPath, "WbUnrelated", unrelatedTextureMap));
            if (!unrelated.Success)
            {
                throw new InvalidOperationException(
                    "The unrelated import failed; there is no package for the unrelated ordinary open.");
            }

            unrelated.Document!.SaveAsPackage(unrelatedPackageDirectory);
            if (!Directory.Exists(unrelatedPackageDirectory))
            {
                throw new InvalidOperationException(
                    "The unrelated package directory is missing after the save.");
            }

            // j. Positioned diagnostic: the overlap manifest lists the plaza passability
            // rule twice, the converter's documented overlapping-mappings case, so the real
            // success-path GEO-PKG-008 diagnostic carries the plaza stable ID. The still
            // dirty first import makes the unsaved-changes prompt appear; this scenario
            // answers it with Discard, so the swap and the report bind happen behind the
            // real prompt path.
            var overlapManifest = Path.Combine(Path.GetDirectoryName(manifestPath)!, "manifest-overlap.json");
            if (!File.Exists(overlapManifest))
            {
                WriteState(
                    outputDirectory,
                    "report-center",
                    $"Skipped: {overlapManifest} was not found in the fixture; no positioned-diagnostic evidence.");
            }
            else
            {
                var overlapDialog = window.CreateImportDialog();
                Task? overlapDrive = null;
                overlapDialog.Opened += (_, _) =>
                    overlapDrive = DriveAcceptAsync(overlapDialog, tag: "-overlap", captureProgress: false);
                // The dialog's default texture map does not bind the plaza's "paved"
                // material (GEO-PKG-016), so the overlap import uses the same textures
                // file as the base scenarios.
                overlapDialog.ApplyOptions(overlapManifest, "WbOverlap", texturesPath, null);
                await overlapDialog.ShowDialog(window);
                await overlapDrive!;

                var discardSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                WatchForPrompt(desktop, discardSeen, "Discard", "prompt/prompt-discard.png");
                await window.ApplyAcceptedImportAsync(overlapDialog);
                var promptAnswered = discardSeen.Task.IsCompleted;
                if (promptAnswered)
                {
                    await discardSeen.Task;
                }

                var overlapReport = window.ViewModel.ImportReport
                    ?? throw new InvalidOperationException("The overlap import's report did not bind.");
                window.ShowImportReportForCapture();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);

                // Select the first diagnostics row that carries a map position, mirroring
                // the window's severity-ordered list.
                var ordered = overlapReport.Entries
                    .OrderByDescending(entry => (int)entry.Severity)
                    .ToArray();
                var positionedIndex = Array.FindIndex(
                    ordered,
                    entry => entry.MapX is not null && entry.MapY is not null);
                if (positionedIndex < 0)
                {
                    throw new InvalidOperationException("The overlap report carries no positioned entry.");
                }

                var positionedList = window.ReportWindowForCapture!
                    .GetVisualDescendants()
                    .OfType<ListBox>()
                    .First();
                positionedList.SelectedIndex = positionedIndex;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await CaptureAsync(window.ReportWindowForCapture, "report-positioned/window.png");

                // k. Unsaved document: no saved package has been loaded in this session, so
                // the centering click is an honest no-op with the no-scene status line.
                ClickButton(window.ReportWindowForCapture, "Center viewport");
                const string ExpectedUnsaved = "No 3D scene is loaded; save the map as a package to center the viewport.";
                if (window.ViewModel.StatusMessage != ExpectedUnsaved)
                {
                    throw new InvalidOperationException(
                        $"The unsaved centering status was '{window.ViewModel.StatusMessage}'.");
                }

                await CaptureAsync(window, "report-center/unsaved-main.png");
                WriteState(
                    outputDirectory,
                    "report-center",
                    $"Unsaved: {window.ViewModel.StatusMessage}",
                    $"PromptShown: {promptAnswered} (answered with Discard)",
                    "Entry: "
                    + DescribeEntryLine(ordered[positionedIndex]));

                // l. Camera move: save the overlap document as a package (same instance, so
                // the report stays bound), reload the viewport so the scene builds, and
                // capture before and after the centering click.
                var overlapPackageDirectory = Path.Combine(outputDirectory, "saved-package-overlap");
                window.ViewModel.CurrentMap!.SaveAsPackage(overlapPackageDirectory);
                window.ReloadViewportForCapture();
                await WaitForFramesAsync(window.ViewportRenderer, 3);

                // The rendered frame is the evidence here: the viewport's own animation
                // loop does not run under Xvfb, so its presented bitmap never updates and
                // a main-window capture would show a blank viewport regardless of the
                // camera. FrameTexture is exactly what the viewport presents.
                CaptureFrameToFile(window.ViewportRenderer, "report-center/before.png");
                ClickButton(window.ReportWindowForCapture, "Center viewport");
                await RenderFramesAsync(window.ViewportRenderer, 8);
                var savedStatus = window.ViewModel.StatusMessage;
                CaptureFrameToFile(window.ViewportRenderer, "report-center/after.png");

                var beforeSha = Sha256Of(Path.Combine(RequestedOutputDirectory!, "frames", "report-center", "before.png"));
                var afterSha = Sha256Of(Path.Combine(RequestedOutputDirectory!, "frames", "report-center", "after.png"));
                var centerLines = new List<string>();
                if (savedStatus.StartsWith("Viewport centered on report entry", StringComparison.Ordinal))
                {
                    if (beforeSha == afterSha)
                    {
                        throw new InvalidOperationException(
                            "The camera did not move: the before and after frames are identical.");
                    }

                    centerLines.Add($"Saved: {savedStatus}");
                }
                else
                {
                    centerLines.Add("Saved: no scene after reload");
                    centerLines.Add($"SavedStatus: {savedStatus}");
                }

                var positionedEntry = ordered[positionedIndex];
                centerLines.Add(
                    $"Position: ({positionedEntry.MapX!.Value.ToString("0", CultureInfo.InvariantCulture)}, "
                    + $"{positionedEntry.MapY!.Value.ToString("0", CultureInfo.InvariantCulture)})");
                centerLines.Add($"BeforeSha256: {beforeSha}");
                centerLines.Add($"AfterSha256: {afterSha}");
                AppendState(outputDirectory, "report-center", [.. centerLines]);

                // m. Retention after the camera frames: the overlap document is saved (same
                // instance, report bound), so File > Reload Saved Package keeps its report
                // across the document swap and the window shows the historical note. Then
                // ordinary opens of the same path and of the unrelated package clear it.
                var overlapReloadOutcome = window.ReloadCurrentPackageForCapture();
                if (overlapReloadOutcome != GeospatialImportReloadOutcome.ReloadedWithReport)
                {
                    throw new InvalidOperationException(
                        $"The overlap retained reload ended in {overlapReloadOutcome}.");
                }

                await WaitForFramesAsync(window.ViewportRenderer, 3);
                window.ShowImportReportForCapture();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await CaptureAsync(window.ReportWindowForCapture!, "report-reloaded-retained/window.png");
                RequireHistoricalNote(window);
                WriteState(
                    outputDirectory,
                    "report-reloaded-retained",
                    $"Outcome: {overlapReloadOutcome}",
                    $"Status: {window.ViewModel.StatusMessage}",
                    $"ReportBound: {window.ViewModel.ImportReport is not null}",
                    $"Heading: {RequireHeadingText(window)}",
                    $"Entries: {window.ViewModel.ImportReport?.Entries.Count ?? 0}");

                // m2. Stale completion: an intent planned on the retained overlap document
                // is completed after a NEWER import; the reload ends stale and must leave
                // the newer map, its report and its status untouched, and both the main
                // window (the status) and the report window (the newer report) are
                // captured at that moment. The newer document is clean, so no prompt may
                // appear; if one does, the capture fails.
                var staleHandle = window.PlanPackageReloadForCapture()
                    ?? throw new InvalidOperationException(
                        "No reload intent could be planned on the retained overlap document.");
                var newerDialog = window.CreateImportDialog();
                Task? newerDrive = null;
                newerDialog.Opened += (_, _) =>
                    newerDrive = DriveAcceptAsync(newerDialog, tag: "-newer", captureProgress: false);
                newerDialog.ApplyOptions(manifestPath, "WbNewer", texturesPath, null);
                await newerDialog.ShowDialog(window);
                await newerDrive!;

                var newerPromptSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                WatchForPrompt(desktop, newerPromptSeen, "Cancel", "outcome-newer/prompt.png");
                await window.ApplyAcceptedImportAsync(newerDialog);
                if (newerPromptSeen.Task.IsCompleted)
                {
                    await newerPromptSeen.Task;
                    throw new InvalidOperationException(
                        "A prompt appeared for the clean newer import; the capture expected it to apply without one.");
                }

                var newerMap = window.ViewModel.CurrentMap;
                var newerReport = window.ViewModel.ImportReport
                    ?? throw new InvalidOperationException("The newer import's report did not bind.");
                var statusBefore = window.ViewModel.StatusMessage;

                var staleOutcome = window.ReloadPlannedPackageForCapture(staleHandle);
                if (staleOutcome != GeospatialImportReloadOutcome.Stale)
                {
                    throw new InvalidOperationException($"The stale reload ended in {staleOutcome}.");
                }

                if (!ReferenceEquals(newerMap, window.ViewModel.CurrentMap)
                    || !ReferenceEquals(newerReport, window.ViewModel.ImportReport)
                    || window.ViewModel.StatusMessage != statusBefore)
                {
                    throw new InvalidOperationException(
                        "The stale reload disturbed the newer map, report, or status.");
                }

                await WaitForFramesAsync(window.ViewportRenderer, 3);
                window.ShowImportReportForCapture();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await CaptureAsync(window, "report-reload-stale/main.png");
                await CaptureAsync(window.ReportWindowForCapture!, "report-reload-stale/report.png");
                WriteState(
                    outputDirectory,
                    "report-reload-stale",
                    $"Outcome: {staleOutcome}",
                    "PlannedFor: WbOverlap (retained report)",
                    $"StatusBefore: {statusBefore}",
                    $"StatusAfter: {window.ViewModel.StatusMessage}",
                    $"CurrentMapKept: {ReferenceEquals(newerMap, window.ViewModel.CurrentMap)}",
                    $"ReportKept: {ReferenceEquals(newerReport, window.ViewModel.ImportReport)}",
                    $"Heading: {RequireHeadingText(window)}");
                window.CloseImportReportForCapture();

                window.LoadPackageForCapture(overlapPackageDirectory);
                await WaitForFramesAsync(window.ViewportRenderer, 3);
                window.ShowImportReportForCapture();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await CaptureAsync(window.ReportWindowForCapture!, "report-reopened-same-path/window.png");
                WriteState(
                    outputDirectory,
                    "report-reopened-same-path",
                    $"Status: {window.ViewModel.StatusMessage}",
                    $"ActiveMap: {DescribeActiveMap(window.ViewModel.CurrentMap)}",
                    $"ReportBound: {window.ViewModel.ImportReport is not null}",
                    $"EmptyState: {RequireEmptyStateText(window)}");

                window.LoadPackageForCapture(unrelatedPackageDirectory);
                await WaitForFramesAsync(window.ViewportRenderer, 3);
                window.ShowImportReportForCapture();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
                await CaptureAsync(window.ReportWindowForCapture!, "report-reopened-unrelated/window.png");
                WriteState(
                    outputDirectory,
                    "report-reopened-unrelated",
                    $"Status: {window.ViewModel.StatusMessage}",
                    $"ActiveMap: {DescribeActiveMap(window.ViewModel.CurrentMap)}",
                    $"ReportBound: {window.ViewModel.ImportReport is not null}",
                    $"EmptyState: {RequireEmptyStateText(window)}");
                window.CloseImportReportForCapture();
            }

            // g. Manifest of every produced file, then a clean shutdown.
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

    private static async Task DriveAcceptAsync(GeospatialImportWindow dialog, string tag, bool captureProgress = true)
    {
        try
        {
            var stageIndex = 0;
            if (captureProgress)
            {
                dialog.ProgressReported += progress =>
                {
                    if (progress.Kind != GeospatialImportProgressKind.StageStarted || progress.Stage is not { } stage)
                    {
                        return;
                    }

                    var index = ++stageIndex;
                    _ = Dispatcher.UIThread.InvokeAsync(
                        async () => await CaptureAsync(dialog, $"progress{tag}/stage_{index}_{stage}.png"),
                        DispatcherPriority.Background);
                };
            }

            ClickButton(dialog, "Import");
            await AwaitPreviewAsync(dialog, tag);
            await dialog.PreviewRendered;
            await CaptureAsync(dialog, $"preview{tag}/dialog.png");
            ClickButton(dialog, "Accept");
        }
        catch (Exception)
        {
            TryClose(dialog);
            throw;
        }
    }

    private static async Task DriveDiscardAsync(GeospatialImportWindow dialog)
    {
        try
        {
            ClickButton(dialog, "Import");
            await AwaitPreviewAsync(dialog, tag: string.Empty);
            await dialog.PreviewRendered;
            ClickButton(dialog, "Discard");
        }
        catch (Exception)
        {
            TryClose(dialog);
            throw;
        }
    }

    private static async Task DriveCancelAsync(GeospatialImportWindow dialog)
    {
        try
        {
            var cancelRequested = false;
            dialog.ProgressReported += progress =>
            {
                if (cancelRequested
                    || progress.Kind != GeospatialImportProgressKind.StageStarted
                    || progress.Stage != GeospatialImportProgressStage.GenerateChunks)
                {
                    return;
                }

                cancelRequested = true;
                _ = Dispatcher.UIThread.InvokeAsync(
                    async () =>
                    {
                        await CaptureAsync(dialog, "cancel-progress/dialog.png");
                        ClickButton(dialog, "Cancel");
                    },
                    DispatcherPriority.Background);
            };

            ClickButton(dialog, "Import");
            var outcome = await AwaitOutcomeAsync(dialog);
            await CaptureAsync(dialog, "cancelled/dialog.png");
            ClickButton(dialog, "Close");
            if (outcome != GeospatialImportSessionState.Cancelled)
            {
                throw new InvalidOperationException($"The cancel scenario ended in the {outcome} state.");
            }
        }
        catch (Exception)
        {
            TryClose(dialog);
            throw;
        }
    }

    private static async Task DriveErrorAsync(GeospatialImportWindow dialog)
    {
        try
        {
            ClickButton(dialog, "Import");
            var outcome = await AwaitOutcomeAsync(dialog);
            await CaptureAsync(dialog, "error/dialog.png");
            ClickButton(dialog, "Close");
            if (outcome != GeospatialImportSessionState.Failed)
            {
                throw new InvalidOperationException($"The error scenario ended in the {outcome} state.");
            }
        }
        catch (Exception)
        {
            TryClose(dialog);
            throw;
        }
    }

    /// <summary>
    /// Waits for the preview panel, capturing the outcome panel instead when the run
    /// failed or was cancelled, so an unexpected outcome is documented and fails the
    /// capture rather than awaiting a preview that never comes.
    /// </summary>
    private static async Task AwaitPreviewAsync(GeospatialImportWindow dialog, string tag)
    {
        var preview = dialog.PreviewShown;
        var shown = await Task.WhenAny(preview, dialog.OutcomeShown);
        if (shown != preview)
        {
            await CaptureAsync(dialog, $"outcome{tag}/dialog.png");
            throw new InvalidOperationException(
                $"The import run reached the {await ReadOutcomeStateAsync(dialog)} outcome instead of the preview; captured frames/outcome{tag}/dialog.png.");
        }
    }

    /// <summary>Waits for the cancelled or failed outcome panel, failing on a preview.</summary>
    private static async Task<GeospatialImportSessionState> AwaitOutcomeAsync(GeospatialImportWindow dialog)
    {
        var outcome = dialog.OutcomeShown;
        var shown = await Task.WhenAny(outcome, dialog.PreviewShown);
        if (shown != outcome)
        {
            await CaptureAsync(dialog, "outcome-unexpected/preview.png");
            throw new InvalidOperationException(
                "The import run reached the preview instead of the failed or cancelled outcome; captured frames/outcome-unexpected/preview.png.");
        }

        return await ReadOutcomeStateAsync(dialog);
    }

    private static async Task<GeospatialImportSessionState> ReadOutcomeStateAsync(GeospatialImportWindow dialog)
    {
        return ((Task<GeospatialImportSessionState>)dialog.OutcomeShown).Status == TaskStatus.RanToCompletion
            ? await (Task<GeospatialImportSessionState>)dialog.OutcomeShown
            : GeospatialImportSessionState.Idle;
    }

    /// <summary>
    /// Watches for the modal unsaved-changes prompt and answers it with the given button;
    /// the prompt frame lands in its own file so scenarios never overwrite each other.
    /// </summary>
    private static void WatchForPrompt(
        IClassicDesktopStyleApplicationLifetime desktop,
        TaskCompletionSource completion,
        string button,
        string capturePath)
    {
        var promptTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        promptTimer.Tick += (_, _) =>
        {
            if (desktop.Windows.FirstOrDefault(candidate => candidate.Title == "Unsaved Changes") is not { } prompt)
            {
                return;
            }

            promptTimer.Stop();
            _ = CapturePromptAsync(prompt, completion, button, capturePath);
        };
        promptTimer.Start();
    }

    private static async Task CapturePromptAsync(
        Window prompt,
        TaskCompletionSource completion,
        string button,
        string capturePath)
    {
        try
        {
            await CaptureAsync(prompt, capturePath);
            ClickButton(prompt, button);
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            TryClose(prompt);
            completion.TrySetException(exception);
        }
    }

    private static async Task CaptureAsync(Visual visual, string relativePath)
    {
        var path = Path.Combine(RequestedOutputDirectory!, "frames", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Settled layout passes, mirroring the ReplaySketch screenshot mode, plus a forced
        // re-arrange: under Xvfb the resize re-layout rides on the render loop, which does
        // not run, so the main window would otherwise keep its initial small-size arrange.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        if (visual is Layoutable layoutable)
        {
            layoutable.InvalidateMeasure();
            layoutable.InvalidateArrange();
            layoutable.UpdateLayout();
        }

        var pixelSize = new PixelSize(
            Math.Max((int)visual.Bounds.Width, 1),
            Math.Max((int)visual.Bounds.Height, 1));
        using var bitmap = new RenderTargetBitmap(pixelSize);
        bitmap.Render(visual);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
        Produced.Add($"{RelativePath(path)} {pixelSize.Width}x{pixelSize.Height}");
    }

    private static Task WaitForFramesAsync(GameViewportRenderer renderer, int frames)
    {
        return FramesCoreWaitAsync(
            renderer,
            frames,
            () => CaptureRenderWidth,
            () => CaptureRenderHeight);
    }

    /// <summary>
    /// Renders exactly the given number of frames, one per timer tick. Unlike the frame
    /// wait, this runs even when the version counter already passed its target, so a
    /// render after a camera move is guaranteed.
    /// </summary>
    private static Task RenderFramesAsync(GameViewportRenderer renderer, int frames)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = frames;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (renderer.IsInitialized)
            {
                renderer.RenderFrame();
            }

            remaining--;
            if (remaining <= 0)
            {
                timer.Stop();
                completion.TrySetResult();
            }
        };
        timer.Start();
        return completion.Task;
    }

    /// <summary>
    /// Shared frame wait. Normal flow leaves initialization and rendering to the attached
    /// control's animation loop, but that loop does not run under Xvfb, so the wait
    /// initializes the renderer on its first tick and drives
    /// <see cref="GameViewportRenderer.RenderFrame"/> afterwards; the version check stays
    /// the completion condition either way. After a grace period at a frozen version (the
    /// renderer counts frames only while a map is admitted for the 3D preview, and unsaved
    /// imports are refused today) the wait gives up instead of hanging the capture.
    /// DispatcherTimer only, no Task.Delay.
    /// </summary>
    private static Task FramesCoreWaitAsync(
        GameViewportRenderer renderer,
        int frames,
        Func<uint> width,
        Func<uint> height)
    {
        const int graceTicks = 500; // ~8 s at 16 ms after initialization.
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ticks = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            if (!renderer.IsInitialized)
            {
                renderer.Initialize(width(), height());
                return;
            }

            if (renderer.FrameVersion < frames)
            {
                renderer.RenderFrame();
            }

            if (renderer.FrameVersion >= frames)
            {
                timer.Stop();
                completion.TrySetResult();
                return;
            }

            ticks++;
            if (ticks >= graceTicks)
            {
                timer.Stop();
                completion.TrySetResult();
            }
        };
        timer.Start();
        return completion.Task;
    }

    private static void DumpMenu(Window window, string path)
    {
        var lines = new List<string>();
        AppendMenu(NativeMenu.GetMenu(window), depth: 0, lines);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
        Produced.Add($"{RelativePath(path)} {new FileInfo(path).Length} bytes");
    }

    private static void AppendMenu(NativeMenu? menu, int depth, List<string> lines)
    {
        if (menu is null)
        {
            return;
        }

        foreach (var item in menu.Items)
        {
            var indent = new string(' ', depth * 2);
            if (item is NativeMenuItemSeparator)
            {
                lines.Add($"{indent}---");
                continue;
            }

            if (item is NativeMenuItem menuItem)
            {
                if (menuItem.Header is { } header)
                {
                    lines.Add(indent + header);
                }

                AppendMenu(menuItem.Menu, depth + 1, lines);
            }
        }
    }

    private static Button? FindButton(Visual root, string content)
    {
        return root.GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(button => button.IsEffectivelyVisible && Equals(button.Content, content));
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void ClickButton(Visual root, string content)
    {
        Click(FindButton(root, content)
            ?? throw new InvalidOperationException($"No visible '{content}' button found."));
    }

    private static void TryClose(Window dialog)
    {
        try
        {
            dialog.Close();
        }
        catch
        {
            // Already closed; the fault surfaces through the caller either way.
        }
    }

    private static void WriteState(string outputDirectory, string scenario, params string[] lines)
    {
        var path = Path.Combine(outputDirectory, scenario, "state.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
        Produced.Add($"{RelativePath(path)} {new FileInfo(path).Length} bytes");
    }

    /// <summary>Appends assertion lines to an existing scenario state file.</summary>
    private static void AppendState(string outputDirectory, string scenario, params string[] lines)
    {
        var path = Path.Combine(outputDirectory, scenario, "state.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllLines(path, lines);
        Produced.Add($"{RelativePath(path)} {new FileInfo(path).Length} bytes");
    }

    private static string DescribeActiveMap(EditorMap? map)
    {
        return map is null
            ? "none"
            : map.PackageContext?.Identity?.Name ?? map.FilePath ?? "unnamed";
    }

    /// <summary>The report window's empty-state hint; fails the capture when absent.</summary>
    private static string RequireEmptyStateText(MainWindow window)
    {
        return window.ReportWindowForCapture!
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text)
            .FirstOrDefault(text => text is not null && text.Contains("No import report for this map"))
            ?? throw new InvalidOperationException("The report window did not show the empty state.");
    }

    /// <summary>The report window's heading; fails the capture when absent.</summary>
    private static string RequireHeadingText(MainWindow window)
    {
        return window.ReportWindowForCapture!
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text)
            .FirstOrDefault(text => text is not null && text.StartsWith("Import Report:", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The report window did not show a report heading.");
    }

    /// <summary>Fails the capture when the retained report does not carry the historical note.</summary>
    private static void RequireHistoricalNote(MainWindow window)
    {
        _ = window.ReportWindowForCapture!
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text)
            .FirstOrDefault(text => text is not null && text.Contains("not the current contents of the package on disk"))
            ?? throw new InvalidOperationException("The retained report window did not show the historical note.");
    }

    /// <summary>The window's row format: the stage token is omitted when it names the source.</summary>
    private static string DescribeEntryLine(GeospatialImportReportEntry entry)
    {
        var stage = entry.Stage.ToString() == entry.Source.ToString()
            ? string.Empty
            : $" | {entry.Stage}";
        var text = $"{entry.Severity} | {entry.Source}{stage} | {entry.Code}: {entry.Message}";
        return entry.StableIds.Count > 0 ? $"{text} (features {string.Join(", ", entry.StableIds)})" : text;
    }

    private static string Sha256Of(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    /// <summary>
    /// Saves the renderer's current frame (the texture the viewport presents) as PNG
    /// evidence; fails the capture when no frame exists.
    /// </summary>
    private static void CaptureFrameToFile(GameViewportRenderer renderer, string relativePath)
    {
        var path = Path.Combine(RequestedOutputDirectory!, "frames", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (renderer.FrameTexture is not { } frame || renderer.GraphicsDevice is not { } device)
        {
            throw new InvalidOperationException($"No rendered frame is available for {relativePath}.");
        }

        FrameCapturer.CaptureToPng(device, frame, path);
        Produced.Add($"{RelativePath(path)} {new FileInfo(path).Length} bytes");
    }

    /// <summary>report/state.txt: the bound report's identity, counts, and first entries.</summary>
    private static void WriteReportState(string outputDirectory, GeospatialImportReport? report)
    {
        var lines = new List<string>
        {
            $"MapName: {report?.MapName ?? "none"}",
            $"ErrorCount: {report?.ErrorCount ?? 0}",
            $"WarningCount: {report?.WarningCount ?? 0}",
            $"Entries: {report?.Entries.Count ?? 0}",
            $"Limitations: {report?.Limitations.Count ?? 0}",
        };

        if (report is not null)
        {
            var index = 1;
            foreach (var entry in report.Entries.Take(3))
            {
                lines.Add($"Entry {index}: {DescribeEntryLine(entry)}");
                index++;
            }
        }

        WriteState(outputDirectory, "report", [.. lines]);
    }

    private static string ReferenceState(string label, object? reference)
    {
        return reference is null
            ? $"{label}: null"
            : $"{label}: {reference.GetType().Name}#{RuntimeHelpers.GetHashCode(reference):x8}";
    }

    private static string RelativePath(string path)
    {
        return Path.GetRelativePath(RequestedOutputDirectory!, path);
    }
}
