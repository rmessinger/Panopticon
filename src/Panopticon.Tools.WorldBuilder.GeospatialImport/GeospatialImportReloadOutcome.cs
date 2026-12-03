namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>The outcome of one explicit Reload Saved Package attempt.</summary>
public enum GeospatialImportReloadOutcome
{
    /// <summary>The planned document was not a saved package; nothing changed.</summary>
    NotAPackage,

    /// <summary>The map changed since the intent was planned or during the load; the candidate is discarded and nothing changed.</summary>
    Stale,

    /// <summary>The saved package could not be opened; nothing changed and the fault is reported.</summary>
    LoadFailed,

    /// <summary>The package was reloaded and no report was retained.</summary>
    Reloaded,

    /// <summary>The package was reloaded and the import report of the accepted import was retained.</summary>
    ReloadedWithReport,
}
