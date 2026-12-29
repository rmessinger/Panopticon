using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Census of every EMPIRE <c>.animatable_rigid_model</c> and <c>.rigid_model_animation</c>. Interactive: requires
/// EMPIRE_TOTAL_WAR_PATH. Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireEngineModelInstalledTests
{
    private readonly ITestOutputHelper _output;

    public EmpireEngineModelInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void EveryInstalledEngineModelIsReadAndImportedOrClassified()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        WarscapeEngineModelCensus census = WarscapeEngineModelCensus.Run("empire", fileSystem);
        census.Report(_output);

        Assert.Equal(0, census.Unclassified);
        Assert.Equal(160, census.Totals["animatable"]);
        Assert.Equal(158, census.Count("animatable", "reader", "ok"));
        Assert.Equal(1, census.Count("animatable", "reader", "unsupported:signature"));
        Assert.Equal(1, census.Count("animatable", "reader", "unsupported:version"));
        Assert.Equal(158, census.Count("animatable", "import", "ok"));
        Assert.Equal(704, census.Totals["rigid_animation"]);
        Assert.Equal(698, census.Count("rigid_animation", "reader", "ok"));
        Assert.Equal(6, census.Count("rigid_animation", "reader", "unsupported:version"));
        Assert.Equal(649, census.Count("rigid_animation", "import", "ok"));
        Assert.Equal(51, census.Count("rigid_animation", "import", "unsupported:ship"));
        Assert.Equal(1, census.Count("rigid_animation", "import", "unsupported:no_geometry"));
        Assert.Equal(2, census.Count("rigid_animation", "import", "unsupported:version"));
        Assert.Equal(1, census.Count("rigid_animation", "import", "failed:InvalidDataException"));
    }
}
