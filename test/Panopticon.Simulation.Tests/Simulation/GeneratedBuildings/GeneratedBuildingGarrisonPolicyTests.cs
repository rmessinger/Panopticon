using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;
using Panopticon.Simulation.GeneratedBuildings;
using Xunit;

namespace Panopticon.Tests.Simulation.GeneratedBuildings;

public sealed class GeneratedBuildingGarrisonPolicyTests
{
    [Fact]
    public void Capacity_BelowFootprintThreshold_IsZero()
    {
        Assert.Equal(0, GeneratedBuildingGarrisonPolicy.Capacity(footprintSquareMeters: 16.0, heightMeters: 7.0));
    }

    [Fact]
    public void Capacity_SingleStorey_ClampsToMinimum()
    {
        Assert.Equal(GeneratedBuildingGarrisonPolicy.MinimumSlots, GeneratedBuildingGarrisonPolicy.Capacity(footprintSquareMeters: 40.0, heightMeters: 3.4));
    }

    [Fact]
    public void Capacity_ScalesWithAreaTimesStoreys()
    {
        // Two storeys (7 m), 200 m2: 200 * 2 / 25 = 16 slots.
        Assert.Equal(16, GeneratedBuildingGarrisonPolicy.Capacity(footprintSquareMeters: 200.0, heightMeters: 7.0));
    }

    [Fact]
    public void Capacity_LargeBuilding_ClampsToMaximum()
    {
        Assert.Equal(GeneratedBuildingGarrisonPolicy.MaximumSlots, GeneratedBuildingGarrisonPolicy.Capacity(footprintSquareMeters: 1800.0, heightMeters: 10.5));
    }

    [Fact]
    public void FootprintArea_Rectangle_IsWidthTimesDepth()
    {
        Assert.Equal(200.0, GeneratedBuildingGarrisonPolicy.FootprintArea(Square(0, 0, 10, 20)), precision: 9);
    }

    [Fact]
    public void FootprintArea_Polygon_SubtractsInnerRings()
    {
        var outer = Ring(0, 0, 10, 10);
        var hole = Ring(4, 4, 6, 6);
        var polygon = new VectorPolygonGeometry(outer, [hole]);

        Assert.Equal(96.0, GeneratedBuildingGarrisonPolicy.FootprintArea(polygon), precision: 9);
    }

    [Fact]
    public void FootprintArea_Multi_SumsChildren()
    {
        var multi = new VectorMultiGeometry([Square(0, 0, 5, 5), Square(20, 20, 25, 25)]);

        Assert.Equal(50.0, GeneratedBuildingGarrisonPolicy.FootprintArea(multi), precision: 9);
    }

    private static VectorGeometry Square(double x0, double y0, double x1, double y1) =>
        new VectorPolygonGeometry(Ring(x0, y0, x1, y1), []);

    private static VectorRing Ring(double x0, double y0, double x1, double y1)
    {
        var positions = new List<VectorPosition>
        {
            new(x0, y0, null),
            new(x1, y0, null),
            new(x1, y1, null),
            new(x0, y1, null),
        };
        positions.Add(positions[0]);
        return new VectorRing(positions);
    }
}
