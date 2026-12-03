using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// The status WorldBuilder reports per Reload Saved Package outcome: committed outcomes
/// name the package, a stale reload and a failed load report nothing and leave the
/// status untouched.
/// </summary>
public sealed class GeospatialImportReloadStatusTests
{
    [Fact]
    public void Describe_Stale_IsNull()
    {
        Assert.Null(GeospatialImportReloadStatus.Describe(GeospatialImportReloadOutcome.Stale, "/x/p"));
    }

    [Fact]
    public void Describe_LoadFailed_IsNull()
    {
        Assert.Null(GeospatialImportReloadStatus.Describe(GeospatialImportReloadOutcome.LoadFailed, "/x/p"));
    }

    [Fact]
    public void Describe_ReloadedWithReport_NamesThePackageAndTheRetainedReport()
    {
        Assert.Equal(
            "Reloaded package: saved-package (import report retained)",
            GeospatialImportReloadStatus.Describe(GeospatialImportReloadOutcome.ReloadedWithReport, "/x/saved-package"));
    }

    [Fact]
    public void Describe_Reloaded_NamesThePackage()
    {
        Assert.Equal(
            "Reloaded package: saved-package",
            GeospatialImportReloadStatus.Describe(GeospatialImportReloadOutcome.Reloaded, "/x/saved-package"));
    }

    [Fact]
    public void Describe_NotAPackage_IsTheRequirementMessage()
    {
        Assert.Equal(
            "Reload Saved Package requires the current map to be a saved package.",
            GeospatialImportReloadStatus.Describe(GeospatialImportReloadOutcome.NotAPackage, null));
    }
}
