using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Holds the typed report of the current import together with the document instance it
/// belongs to: reports follow the document imported in this session, cancelled, failed,
/// mismatched, and stale attempts never attach, and an ordinary set to a different
/// document clears the report. Only an explicit reload of the same saved package keeps
/// the report across the document swap: the reload intent is planned up front, validated
/// against the tracker generation, the current document, and the saved package path
/// before and after the load, and a stale reload never commits or clears newer state.
/// No events, no threading.
/// </summary>
public sealed class GeospatialImportReportTracker
{
    /// <summary>The report of the current document's import; null when no attempt is attached.</summary>
    public GeospatialImportReport? Current { get; private set; }

    /// <summary>The document instance the tracker accepts reports for; null when none is set.</summary>
    public EditorMap? Document { get; private set; }

    /// <summary>Increments on every state change: an ordinary set commit, an attach, a reload commit, a clear.</summary>
    public int Generation { get; private set; }

    /// <summary>True after a retained reload commit; false after any other state change.</summary>
    public bool RetainedAcrossReload { get; private set; }

    /// <summary>
    /// Attaches the result's report when the result is successful, carries exactly this
    /// document, and the document is the current one; a cancelled, failed, stale, or
    /// mismatched attempt never attaches and leaves Current untouched. An attach is a new
    /// state: it ends any retained-reload flag and bumps the generation.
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
        RetainedAcrossReload = false;
        Generation++;

        return true;
    }

    /// <summary>
    /// Captures an explicit reload intent for the current document before any prompt or
    /// load; null when no document is tracked. SavedPackagePath is the canonical package
    /// directory, or null when the current document is not a saved package, in which case
    /// the handle can never commit.
    /// </summary>
    public GeospatialImportReloadHandle? PlanPackageReload()
    {
        if (Document is not { } document)
        {
            return null;
        }

        var savedPackagePath = document.IsPackage && document.FilePath is not null
            ? Path.GetFullPath(document.FilePath)
            : null;

        return new GeospatialImportReloadHandle(document, savedPackagePath, Generation, Current is not null);
    }

    /// <summary>
    /// Whether the handle is still valid: the tracker generation is unchanged, the handle
    /// names the current document, and the current document is still the saved package at
    /// the handle's canonical path (a prompt-time save to another path invalidates it).
    /// </summary>
    public bool IsReloadCurrent(GeospatialImportReloadHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        return handle.Generation == Generation
            && ReferenceEquals(handle.ExpectedDocument, Document)
            && handle.SavedPackagePath is not null
            && Document is not null
            && Document.IsPackage
            && Document.FilePath is not null
            && Path.GetFullPath(Document.FilePath) == handle.SavedPackagePath;
    }

    /// <summary>
    /// Commits an explicit reload: the reloaded document becomes current and the report is
    /// kept, so the report of the accepted import survives the swap. The commit is refused
    /// without any change when the handle is stale, the candidate is the same instance, is
    /// not a package, or lives at another path than the handle names; a handle for a
    /// document that was not a saved package reports NotAPackage.
    /// </summary>
    public GeospatialImportReloadOutcome CommitReload(GeospatialImportReloadHandle handle, EditorMap reloaded)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(reloaded);

        if (handle.SavedPackagePath is null)
        {
            return GeospatialImportReloadOutcome.NotAPackage;
        }

        if (!IsReloadCurrent(handle)
            || ReferenceEquals(reloaded, Document)
            || !reloaded.IsPackage
            || reloaded.FilePath is null
            || Path.GetFullPath(reloaded.FilePath) != handle.SavedPackagePath)
        {
            return GeospatialImportReloadOutcome.Stale;
        }

        Document = reloaded;
        RetainedAcrossReload = Current is not null;
        Generation++;

        return Current is not null
            ? GeospatialImportReloadOutcome.ReloadedWithReport
            : GeospatialImportReloadOutcome.Reloaded;
    }

    /// <summary>
    /// Tracks the active document: a different instance clears the report, setting the
    /// same instance again keeps it, so document edits and Save As Package do not lose it.
    /// Every ordinary document change ends a retained-reload flag.
    /// </summary>
    public void SetDocument(EditorMap? document)
    {
        if (ReferenceEquals(Document, document))
        {
            return;
        }

        Document = document;
        Current = null;
        RetainedAcrossReload = false;
        Generation++;
    }

    /// <summary>
    /// Commits an explicit reload through the set path; throws instead of falling back to
    /// an ordinary set when the handle is stale, so an invalid explicit handle never
    /// silently clears a report. The commit is the CommitReload commit: the reloaded
    /// document becomes current, the report is kept, and the generation moves once.
    /// </summary>
    public void SetDocument(EditorMap? document, GeospatialImportReloadHandle reload)
    {
        ArgumentNullException.ThrowIfNull(reload);

        if (handleInvalidForCommit(document, reload))
        {
            throw new InvalidOperationException(
                "The reload handle is stale or does not match the reloaded saved package; nothing was changed.");
        }

        Document = document;
        RetainedAcrossReload = Current is not null;
        Generation++;
    }

    private bool handleInvalidForCommit(EditorMap? document, GeospatialImportReloadHandle reload)
    {
        return !IsReloadCurrent(reload)
            || document is null
            || ReferenceEquals(document, Document)
            || !document.IsPackage
            || document.FilePath is null
            || Path.GetFullPath(document.FilePath) != reload.SavedPackagePath;
    }

    /// <summary>Drops the tracked document and its report.</summary>
    public void Clear()
    {
        Document = null;
        Current = null;
        RetainedAcrossReload = false;
        Generation++;
    }
}
