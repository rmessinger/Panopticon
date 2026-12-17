using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Simulation.GeneratedBuildings;
using Xunit;

namespace Panopticon.Tests.Simulation.GeneratedBuildings;

public sealed class GeneratedBuildingBoxFitTests
{
    [Fact]
    public void AxisAlignedRectangle_FitsExactly()
    {
        var box = GeneratedBuildingBoxFit.Fit("a", [Rectangle(100, 50, 5, 2, 0)], baseZ: 10, eaveZ: 30);

        Assert.Equal(100f, box.CenterX, 3);
        Assert.Equal(50f, box.CenterY, 3);
        Assert.Equal(10f, box.BaseZ, 3);
        Assert.Equal(20f, box.Height, 3);
        Assert.Equal(40f, box.HalfLength * box.HalfWidth * 4f, 3);
        Assert.Equal(new[] { 2f, 5f }, new[] { box.HalfLength, box.HalfWidth }.Order().ToArray());
    }

    [Fact]
    public void RotatedRectangle_RecoversCenterAndExtents()
    {
        var angle = Math.PI / 6;
        var box = GeneratedBuildingBoxFit.Fit("b", [Rectangle(-40, 70, 8, 3, angle)], baseZ: 0, eaveZ: 5);

        Assert.Equal(-40f, box.CenterX, 2);
        Assert.Equal(70f, box.CenterY, 2);
        Assert.Equal(new[] { 3f, 8f }, new[] { box.HalfLength, box.HalfWidth }.Order().ToArray());
        Assert.Equal(0f, Math.Abs(Math.Sin(2 * (box.Yaw - angle))), 2);
    }

    [Fact]
    public void MultiPartBuilding_BoxCoversEveryPartVertex()
    {
        var footprints = new VectorGeometry[]
        {
            Rectangle(0, 0, 4, 4, 0),
            Rectangle(30, 10, 3, 6, 0.4),
        };

        var box = GeneratedBuildingBoxFit.Fit("c", footprints, baseZ: 0, eaveZ: 1);

        var cos = Math.Cos(box.Yaw);
        var sin = Math.Sin(box.Yaw);
        foreach (var vertex in footprints.SelectMany(Vertices))
        {
            var dx = vertex.X - box.CenterX;
            var dy = vertex.Y - box.CenterY;
            var u = (dx * cos) + (dy * sin);
            var v = (-dx * sin) + (dy * cos);
            Assert.True(Math.Abs(u) <= box.HalfLength + 1e-3, $"vertex outside length: {u}");
            Assert.True(Math.Abs(v) <= box.HalfWidth + 1e-3, $"vertex outside width: {v}");
        }
    }

    [Fact]
    public void EmptyFootprint_Throws()
    {
        Assert.Throws<System.IO.InvalidDataException>(() => GeneratedBuildingBoxFit.Fit("d", [], 0, 1));
    }

    private static IEnumerable<(double X, double Y)> Vertices(VectorGeometry geometry)
    {
        return ((VectorPolygonGeometry)geometry).OuterRing.Positions.Select(p => (p.X, p.Y));
    }

    private static VectorGeometry Rectangle(double cx, double cy, double halfLength, double halfWidth, double yaw)
    {
        var cos = Math.Cos(yaw);
        var sin = Math.Sin(yaw);
        (double X, double Y)[] corners =
        [
            (-halfLength, -halfWidth),
            (halfLength, -halfWidth),
            (halfLength, halfWidth),
            (-halfLength, halfWidth),
        ];

        var positions = corners
            .Select(c => new VectorPosition(cx + (c.X * cos) - (c.Y * sin), cy + (c.X * sin) + (c.Y * cos), null))
            .ToList();
        positions.Add(positions[0]);

        return new VectorPolygonGeometry(new VectorRing(positions), []);
    }
}
