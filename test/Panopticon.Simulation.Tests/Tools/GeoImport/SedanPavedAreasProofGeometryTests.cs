using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial.Interchange;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Unit tests for the pure geometry and id helpers of the WP1149 installed proof.</summary>
public sealed class SedanPavedAreasProofGeometryTests
{
    [Fact]
    public void ParseRoadObjectId_ReadsPlainFeatureId()
    {
        var id = SedanPavedAreasProofFlow.ParseRoadObjectId("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_12_Start");

        Assert.Equal("TRONROUT0000002427383835", id.FeatureId);
        Assert.Equal("sedan-proof-roads", id.SourceId);
        Assert.Equal("0", id.PartId);
        Assert.Equal(12, id.Index);
        Assert.True(id.IsStart);
    }

    [Fact]
    public void ParseRoadObjectId_ReadsClippedIdContainingUnderscoreA()
    {
        var id = SedanPavedAreasProofFlow.ParseRoadObjectId("Road_TRONROUT0000002427383801_a/sedan-proof-roads/TRONROUT0000002427383801_a#0_3_End");

        Assert.Equal("TRONROUT0000002427383801_a", id.FeatureId);
        Assert.Equal("sedan-proof-roads", id.SourceId);
        Assert.Equal(3, id.Index);
        Assert.False(id.IsStart);
    }

    [Theory]
    [InlineData("TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_1_Start")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383836#0_1_Start")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_x_Start")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835#0_1_Middle")]
    [InlineData("Road_TRONROUT0000002427383835/sedan-proof-roads/TRONROUT0000002427383835_1_Start")]
    public void ParseRoadObjectId_RejectsOtherShapes(string stableId)
    {
        Assert.Throws<InvalidDataException>(() => SedanPavedAreasProofFlow.ParseRoadObjectId(stableId));
    }

    [Fact]
    public void PolylineInsideLength_CrossingSquareWithHoleSubtractsTheHole()
    {
        var square = Square(0, 0, 10, 10, hole: Square(4, 4, 6, 6));
        var road = new[] { new Vector2d(-5, 5), new Vector2d(15, 5) };

        Assert.Equal(8.0, SedanPavedAreasProofFlow.PolylineInsideLength(road, square), 9);
    }

    [Fact]
    public void PolylineInsideLength_StartingInsideCountsOnlyTheInsidePart()
    {
        var square = Square(0, 0, 10, 10, hole: null);
        var road = new[] { new Vector2d(5, 5), new Vector2d(15, 5) };

        Assert.Equal(5.0, SedanPavedAreasProofFlow.PolylineInsideLength(road, square), 9);
    }

    [Fact]
    public void PolylineInsideLength_OutsidePolylineIsZero()
    {
        var square = Square(0, 0, 10, 10, hole: null);
        var road = new[] { new Vector2d(-5, -5), new Vector2d(-5, 15) };

        Assert.Equal(0.0, SedanPavedAreasProofFlow.PolylineInsideLength(road, square), 9);
    }

    [Fact]
    public void RingArea_IsOrientationFreeAndHolesSubtract()
    {
        var outer = new[] { new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 10), new Vector2d(0, 10) };
        var reversed = new[] { new Vector2d(0, 10), new Vector2d(10, 10), new Vector2d(10, 0), new Vector2d(0, 0) };

        Assert.Equal(100.0, SedanPavedAreasProofFlow.RingArea(outer), 9);
        Assert.Equal(100.0, SedanPavedAreasProofFlow.RingArea(reversed), 9);

        var holed = Square(0, 0, 10, 10, hole: Square(4, 4, 6, 6));
        Assert.Equal(96.0, SedanPavedAreasProofFlow.PolygonArea(holed), 9);
    }

    [Fact]
    public void PointInPolygon_HonoursHoles()
    {
        var square = Square(0, 0, 10, 10, hole: Square(4, 4, 6, 6));

        Assert.True(SedanPavedAreasProofFlow.PointInPolygon(square, new Vector2d(1, 1)));
        Assert.False(SedanPavedAreasProofFlow.PointInPolygon(square, new Vector2d(5, 5)));
        Assert.False(SedanPavedAreasProofFlow.PointInPolygon(square, new Vector2d(11, 1)));
    }

    [Fact]
    public void LocalBlockFill_FullCoveragePasses()
    {
        const int side = 64;
        var eligible = Filled(side, (_, _) => true);
        var changed = Filled(side, (_, _) => true);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.Equal(16, result.BlocksEvaluated);
        Assert.Equal(0, result.BlocksFailed);
        Assert.True(result.Passed);
    }

    [Fact]
    public void LocalBlockFill_CheckerHolePatternFails()
    {
        const int side = 64;
        var eligible = Filled(side, (_, _) => true);
        // Every other 4 by 4 cell is unchanged: each 16 by 16 block is 50 percent changed.
        var changed = Filled(side, (x, y) => ((x / 4) + (y / 4)) % 2 == 0);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.Equal(16, result.BlocksEvaluated);
        Assert.Equal(16, result.BlocksFailed);
        Assert.False(result.Passed);
    }

    [Fact]
    public void LocalBlockFill_TriangularHoleFails()
    {
        const int side = 64;
        var eligible = Filled(side, (_, _) => true);
        // A ragged unchanged triangle in the upper-left corner, as a grass hole inside the lot would show.
        var changed = Filled(side, (x, y) => x + y >= 32);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.True(result.BlocksFailed > 0);
        Assert.False(result.Passed);
    }

