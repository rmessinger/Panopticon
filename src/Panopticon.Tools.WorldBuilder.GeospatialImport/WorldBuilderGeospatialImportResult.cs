using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Outcome of one WorldBuilder geospatial import run. On success the document is a dirty,
/// unsaved package EditorMap and Limitations is non-empty; on failure Document is null,
/// Limitations is empty, and Diagnostics holds at least one blocking stage diagnostic.
/// The temporary directories were removed iff TempDirectoriesRemoved is true.
/// </summary>
public sealed record WorldBuilderGeospatialImportResult
{
    private WorldBuilderGeospatialImportResult(
        bool success,
        EditorMap? document,
        IReadOnlyList<GeospatialImportDiagnostic> diagnostics,
        IReadOnlyList<GeoDiagnostic> importDiagnostics,
        IReadOnlyList<MapInterchangeDiagnostic> packageOpenDiagnostics,
        IReadOnlyList<string> limitations,
        GeneratedMapPayloadReport? report)
    {
        Success = success;
        Document = document;
        Diagnostics = diagnostics.ToArray();
        ImportDiagnostics = importDiagnostics.ToArray();
        PackageOpenDiagnostics = packageOpenDiagnostics.ToArray();
        Limitations = limitations.ToArray();
        Report = report;
    }

    /// <summary>Whether the import produced an unsaved package document.</summary>
    public bool Success { get; }

    /// <summary>The dirty, unsaved package EditorMap; null on failure.</summary>
    public EditorMap? Document { get; }

    /// <summary>Blocking stage diagnostics in pipeline order, followed by cleanup diagnostics.</summary>
    public IReadOnlyList<GeospatialImportDiagnostic> Diagnostics { get; }

    /// <summary>Every importer and payload-reader diagnostic, any severity.</summary>
    public IReadOnlyList<GeoDiagnostic> ImportDiagnostics { get; }

    /// <summary>Typed diagnostics carried by the package-open failure; empty on success.</summary>
    public IReadOnlyList<MapInterchangeDiagnostic> PackageOpenDiagnostics { get; }

    /// <summary>Converter limitations plus the WorldBuilder retention limitation; empty on failure.</summary>
    public IReadOnlyList<string> Limitations { get; }

    /// <summary>Whether the temporary directories were removed: true when no diagnostic has Stage Cleanup.</summary>
    public bool TempDirectoriesRemoved => !Diagnostics.Any(d => d.Stage == GeospatialImportStage.Cleanup);

    /// <summary>The import report snapshot; null on failure or when the importer built none.</summary>
    public GeneratedMapPayloadReport? Report { get; }

    /// <summary>
    /// Builds the success outcome; the cleanup diagnostics are the only permitted entries,
    /// so the temporary directories were removed iff the list carries none.
    /// </summary>
    public static WorldBuilderGeospatialImportResult Succeeded(
        EditorMap document,
        IReadOnlyList<GeoDiagnostic> importDiagnostics,
        IReadOnlyList<string> limitations,
        GeneratedMapPayloadReport? report,
        IReadOnlyList<GeospatialImportDiagnostic> cleanupDiagnostics)
    {
        ArgumentNullException.ThrowIfNull(document);

        return new WorldBuilderGeospatialImportResult(
            true, document, cleanupDiagnostics, importDiagnostics, [], limitations, report);
    }

    /// <summary>
    /// Builds the failure outcome; at least one blocking diagnostic is required and the
    /// document is null, so nothing is held from the removed temporary directories.
    /// </summary>
    public static WorldBuilderGeospatialImportResult Failed(
        IReadOnlyList<GeospatialImportDiagnostic> diagnostics,
        IReadOnlyList<GeoDiagnostic> importDiagnostics,
        IReadOnlyList<MapInterchangeDiagnostic> packageOpenDiagnostics)
    {
        if (diagnostics.Count == 0)
        {
            throw new ArgumentException("A failed result requires at least one diagnostic.", nameof(diagnostics));
        }

        return new WorldBuilderGeospatialImportResult(
            false, null, diagnostics, importDiagnostics, packageOpenDiagnostics, [], null);
    }
}
