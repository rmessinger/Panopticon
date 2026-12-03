namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// The status WorldBuilder reports for a Reload Saved Package outcome; null leaves the
/// status untouched, because a stale reload changed nothing and a failed load is
/// reported as a dialog.
/// </summary>
public static class GeospatialImportReloadStatus
{
    /// <summary>The status line for the outcome, or null when the status must stay untouched.</summary>
    public static string? Describe(GeospatialImportReloadOutcome outcome, string? savedPackagePath)
    {
        return outcome switch
        {
            GeospatialImportReloadOutcome.ReloadedWithReport => $"Reloaded package: {Path.GetFileName(savedPackagePath)} (import report retained)",
            GeospatialImportReloadOutcome.Reloaded => $"Reloaded package: {Path.GetFileName(savedPackagePath)}",
            GeospatialImportReloadOutcome.NotAPackage => "Reload Saved Package requires the current map to be a saved package.",
            _ => null,
        };
    }
}
