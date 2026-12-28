using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Warscape;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Census and cross-check of every EMPIRE <c>.variant_weighted_mesh</c>. Interactive: requires EMPIRE_TOTAL_WAR_PATH.
/// Skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireWeightedModelInstalledTests
{
    private readonly ITestOutputHelper _output;

    public EmpireWeightedModelInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void EveryInstalledWeightedMeshIsImportedOrClassified()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        WarscapeWeightedCensus census = WarscapeWeightedCensus.Run("empire", fileSystem);
        census.Report(_output.WriteLine);

        Assert.Equal(1261, census.Total);
        Assert.Equal(1018, census.SkinnedDrawable);
        Assert.Equal(0, census.DrawableWithHiddenEquipment);
        Assert.Equal(1, census.EquipmentOnly);
        Assert.Equal(242, census.Unsupported.Values.Sum());
        Assert.Equal(5, census.Unsupported.GetValueOrDefault("ship"));
        Assert.Equal(224, census.Unsupported.GetValueOrDefault("high-entropy"));
        Assert.Equal(13, census.Unsupported.GetValueOrDefault("unrecognised"));
        Assert.Empty(census.Failures);
        Assert.Equal(10, census.Headerless);
        Assert.Equal(1203, census.ReducedVertices);
        Assert.Equal(26, census.Diagnostics.GetValueOrDefault("influences_reduced"));
        Assert.Equal(2, census.EmptyParts.Count);
        Assert.Equal(873, census.Families.GetValueOrDefault("human"));
        Assert.Equal(137, census.Families.GetValueOrDefault("horse"));
        Assert.Equal(4, census.Families.GetValueOrDefault("camel"));
        Assert.Equal(4, census.Families.GetValueOrDefault("elephant"));
    }

    [EmpireFact]
    public void InstalledFamiliesAgreeWithAnimationTables()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        WarscapeWeightedCensus census = WarscapeWeightedCensus.Run("empire", fileSystem);

        var result = WarscapeWeightedCrossCheck.Run(WarscapeTitle.Empire, fileSystem, census);
        foreach (string line in result.Lines)
        {
            _output.WriteLine(line);
        }

        Assert.Empty(result.Disagreements);
    }

    [EmpireFact]
    public void ReferencePosesFollowTheSourceToEngineBasis()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();

        foreach (string line in WarscapeWeightedCrossCheck.AssertReferencePoses(fileSystem))
        {
            _output.WriteLine(line);
        }
    }

    [EmpireFact]
    public void UnsupportedUnitNamesTheUnitAndItsModelFile()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var loader = new WarscapeUnitModelLoader(fileSystem, WarscapeTitle.Empire, null);

        Exception exception = Assert.ThrowsAny<Exception>(() => loader.LoadSoldier("elite_2nd_hussars"));

        Assert.Contains("unit 'elite_2nd_hussars': soldier model file '", exception.Message, StringComparison.Ordinal);
        Assert.Contains(".variant_weighted_mesh", exception.Message, StringComparison.Ordinal);
    }

    [EmpireFact]
    public void EuroLineInfantryLoadsOnTheHumanSkeleton()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var loader = new WarscapeUnitModelLoader(fileSystem, WarscapeTitle.Empire, null);

        var model = loader.LoadSoldier("euro_line_infantry");

        Assert.Equal("human", model.Skeleton.Name);
        Assert.NotEmpty(model.SubObjects);
    }
}
