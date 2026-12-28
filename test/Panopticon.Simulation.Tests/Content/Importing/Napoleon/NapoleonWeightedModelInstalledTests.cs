using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Content.Importing.Empire;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Census and cross-check of every NAPOLEON <c>.variant_weighted_mesh</c>. Interactive: requires NAPOLEON_TOTAL_WAR_PATH.
/// Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonWeightedModelInstalledTests
{
    private readonly ITestOutputHelper _output;

    public NapoleonWeightedModelInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void EveryInstalledWeightedMeshIsImportedOrClassified()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        WarscapeWeightedCensus census = WarscapeWeightedCensus.Run("napoleon", fileSystem);
        census.Report(_output.WriteLine);

        Assert.Equal(286, census.Total);
        Assert.Equal(262, census.SkinnedDrawable);
        Assert.Equal(4, census.DrawableWithHiddenEquipment);
        Assert.Equal(1, census.EquipmentOnly);
        Assert.Equal(18, census.Unsupported.Values.Sum());
        Assert.Equal(5, census.Unsupported.GetValueOrDefault("ship"));
        Assert.Equal(13, census.Unsupported.GetValueOrDefault("unrecognised"));
        Assert.Single(census.Failures);
        Assert.Contains("horse_c_artillery_lod2", census.Failures[0], System.StringComparison.Ordinal);
        Assert.Equal(5, census.Headerless);
        Assert.Equal(50, census.ReducedVertices);
        Assert.Equal(5, census.Diagnostics.GetValueOrDefault("influences_reduced"));
        Assert.Equal(142, census.Families.GetValueOrDefault("human"));
        Assert.Equal(119, census.Families.GetValueOrDefault("horse"));
        Assert.Equal(5, census.Families.GetValueOrDefault("camel"));
    }

    [NapoleonFact]
    public void ReferencePosesFollowTheSourceToEngineBasis()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();

        foreach (string line in WarscapeWeightedCrossCheck.AssertReferencePoses(fileSystem))
        {
            _output.WriteLine(line);
        }
    }

    [NapoleonFact]
    public void InstalledFamiliesAgreeWithAnimationTables()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        WarscapeWeightedCensus census = WarscapeWeightedCensus.Run("napoleon", fileSystem);

        var result = WarscapeWeightedCrossCheck.Run(WarscapeTitle.Napoleon, fileSystem, census);
        foreach (string line in result.Lines)
        {
            _output.WriteLine(line);
        }

        Assert.Empty(result.Disagreements);
    }
}
