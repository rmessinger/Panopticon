using System.Text.RegularExpressions;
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
/// directories are removed on success and on failure. The method never takes or mutates a
/// live EditorMap and is not cancellable by design.
/// </summary>
public static class WorldBuilderGeospatialImporter
{
    /// <summary>What survives the import and how conflicting edits are handled on save.</summary>
    public const string RetentionNotice = "Generated-only package content (chunk materials, masks, imagery; geospatial transform, nodata policy, palette; vectors; buildings) is retained with the document and written back by Save As Package; edits that would make retained layers stale fail the save with typed diagnostics, and Save As legacy .map is refused for imported generated maps.";

    private static readonly Regex ConverterCodePrefix = new("^([A-Za-z][A-Za-z0-9-]*): ", RegexOptions.Compiled);

    public static WorldBuilderGeospatialImportResult Run(WorldBuilderGeospatialImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var tempRoot = Path.Combine(Path.GetTempPath(), "panopticon-worldbuilder-import-" + Guid.NewGuid().ToString("N"));

        return Run(options, tempRoot, EditorMap.OpenPackageAsUnsaved);
    }

    /// <summary>
    /// Runs the pipeline against an explicit temporary root and package opener; test seams
    /// for the process-wide defaults. The result is constructed exactly once after the
    /// finally block removed the temporary directories, so cleanup diagnostics are included.
    /// </summary>
    internal static WorldBuilderGeospatialImportResult Run(WorldBuilderGeospatialImportOptions options, string tempRoot, Func<string, EditorMap> packageOpener)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(packageOpener);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.ManifestPath);

        var payloadDirectory = Path.Combine(tempRoot, "payload");
        var packageDirectory = Path.Combine(tempRoot, "package");
        Directory.CreateDirectory(tempRoot);

        var blockingDiagnostics = new List<GeospatialImportDiagnostic>();
        var importDiagnostics = new List<GeoDiagnostic>();
        var packageOpenDiagnostics = new List<MapInterchangeDiagnostic>();
        var limitations = new List<string>();
        EditorMap? document = null;
        GeneratedMapPayloadReport? report = null;

        try
        {
            var import = GeospatialImporter.Run(options.ManifestPath, payloadDirectory);

            importDiagnostics.AddRange(import.Diagnostics);
            report = import.Report;

            if (!import.Success)
            {
                AddImportFailure(import, options.ManifestPath, blockingDiagnostics);
            }
            else
            {
                var bag = new GeoDiagnosticBag();
                var reader = GeneratedMapPayloadReader.Open(import.PayloadPath!, bag);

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
                            reader, mapName, packageDirectory, options.TextureMap, options.SkirmishSlots);

                        if (!conversion.Success || conversion.PackageRoot is null)
                        {
                            foreach (var text in conversion.Diagnostics)
                            {
                                blockingDiagnostics.Add(ParseConverterDiagnostic(text));
                            }
                        }
                        else
                        {
                            limitations.AddRange(conversion.Limitations);
                            limitations.Add(RetentionNotice);

                            try
                            {
                                document = packageOpener(conversion.PackageRoot);
                            }
                            catch (MapImportException ex)
                            {
                                AddPackageOpenFailure(ex, conversion.PackageRoot, packageOpenDiagnostics, blockingDiagnostics);
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            TryDeleteTempRoot(tempRoot, blockingDiagnostics);
        }

        return document is null
            ? WorldBuilderGeospatialImportResult.Failed(blockingDiagnostics, importDiagnostics, packageOpenDiagnostics)
            : WorldBuilderGeospatialImportResult.Succeeded(document, importDiagnostics, limitations, report, blockingDiagnostics);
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

    /// <summary>Converter diagnostics are plain texts; the leading code prefix is recovered when present.</summary>
    private static GeospatialImportDiagnostic ParseConverterDiagnostic(string text)
    {
        var match = ConverterCodePrefix.Match(text);

        if (match.Success)
        {
            return new GeospatialImportDiagnostic(
                GeospatialImportStage.Conversion, match.Groups[1].Value, text[match.Length..]);
        }

        return new GeospatialImportDiagnostic(
            GeospatialImportStage.Conversion, GeospatialImportDiagnosticCodes.ConversionFailed, text);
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
}
