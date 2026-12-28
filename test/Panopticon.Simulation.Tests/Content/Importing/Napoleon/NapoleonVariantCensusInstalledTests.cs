using System;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Installed census of every NAPOLEON <c>.unit_variant</c>, <c>.variant_part_mesh</c>, and <c>.atlas</c>. Interactive:
/// requires NAPOLEON_TOTAL_WAR_PATH. When PANOPTICON_C13C_CENSUS_DIR is set, the per-file outcome list is written there.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonVariantCensusInstalledTests
{
    private const string CensusDirectoryVariable = "PANOPTICON_C13C_CENSUS_DIR";
    private readonly ITestOutputHelper _output;

    public NapoleonVariantCensusInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [NapoleonFact]
    public void EveryInstalledVariantFileHasOneOutcomeAndTheMeasuredCountsHold()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();
        var census = NapoleonVariantCensus.Run(fileSystem);
        foreach (var line in census.SummaryLines())
        {
            _output.WriteLine(line);
        }

        WriteFullList(census);

        Assert.Equal(census.UnitVariantFiles, census.UnitVariantLines.Count);
        Assert.Equal(census.PartMeshFiles, census.PartMeshLines.Count);
        Assert.Equal(census.AtlasFiles, census.AtlasLines.Count);

        Assert.Equal(3126, census.UnitVariantFiles);
        Assert.Equal(3126, census.UnitVariantParsed);
        Assert.Equal(21229, census.PartChoices);
        Assert.Equal(12760, census.EquipmentChoices);
        Assert.Equal(0, census.UnresolvedPartMeshes);
        Assert.Equal(0, census.PartStemsWithoutDiffuse);
        Assert.Equal(299, census.DistinctPartStems);
        Assert.Equal(9, census.PartStemsOnlyIndexed);
        Assert.Equal(39, census.PartStemsWithoutColourMask);

        Assert.Equal(299, census.PartMeshFiles);
        Assert.Equal(267, census.PartMeshSkinned);
        Assert.Equal(30, census.PartMeshRigid);
        Assert.Equal(2, census.PartMeshFormat2);
        Assert.Equal(297, census.PartMeshLoaded);
        Assert.Equal(0, census.JointFitFailed);
        Assert.Equal(267, census.JointFitPassed + census.JointFitNoTwoInfluence);

        Assert.Equal(304, census.AtlasFiles);
        Assert.Equal(304, census.AtlasParsed);
        Assert.Equal(182, census.AtlasUnresolvedEntries);
        Assert.Equal(30, census.AtlasUnresolvedPaths);
        Assert.Equal(0, census.AtlasUnresolvedNonColourMask);

        Assert.Equal(1131, census.VariantsWithPlumesSlot);
        Assert.Equal(0, census.HatChoicesWithoutAttachment);
        Assert.Empty(census.PlacementLines);
    }

    private void WriteFullList(NapoleonVariantCensus census)
    {
        var directory = Environment.GetEnvironmentVariable(CensusDirectoryVariable);
        if (string.IsNullOrWhiteSpace(directory))
        {
            _output.WriteLine($"{CensusDirectoryVariable} is not set; the per-file list was not written.");
            return;
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "napoleon-variant-census.tsv");
        File.WriteAllLines(path, census.FullLines());
        _output.WriteLine($"per-file outcomes written to {path}");
    }
}
