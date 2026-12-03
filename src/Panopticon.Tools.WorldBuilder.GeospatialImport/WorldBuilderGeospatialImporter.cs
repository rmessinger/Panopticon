using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Bridge from a local geospatial import manifest to a dirty unsaved package EditorMap.
/// Each run imports the manifest into a temporary payload directory, converts the payload
/// into a temporary H3 package directory, and opens that package; both temporary
/// directories are removed on success, on failure, and on cancellation. The method takes
/// no EditorMap and observes the cancellation token at stage starts, on both sides of the
/// conversion and the package open, and inside the importer and converter chunk loops, so
/// cancellation is cooperative; a cancelled run yields a cancelled result with no document
/// and the temporary root removed unless removal itself failed.
/// </summary>
public static class WorldBuilderGeospatialImporter
{
    /// <summary>What survives the import and how conflicting edits are handled on save.</summary>
    public const string RetentionNotice = "Generated-only package content (chunk materials, masks, imagery; geospatial transform, nodata policy, palette; vectors; buildings) is retained with the document and written back by Save As Package; edits that would make retained layers stale fail the save with typed diagnostics, and Save As legacy .map is refused for imported generated maps.";

    /// <summary>Runs the pipeline in a fresh temporary root; the token and progress are optional.</summary>
    public static WorldBuilderGeospatialImportResult Run(WorldBuilderGeospatialImportOptions options, CancellationToken cancellationToken = default, IProgress<GeospatialImportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        var tempRoot = Path.Combine(Path.GetTempPath(), "panopticon-worldbuilder-import-" + Guid.NewGuid().ToString("N"));

        return Run(options, tempRoot, EditorMap.OpenPackageAsUnsaved, DefaultPayloadOpener, cancellationToken, progress);
    }

    /// <summary>
    /// Runs the pipeline against an explicit temporary root and package opener; test seams
    /// for the process-wide defaults. The result is constructed exactly once after the
    /// finally block removed the temporary directories, so cleanup diagnostics are included.
    /// </summary>
    internal static WorldBuilderGeospatialImportResult Run(WorldBuilderGeospatialImportOptions options, string tempRoot, Func<string, EditorMap> packageOpener)
    {
        return Run(options, tempRoot, packageOpener, DefaultPayloadOpener, CancellationToken.None, null);
    }

