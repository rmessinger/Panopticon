using System;
using System.Linq;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanDoubleExtentDiscoveryTests
{
    private const string ValidAerial = "aerial:4500:-0.6283:1804.462:1804.4622";

    [BuildingKitLoadMeasureFact(Panopticon.SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void Probe_InstalledSedanPackage_RecordsDiscoveryFacts()
    {
        BuildingKitLoadMeasure.SampleDiscovery();
    }

    [Fact]
    public void ParseDiscoveryCameras_Unset_ReturnsDefaultPair()
    {
        var cameras = BuildingKitLoadMeasure.ParseDiscoveryCameras(null);

        Assert.Equal(new[] { "aerial", "town-closeup" }, cameras.Select(camera => camera.Name));
    }

    [Fact]
    public void ParseDiscoveryCameras_Blank_ReturnsDefaultPair()
    {
        var cameras = BuildingKitLoadMeasure.ParseDiscoveryCameras("   ");

        Assert.Equal(new[] { "aerial", "town-closeup" }, cameras.Select(camera => camera.Name));
    }

    [Fact]
    public void ParseDiscoveryCameras_ValidEntries_ParsesEachField()
    {
        var cameras = BuildingKitLoadMeasure.ParseDiscoveryCameras("wide_1:12000:-0.5:1804.5:1804.5;close-2:700::1580:600");

        Assert.Equal(2, cameras.Length);
        Assert.Equal("wide_1", cameras[0].Name);
        Assert.Equal(12000d, cameras[0].Height);
        Assert.Equal(-0.5d, cameras[0].Pitch);
        Assert.Equal(new System.Numerics.Vector2(1804.5f, 1804.5f), cameras[0].LookAt);
        Assert.Equal("close-2", cameras[1].Name);
        Assert.Equal(700d, cameras[1].Height);
        Assert.Null(cameras[1].Pitch);
        Assert.Equal(new System.Numerics.Vector2(1580f, 600f), cameras[1].LookAt);
    }

    [Fact]
    public void ParseDiscoveryCameras_SingleEntryWithSurroundingWhitespace_Parses()
    {
        var cameras = BuildingKitLoadMeasure.ParseDiscoveryCameras($"  {ValidAerial}  ");

        Assert.Single(cameras);
        Assert.Equal("aerial", cameras[0].Name);
    }

    [Theory]
    [InlineData("a:4500:-0.6283:1804")]
    [InlineData("a:4500:-0.6283:1804:1804:extra")]
    [InlineData("a:tall:-0.6283:1804:1804")]
    [InlineData("a:0:-0.6283:1804:1804")]
    [InlineData("a:-5::1804:1804")]
    [InlineData("a:NaN::1804:1804")]
    [InlineData("a:4500::Infinity:1804")]
    [InlineData("a:4500:x:1804:1804")]
    [InlineData("a:4500::1804:x")]
    [InlineData("a:4500::1804:1804;")]
    [InlineData(":4500::1804:1804")]
    public void ParseDiscoveryCameras_Malformed_Throws(string value)
    {
        Assert.Throws<ArgumentException>(() => BuildingKitLoadMeasure.ParseDiscoveryCameras(value));
    }

    [Theory]
    [InlineData("air craft:4500::1804:1804")]
    [InlineData("../escape:4500::1804:1804")]
    [InlineData("a.b:4500::1804:1804")]
    [InlineData("a/b:4500::1804:1804")]
    [InlineData("ümlaut:4500::1804:1804")]
    public void ParseDiscoveryCameras_UnsafeName_Throws(string value)
    {
        Assert.Throws<ArgumentException>(() => BuildingKitLoadMeasure.ParseDiscoveryCameras(value));
    }

    [Theory]
    [InlineData("alpha:4500::1:1;alpha:700::2:2")]
    [InlineData("Alpha:4500::1:1;alpha:700::2:2")]
    public void ParseDiscoveryCameras_DuplicateName_Throws(string value)
    {
        var exception = Assert.Throws<ArgumentException>(() => BuildingKitLoadMeasure.ParseDiscoveryCameras(value));

        Assert.Contains("duplicate", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TreeDefinitionNames_AreTheThreeCurrentLegacyTemplates()
    {
        Assert.Equal(new[] { "TreeBirch01", "TreeMaple1", "TreeOak1" }, BuildingKitLoadMeasure.TreeDefinitionNames.OrderBy(name => name, StringComparer.Ordinal));
        Assert.Contains("TreeBirch01", BuildingKitLoadMeasure.TreeDefinitionRule, StringComparison.Ordinal);
    }

    [Fact]
    public void CountTrees_ExactNamesOnly_IgnoresNearMissesAndCase()
    {
        // Census takes definition names only, so kind flags cannot enter the count.
        var counts = BuildingKitLoadMeasure.CountByDefinition(new[]
        {
            "TreeBirch01", "TreeBirch01", "TreeMaple1", "TreeOak1", "TreeOak1", "TreeOak1",
            "TreeOak2", "Birch", "treeoak1", "TreeBirch01Extra", "GenericBuilding",
        });

        Assert.Equal(6, BuildingKitLoadMeasure.CountTrees(counts));
    }

    [Fact]
    public void CountByDefinition_Deterministic_SortedAndTotalsLiveObjects()
    {
        var names = new[] { "TreeOak1", "GeneratedBuilding", "treeoak1", "TreeBirch01", "GeneratedBuilding", "TreeMaple1", "TreeOak1" };
        var reversed = names.Reverse().ToArray();

        var first = BuildingKitLoadMeasure.CountByDefinition(names);
        var second = BuildingKitLoadMeasure.CountByDefinition(reversed);

        Assert.Equal(first, second);
        Assert.Equal(
            new[] { "GeneratedBuilding", "TreeBirch01", "TreeMaple1", "TreeOak1", "treeoak1" },
            first.Select(count => count.Definition));
        Assert.Equal(names.Length, first.Sum(count => count.Count));
        Assert.Equal(2, first.Single(count => count.Definition == "GeneratedBuilding").Count);
    }

    [Fact]
    public void CountByDefinition_Empty_ReturnsEmpty()
    {
        Assert.Empty(BuildingKitLoadMeasure.CountByDefinition(Array.Empty<string>()));
        Assert.Equal(0, BuildingKitLoadMeasure.CountTrees(Array.Empty<BuildingKitLoadMeasure.DefinitionCount>()));
    }
}
