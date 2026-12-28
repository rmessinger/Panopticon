using System;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Census of every EMPIRE <c>.rigid_model</c>. Interactive: requires EMPIRE_TOTAL_WAR_PATH. Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireRigidModelInstalledTests
{
    private const string CorruptTownHall = "south_euro_townhall_piece01_destruct03_lod01.rigid_model";

    private readonly ITestOutputHelper _output;

    public EmpireRigidModelInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void EveryInstalledRigidModelIsImportedOrClassified()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        WarscapeRigidCensus census = WarscapeRigidCensus.Run("empire", fileSystem);
        census.Report(_output);

        Assert.Equal(4102, census.Total);
        Assert.Equal(4010, census.Imported);
        Assert.Equal(36, census.Ships);
        Assert.Equal(50, census.UnsupportedVersion);
        Assert.Equal(5, census.NoSignature);
        Assert.Equal(0, census.UnsupportedOther);
        Assert.Equal(1, census.Failed);
        Assert.Contains(census.Failures, path => path.EndsWith(CorruptTownHall, StringComparison.OrdinalIgnoreCase));
    }
}