    /// <summary>
    /// Runs the pipeline with the test seams plus cancellation and progress. The token is
    /// observed before the temporary root is created, at every stage start, on both sides
    /// of the conversion and the package open, and through the importer's own checks, so a
    /// cancellation is attributable to the stage where it was seen. The result is
    /// constructed exactly once after the finally block removed the temporary directories,
    /// so cleanup diagnostics are included.
    /// </summary>
    internal static WorldBuilderGeospatialImportResult Run(
        WorldBuilderGeospatialImportOptions options,
        string tempRoot,
        Func<string, EditorMap> packageOpener,
        Func<string, GeoDiagnosticBag, CancellationToken, IGeneratedMapPayloadReader?> payloadOpener,
        CancellationToken cancellationToken,
        IProgress<GeospatialImportProgress>? progress)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(packageOpener);
        ArgumentNullException.ThrowIfNull(payloadOpener);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ManifestPath);

        var payloadDirectory = Path.Combine(tempRoot, "payload");
        var packageDirectory = Path.Combine(tempRoot, "package");

        var blockingDiagnostics = new List<GeospatialImportDiagnostic>();
        var conversionDiagnostics = new List<GeospatialImportDiagnostic>();
        var importDiagnostics = new List<GeoDiagnostic>();
        var packageOpenDiagnostics = new List<MapInterchangeDiagnostic>();
        var cleanupDiagnostics = new List<GeospatialImportDiagnostic>();
        var limitations = new List<string>();
        EditorMap? document = null;
        GeneratedMapPayloadReport? report = null;
        GeospatialImportProgressStage? cancelledAt = null;

        if (cancellationToken.IsCancellationRequested)
        {
            // Nothing was created, so the terminal notification reports a clean cancellation.
            return Finish(
                progress,
                cleanupDiagnostics,
                WorldBuilderGeospatialImportResult.CreateCancelled(
                    null, options.ManifestPath, importDiagnostics, packageOpenDiagnostics, cleanupDiagnostics));
        }

        Directory.CreateDirectory(tempRoot);

        var stageProgress = new StageProgress(progress);

        try
        {
            var import = GeospatialImporter.Run(
                options.ManifestPath, payloadDirectory, new GeoImportOptions(), cancellationToken, stageProgress);

            importDiagnostics.AddRange(import.Diagnostics);
            report = import.Report;

            if (!import.Success)
            {
                AddImportFailure(import, options.ManifestPath, blockingDiagnostics);
            }
            else
            {
                stageProgress.Begin(GeospatialImportProgressStage.Convert);
                cancellationToken.ThrowIfCancellationRequested();

                var bag = new GeoDiagnosticBag();
                var reader = payloadOpener(import.PayloadPath!, bag, cancellationToken);

                importDiagnostics.AddRange(bag.Items);

                if (reader is null)
                {
                    AddPayloadOpenFailure(bag, import.PayloadPath!, blockingDiagnostics);
                }
                else
                {
                    using (reader)
                    {
                        var mapName = string.IsNullOrWhiteSpace(options.MapName)
                            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(import.PayloadPath!)))
                            : options.MapName;
                        var conversion = GeneratedMapPackageConverter.Convert(
                            reader, mapName, packageDirectory, options.TextureMap, options.SkirmishSlots, null, cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();

                        if (!conversion.Success || conversion.PackageRoot is null)
                        {
                            blockingDiagnostics.AddRange(ConverterDiagnosticsOf(conversion));
                        }
                        else
                        {
                            limitations.AddRange(conversion.Limitations);
                            limitations.Add(RetentionNotice);

                            conversionDiagnostics.AddRange(ConverterDiagnosticsOf(conversion));

                            stageProgress.Begin(GeospatialImportProgressStage.OpenPackage);
                            cancellationToken.ThrowIfCancellationRequested();

                            try
                            {
                                document = packageOpener(conversion.PackageRoot);
                            }
                            catch (MapImportException ex)
                            {
                                AddPackageOpenFailure(ex, conversion.PackageRoot, packageOpenDiagnostics, blockingDiagnostics);
                            }

                            // A document produced by a cancelled run is discarded below.
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelledAt = stageProgress.Current;
        }
        finally
        {
            TryDeleteTempRoot(tempRoot, cleanupDiagnostics);
        }

        if (blockingDiagnostics.Count == 0)
        {
            // The commit boundary: this check and the terminal notification decide the
            // outcome; a cancellation observed after it is late and cannot change the result.
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancelledAt ??= stageProgress.Current;
                document = null;
            }
        }

        var result = cancelledAt is not null
            ? WorldBuilderGeospatialImportResult.CreateCancelled(
                cancelledAt, options.ManifestPath, importDiagnostics, packageOpenDiagnostics, cleanupDiagnostics)
            : document is null
                ? WorldBuilderGeospatialImportResult.Failed(
                    blockingDiagnostics.Concat(cleanupDiagnostics).ToArray(), importDiagnostics, packageOpenDiagnostics)
                : WorldBuilderGeospatialImportResult.Succeeded(document, importDiagnostics, limitations, report, conversionDiagnostics, cleanupDiagnostics);

        return Finish(progress, cleanupDiagnostics, result);
    }

    /// <summary>Opens the default payload reader; cancellation propagates from the reader.</summary>
    private static IGeneratedMapPayloadReader? DefaultPayloadOpener(string payloadPath, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        return GeneratedMapPayloadReader.Open(payloadPath, diagnostics, null, cancellationToken);
    }

    /// <summary>
    /// Posts the single terminal notification, only when cleanup removed every temporary
    /// path; surviving paths are reported through the cleanup diagnostics instead, so no
    /// clean completion or cancellation is claimed.
    /// </summary>
    private static WorldBuilderGeospatialImportResult Finish(
        IProgress<GeospatialImportProgress>? progress,
        IReadOnlyList<GeospatialImportDiagnostic> cleanupDiagnostics,
        WorldBuilderGeospatialImportResult result)
    {
        if (cleanupDiagnostics.Count == 0)
        {
            progress?.Report(new GeospatialImportProgress(
                result.Cancelled ? result.CancelledAt : null,
                result.Cancelled ? GeospatialImportProgressKind.Cancelled : GeospatialImportProgressKind.Completed));
        }

        return result;
    }

    /// <summary>
    /// Maps the importer's error diagnostics to blocking stage diagnostics; the Manifest
    /// stage stays distinct so callers can separate manifest problems from import problems.
    /// </summary>
    private static void AddImportFailure(GeoImportResult import, string manifestPath, List<GeospatialImportDiagnostic> blockingDiagnostics)
    {
        foreach (var diagnostic in import.Diagnostics)
        {
            if (diagnostic.Severity == GeoSeverity.Error)
            {
                blockingDiagnostics.Add(
                    new GeospatialImportDiagnostic(
                        diagnostic.Stage == GeoStage.Manifest ? GeospatialImportStage.Manifest : GeospatialImportStage.Import,
                        diagnostic.Code,
                        diagnostic.Message,
                        diagnostic.SourcePath));
            }
        }

        if (blockingDiagnostics.Count == 0)
        {
            blockingDiagnostics.Add(
                new GeospatialImportDiagnostic(
                    GeospatialImportStage.Import,
                    GeospatialImportDiagnosticCodes.ImportFailed,
                    "The import failed without an error diagnostic.",
                    manifestPath));
        }
    }

    /// <summary>Maps the payload reader's error diagnostics to blocking conversion diagnostics.</summary>
    private static void AddPayloadOpenFailure(GeoDiagnosticBag bag, string payloadPath, List<GeospatialImportDiagnostic> blockingDiagnostics)
    {
        foreach (var diagnostic in bag.Items)
        {
            if (diagnostic.Severity == GeoSeverity.Error)
            {
                blockingDiagnostics.Add(
                    new GeospatialImportDiagnostic(
                        GeospatialImportStage.Conversion,
                        diagnostic.Code,
                        diagnostic.Message,
                        diagnostic.SourcePath));
            }
        }

        if (blockingDiagnostics.Count == 0)
        {
            blockingDiagnostics.Add(
                new GeospatialImportDiagnostic(
                    GeospatialImportStage.Conversion,
                    GeospatialImportDiagnosticCodes.PayloadOpenFailed,
                    "The imported payload could not be opened.",
                    payloadPath));
        }
    }

    /// <summary>
    /// Converter notices are the structural source of the conversion diagnostics: each
    /// notice already carries its code, message, and source stable IDs without parsing
    /// text. When a converter result carries no notices or notices not index-aligned with
    /// its diagnostics, every diagnostic text maps whole to a ConversionFailed diagnostic.
    /// </summary>
    private static IReadOnlyList<GeospatialImportDiagnostic> ConverterDiagnosticsOf(GeneratedMapPackageResult conversion)
    {
        if (conversion.Notices.Count == conversion.Diagnostics.Count)
        {
            var notices = conversion.Notices;
            var diagnostics = new List<GeospatialImportDiagnostic>(notices.Count);

            foreach (var notice in notices)
            {
                diagnostics.Add(
                    new GeospatialImportDiagnostic(
                        GeospatialImportStage.Conversion,
                        notice.Code,
                        notice.Message,
                        null,
                        notice.SourceStableIds));
            }

            return diagnostics;
        }

        // Notices are the structural source; the text path is a defensive whole-text
        // fallback and never splits a code prefix out of the message.
        var parsed = new List<GeospatialImportDiagnostic>(conversion.Diagnostics.Count);

        foreach (var text in conversion.Diagnostics)
        {
            parsed.Add(
                new GeospatialImportDiagnostic(
                    GeospatialImportStage.Conversion,
                    GeospatialImportDiagnosticCodes.ConversionFailed,
                    text,
                    null,
                    null));
        }

        return parsed;
    }

    /// <summary>Keeps the typed diagnostics on the result and mirrors them as blocking diagnostics; the fallback covers an exception without diagnostics.</summary>
    private static void AddPackageOpenFailure(
        MapImportException exception,
        string packageRoot,
        List<MapInterchangeDiagnostic> packageOpenDiagnostics,
        List<GeospatialImportDiagnostic> blockingDiagnostics)
    {
        packageOpenDiagnostics.AddRange(exception.Diagnostics);

        foreach (var diagnostic in exception.Diagnostics)
        {
            blockingDiagnostics.Add(
                new GeospatialImportDiagnostic(
                    GeospatialImportStage.PackageOpen,
                    diagnostic.Code,
                    diagnostic.Message,
                    packageRoot));
        }

        if (exception.Diagnostics.Count == 0)
        {
            blockingDiagnostics.Add(
                new GeospatialImportDiagnostic(
                    GeospatialImportStage.PackageOpen,
                    GeospatialImportDiagnosticCodes.PackageOpenFailed,
                    "The generated package could not be opened.",
                    packageRoot));
        }
    }

    /// <summary>
    /// Removes the temporary root on every path through the pipeline. A first full delete
    /// that fails with an expected IO error retries once per immediate entry before the
    /// root itself; each path that still exists afterwards is recorded as a cleanup
    /// diagnostic instead of masking the pipeline outcome.
    /// </summary>
    private static void TryDeleteTempRoot(string tempRoot, List<GeospatialImportDiagnostic> diagnostics)
    {
        if (!Directory.Exists(tempRoot))
        {
            return;
        }

        try
        {
            Directory.Delete(tempRoot, recursive: true);
            return;
        }
        catch (IOException ex)
        {
            RetryDelete(tempRoot, diagnostics, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            RetryDelete(tempRoot, diagnostics, ex.Message);
        }
    }

    private static void RetryDelete(string tempRoot, List<GeospatialImportDiagnostic> diagnostics, string failureMessage)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(tempRoot))
        {
            try
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, recursive: true);
                }
                else
                {
                    File.Delete(entry);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            if (Directory.Exists(entry) || File.Exists(entry))
            {
                RecordCleanupFailure(diagnostics, entry, failureMessage);
            }
        }

        try
        {
            Directory.Delete(tempRoot, recursive: false);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        if (Directory.Exists(tempRoot))
        {
            RecordCleanupFailure(diagnostics, tempRoot, failureMessage);
        }
    }

    private static void RecordCleanupFailure(List<GeospatialImportDiagnostic> diagnostics, string path, string message)
    {
        diagnostics.Add(
            new GeospatialImportDiagnostic(
                GeospatialImportStage.Cleanup,
                GeospatialImportDiagnosticCodes.CleanupFailed,
                $"Temporary directory '{path}' was not removed: {message}",
                path));
    }

    /// <summary>
    /// Records the current stage so a later cancellation is attributable to it, and posts
    /// each stage start to the consumer when one is attached; without a consumer the stage
    /// is still recorded.
    /// </summary>
    private sealed class StageProgress(IProgress<GeospatialImportProgress>? progress) : IProgress<GeoImportProgress>
    {
        /// <summary>The stage currently running; a cancellation observed now belongs to it.</summary>
        public GeospatialImportProgressStage? Current { get; private set; }

        public void Report(GeoImportProgress stage)
        {
            Begin(stage switch
            {
                GeoImportProgress.ReadSources => GeospatialImportProgressStage.ReadSources,
                GeoImportProgress.GenerateChunks => GeospatialImportProgressStage.GenerateChunks,
                GeoImportProgress.WritePayload => GeospatialImportProgressStage.WritePayload,
                _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Undefined importer stage."),
            });
        }

        /// <summary>Records and reports a stage start before its work begins.</summary>
        public void Begin(GeospatialImportProgressStage stage)
        {
            Current = stage;
            progress?.Report(new GeospatialImportProgress(stage, GeospatialImportProgressKind.StageStarted));
        }
    }
}
