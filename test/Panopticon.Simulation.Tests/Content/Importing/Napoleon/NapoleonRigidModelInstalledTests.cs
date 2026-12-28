using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Census of every NAPOLEON <c>.rigid_model</c>. Interactive: requires NAPOLEON_TOTAL_WAR_PATH. Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonRigidModelInstalledTests
{
    private readonly ITestOutputHelper _output;

    public NapoleonRigidModelInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void EveryInstalledRigidModelIsImportedOrClassified()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        WarscapeRigidCensus census = WarscapeRigidCensus.Run("napoleon", fileSystem);
        census.Report(_output);

        Assert.Equal(4796, census.Total);
        Assert.Equal(4723, census.Imported);
        Assert.Equal(36, census.Ships);
        Assert.Equal(32, census.UnsupportedVersion);
        Assert.Equal(5, census.NoSignature);
        Assert.Equal(0, census.UnsupportedOther);
        Assert.Equal(0, census.Failed);
    }
}
