using System;
using System.Collections.Generic;
using System.IO;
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
