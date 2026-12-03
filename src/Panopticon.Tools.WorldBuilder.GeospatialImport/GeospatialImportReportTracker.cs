using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Holds the typed report of the current import together with the document instance it
/// belongs to: a report follows the document instance produced by one successful import
/// attempt, cancelled, failed, stale, or mismatched attempts never attach, and setting a
/// different document clears the report. No events, no threading.
/// </summary>
public sealed class GeospatialImportReportTracker
{
    /// <summary>The report of the current document's import; null when no attempt is attached.</summary>
    public GeospatialImportReport? Current { get; private set; }

    /// <summary>The document instance the tracker accepts reports for; null when none is set.</summary>
    public EditorMap? Document { get; private set; }

    /// <summary>
    /// Attaches the result's report when the result is successful, carries exactly this
    /// document, and the document is the current one; a cancelled, failed, stale, or
    /// mismatched attempt never attaches and leaves Current untouched.
    /// </summary>
    public bool TryAttach(WorldBuilderGeospatialImportResult result, EditorMap document, out GeospatialImportReport? report)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(document);

        report = null;

        if (!result.Success
            || !ReferenceEquals(result.Document, document)
            || !ReferenceEquals(Document, document))
        {
            return false;
        }

        report = GeospatialImportReport.FromResult(result, document);
        Current = report;

        return true;
    }

    /// <summary>
    /// Tracks the active document: a different instance clears the report, setting the
    /// same instance again keeps it, so document edits and Save As Package do not lose it.
    /// </summary>
    public void SetDocument(EditorMap? document)
    {
        if (ReferenceEquals(Document, document))
        {
            return;
        }

        Document = document;
        Current = null;
    }

    /// <summary>Drops the tracked document and its report.</summary>
    public void Clear()
    {
        Document = null;
        Current = null;
    }
}
