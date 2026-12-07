using System;
using System.Linq;
using NetTopologySuite.Geometries;
using Xunit;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class WaterTerrainCarverTests
{
    private const double Plane = 12d;

    private const double Bed = 4d;

    private const double Taper = WaterTerrainCarver.TaperLengthGameUnits;

    [Fact]
    public void TargetAtTheEdgeIsTheQuantizedPlaneMinusBankMargin()
    {
        var expected = WaterTerrainCarver.QuantizeToResidentGrid(Plane - 0.5d);

        Assert.Equal(expected, WaterTerrainCarver.TargetHeight(1000d, 0d, Plane, Bed, Taper));
    }

    [Fact]
    public void TargetAtOrBeyondTheTaperIsTheQuantizedBed()
    {
        var expected = WaterTerrainCarver.QuantizeToResidentGrid(Bed);

        Assert.Equal(expected, WaterTerrainCarver.TargetHeight(1000d, Taper, Plane, Bed, Taper));
        Assert.Equal(expected, WaterTerrainCarver.TargetHeight(1000d, Taper + 25d, Plane, Bed, Taper));
    }

    [Fact]
    public void TargetHalfwayAcrossTheTaperIsLinear()
    {
        var top = Plane - 0.5d;
        var expected = WaterTerrainCarver.QuantizeToResidentGrid(top + ((Bed - top) * 0.5d));

        Assert.Equal(expected, WaterTerrainCarver.TargetHeight(1000d, Taper / 2d, Plane, Bed, Taper));
    }

    [Fact]
    public void OriginalBelowTheTargetIsKept()
    {
        Assert.Equal(0d, WaterTerrainCarver.TargetHeight(0d, 0d, Plane, Bed, Taper));
    }

    [Fact]
    public void NegativeBedIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WaterTerrainCarver.TargetHeight(1000d, 0d, Plane, -1d, Taper));
    }

    [Fact]
    public void PlanCoversOnlyLatticePointsInsideThePolygonAndExcludesHoles()
    {
        var factory = new GeometryFactory();
        var shell = factory.CreateLinearRing(Coordinates((10, 10), (50, 10), (50, 50), (10, 50), (10, 10)));
        var hole = factory.CreateLinearRing(Coordinates((15, 15), (35, 15), (35, 35), (15, 35), (15, 15)));
        var polygon = factory.CreatePolygon(shell, [hole]);

        var plan = WaterTerrainCarver.Plan(polygon, Plane, 8d, 10, 10, static (_, _) => 1000d);

        // Lattice points 1..5 on both axes give 25 candidates; the hole interior removes (2,2), (2,3), (3,2), (3,3).
        Assert.Equal(21, plan.Samples.Count);
        Assert.DoesNotContain(plan.Samples, sample => sample.LatticeX is 2 or 3 && sample.LatticeY is 2 or 3);
        Assert.All(plan.Samples, sample => Assert.InRange(sample.LatticeX, 1, 5));

        var interior = Assert.Single(plan.Samples, sample => sample.LatticeX == 3 && sample.LatticeY == 4);
        Assert.Equal(5d, interior.DistanceToBoundary, 9);
        Assert.Equal(1000d, interior.Original);

        Assert.All(plan.Samples, sample => Assert.True(sample.Target < sample.Original));
        Assert.Equal(21, plan.CarvedCount);
        Assert.Equal(0, plan.FullDepthCount);
        Assert.Equal(0, plan.BelowOriginCount);
        Assert.Equal(Plane - WaterTerrainCarver.QuantizeToResidentGrid(Plane - 0.5d), plan.MinRealisedDepth, 9);
        Assert.InRange(plan.MedianRealisedDepth, plan.MinRealisedDepth, Plane - WaterTerrainCarver.QuantizeToResidentGrid(Bed));
    }

    private static Coordinate[] Coordinates(params (double X, double Y)[] points) =>
        points.Select(point => new Coordinate(point.X, point.Y)).ToArray();
}
