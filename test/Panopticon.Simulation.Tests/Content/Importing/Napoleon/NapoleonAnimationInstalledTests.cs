using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Census of the installed NAPOLEON <c>.anim</c> clips. Interactive: requires NAPOLEON_TOTAL_WAR_PATH.
/// Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonAnimationInstalledTests
{
    private readonly ITestOutputHelper _output;

    public NapoleonAnimationInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void EveryInstalledAnimIsImportedOrClassified()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var census = WarscapeAnimationCensus.Run("napoleon", fileSystem);
        census.Report(_output.WriteLine);

        Assert.Equal(3814, census.Total);
        Assert.Equal(3760, census.Imported);
        Assert.Equal(3647, census.FullBind);
        Assert.Equal(53, census.PartialPaths.Count);
        Assert.Equal(60, census.OwnFrameZeroPaths.Count);
        Assert.Equal(22, census.UnsupportedCount("no_bones"));
        Assert.Equal(27, census.UnsupportedCount("records_28_byte"));
        Assert.Equal(4, census.UnsupportedCount("no_bone_names"));
        var failure = Assert.Single(census.Failures);
        Assert.Contains("cam_t_matched_stab.anim (", failure, System.StringComparison.Ordinal);
        Assert.Empty(census.FrameZeroViolations);
    }
}
