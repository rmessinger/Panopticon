using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// An explicit reload intent captured before any prompt or load: valid only while the
/// tracker generation, the current document, and the saved package path are unchanged.
/// A handle for a document that is not a saved package carries a null
/// <see cref="SavedPackagePath"/> and can never commit.
/// </summary>
public sealed class GeospatialImportReloadHandle
{
    internal GeospatialImportReloadHandle(
        EditorMap expectedDocument,
        string? savedPackagePath,
        int generation,
        bool hasReport)
    {
        ExpectedDocument = expectedDocument;
        SavedPackagePath = savedPackagePath;
        Generation = generation;
        HasReport = hasReport;
    }

    /// <summary>The document the intent was planned for; the reload must reopen this package.</summary>
    public EditorMap ExpectedDocument { get; }

    /// <summary>The canonical saved package directory to reload; null when the planned document is not a saved package.</summary>
    public string? SavedPackagePath { get; }

    /// <summary>The tracker generation at planning time; any state change invalidates the handle.</summary>
    public int Generation { get; }

    /// <summary>Whether the planned document carried a report the reload can retain.</summary>
    public bool HasReport { get; }
}
