using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Census of every NAPOLEON <c>.animatable_rigid_model</c> and <c>.rigid_model_animation</c>. Interactive: requires
/// NAPOLEON_TOTAL_WAR_PATH. Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonEngineModelInstalledTests
{
    private readonly ITestOutputHelper _output;

    public NapoleonEngineModelInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void EveryInstalledEngineModelIsReadAndImportedOrClassified()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        WarscapeEngineModelCensus census = WarscapeEngineModelCensus.Run("napoleon", fileSystem);
        census.Report(_output);

        Assert.Equal(0, census.Unclassified);
        Assert.Equal(95, census.Totals["animatable"]);
        Assert.Equal(95, census.Count("animatable", "reader", "ok"));
        Assert.Equal(95, census.Count("animatable", "import", "ok"));
        Assert.Equal(782, census.Totals["rigid_animation"]);
        Assert.Equal(779, census.Count("rigid_animation", "reader", "ok"));
        Assert.Equal(3, census.Count("rigid_animation", "reader", "unsupported:version"));
        Assert.Equal(742, census.Count("rigid_animation", "import", "ok"));
        Assert.Equal(37, census.Count("rigid_animation", "import", "unsupported:ship"));
        Assert.Equal(1, census.Count("rigid_animation", "import", "unsupported:version"));
        Assert.Equal(2, census.Count("rigid_animation", "import", "failed:InvalidDataException"));
    }
}