    [Fact]
    public void LocalBlockFill_BlocksMostlyOutsideTheOverlayAreIgnored()
    {
        const int side = 64;
        // Eligible only in an 8 by 8 corner: no block reaches 90 percent coverage.
        var eligible = Filled(side, (x, y) => x < 8 && y < 8);
        var changed = Filled(side, (_, _) => false);

        var result = SedanPavedAreasProofFlow.LocalBlockFill(eligible, changed, side);

        Assert.Equal(0, result.BlocksEvaluated);
        Assert.Equal(0, result.BlocksFailed);
        Assert.True(result.Passed);
    }

    [Fact]
    public void PavedDelta_RejectsChangedBuildingMember()
    {
        var off = PackageMembers(("buildings/buildings.json", "old"), ("manifest.json", "a"), ("vectors/vector-features.json", "a"));
        var on = PackageMembers(("buildings/buildings.json", "new"), ("manifest.json", "b"), ("vectors/vector-features.json", "b"));

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertPavedDelta(off, on));
    }

    [Fact]
    public void PavedDelta_RejectsOmittedScopedMember()
    {
        var off = PackageMembers(("layers/masks_0_0.bin", "a"), ("manifest.json", "a"), ("vectors/vector-features.json", "a"));
        var on = PackageMembers(("manifest.json", "b"), ("vectors/vector-features.json", "b"));

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertPavedDelta(off, on));
    }

    [Fact]
    public void FrozenBaseline_RejectsDriftInScopedTerrainMember()
    {
        var baseline = PackageMembers(("layers/masks_0_0.bin", "frozen"), ("vectors/vector-features.json", "same"));
        var current = PackageMembers(("layers/masks_0_0.bin", "changed"), ("vectors/vector-features.json", "same"));

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertScopedBaselineIdentity(baseline, current, "synthetic"));
    }

    [Fact]
    public void FrozenBaseline_ScopeExcludesNewBaselineMasksButIncludesTerrainMasks()
    {
        var selected = SedanPavedAreasProofFlow.SelectFrozenScopedMembers(PackageMembers(
            ("layers/baseline-masks_0_0.bin", "new"),
            ("layers/masks_0_0.bin", "frozen"),
            ("buildings/buildings.json", "unscoped")));

        Assert.Equal(new[] { "layers/masks_0_0.bin" }, selected.Keys);
    }

    [Fact]
    public void FrozenBaseline_AcceptsEqualScopedMembers()
    {
        var baseline = PackageMembers(("layers/heights_0_0.bin", "height"), ("layers/masks_0_0.bin", "mask"), ("vectors/vector-features.json", "vectors"));
        var current = PackageMembers(("layers/heights_0_0.bin", "height"), ("layers/masks_0_0.bin", "mask"), ("vectors/vector-features.json", "vectors"));

        SedanPavedAreasProofFlow.AssertScopedBaselineIdentity(baseline, current, "synthetic");
    }

    [Fact]
    public void PavedDelta_AcceptsManifestAndVectorChangesOnly()
    {
        var off = PackageMembers(("layers/masks_0_0.bin", "same"), ("manifest.json", "off"), ("vectors/vector-features.json", "off"));
        var on = PackageMembers(("layers/masks_0_0.bin", "same"), ("manifest.json", "on"), ("vectors/vector-features.json", "on"));

        Assert.Equal(new[] { "manifest.json", "vectors/vector-features.json" }, SedanPavedAreasProofFlow.AssertPavedDelta(off, on));
    }

    [Fact]
    public void PackageVersion_RequiresBaselineMaskSchemaVersion()
    {
        SedanPavedAreasProofFlow.AssertCurrentPackageVersion(MapPackageFormat.BaselineMaskPackageVersion, "synthetic");

        Assert.ThrowsAny<Exception>(() => SedanPavedAreasProofFlow.AssertCurrentPackageVersion(MapPackageFormat.TerrainOverlayPackageVersion, "synthetic"));
    }

    [Fact]
    public void DiffMaskAtLeast_CountsOnlyDifferencesAtOrAboveTheThreshold()
    {
        byte[] a = [0, 0, 0, 255, 0, 0, 0, 255, 10, 10, 10, 255];
        byte[] b = [2, 0, 0, 255, 3, 0, 0, 255, 10, 7, 10, 255];

        Assert.Equal(new[] { false, true, true }, SedanPavedAreasProofFlow.DiffMaskAtLeast(a, b, SedanPavedAreasProofFlow.FillChangedChannelDelta));
    }

    private static bool[] Filled(int side, Func<int, int, bool> value)
    {
        var mask = new bool[side * side];
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                mask[(y * side) + x] = value(x, y);
            }
        }

        return mask;
    }

    private static SortedDictionary<string, string> PackageMembers(params (string Path, string Hash)[] members) =>
        new(members.ToDictionary(member => member.Path, member => member.Hash, StringComparer.Ordinal), StringComparer.Ordinal);

    private static SedanPavedAreasProofFlow.PlanarPolygon Square(double x0, double y0, double x1, double y1, SedanPavedAreasProofFlow.PlanarPolygon? hole = null)
    {
        var outer = new[] { new Vector2d(x0, y0), new Vector2d(x1, y0), new Vector2d(x1, y1), new Vector2d(x0, y1) };
        var holes = new List<IReadOnlyList<Vector2d>>();
        if (hole is not null)
        {
            holes.Add(hole.Outer);
        }

        return new SedanPavedAreasProofFlow.PlanarPolygon(outer, holes);
    }
}
