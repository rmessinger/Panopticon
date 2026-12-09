using System;
using System.Numerics;
using Panopticon.Utilities;
using Xunit;

namespace Panopticon.Tests.Utilities;

public class TriangulatorTests
{
    [Fact]
    public void CanTriangulatePolygon()
    {
        var polygonPoints = new[]
        {
            new Vector2(-22, 577),
            new Vector2(-20, -694),
            new Vector2(1513, -696),
            new Vector2(1536, 968)
        };

        Triangulator.Triangulate(
            polygonPoints,
            WindingOrder.CounterClockwise,
            out var trianglePoints,
            out var triangleIndices);

        Assert.Equal(4, trianglePoints.Length);

        Assert.Equal(new Vector2(-22, 577), trianglePoints[0]);
        Assert.Equal(new Vector2(-20, -694), trianglePoints[1]);
        Assert.Equal(new Vector2(1513, -696), trianglePoints[2]);
        Assert.Equal(new Vector2(1536, 968), trianglePoints[3]);

        Assert.Equal(6, triangleIndices.Length);

        Assert.Equal(0, triangleIndices[0]);
        Assert.Equal(1, triangleIndices[1]);
        Assert.Equal(3, triangleIndices[2]);
        Assert.Equal(1, triangleIndices[3]);
        Assert.Equal(2, triangleIndices[4]);
        Assert.Equal(3, triangleIndices[5]);
    }

    [Fact]
    public void CanTriangulateConcaveCounterClockwisePolygon()
    {
        var polygonPoints = new[]
        {
            new Vector2(362, 2401), new Vector2(497, 2318), new Vector2(553, 2229),
            new Vector2(685, 1965), new Vector2(677, 1897), new Vector2(684, 1870),
            new Vector2(680, 1839), new Vector2(675, 1827), new Vector2(718, 1827),
            new Vector2(720, 1829), new Vector2(733, 1829), new Vector2(734, 1827),
            new Vector2(832, 1827), new Vector2(850, 1843), new Vector2(875, 1855),
            new Vector2(905, 1857), new Vector2(896, 1870), new Vector2(891, 1882),
            new Vector2(866, 1936), new Vector2(850, 1973), new Vector2(848, 1999),
            new Vector2(833, 2039), new Vector2(811, 2035), new Vector2(782, 2118),
            new Vector2(799, 2126), new Vector2(742, 2267), new Vector2(643, 2378),
            new Vector2(609, 2401)
        };

        Assert.Equal(WindingOrder.CounterClockwise, Triangulator.DetermineWindingOrder(polygonPoints));

        Triangulator.Triangulate(
            polygonPoints,
            WindingOrder.CounterClockwise,
            out var trianglePoints,
            out var triangleIndices);

        Assert.Equal(28, trianglePoints.Length);
        Assert.Equal(78, triangleIndices.Length);

        double area = 0;
        for (int i = 0; i < triangleIndices.Length; i += 3)
        {
            Vector2 a = trianglePoints[triangleIndices[i]];
            Vector2 b = trianglePoints[triangleIndices[i + 1]];
            Vector2 c = trianglePoints[triangleIndices[i + 2]];
            area += Math.Abs(
                ((double)b.X - a.X) * ((double)c.Y - a.Y)
                - ((double)b.Y - a.Y) * ((double)c.X - a.X)) / 2;
        }

        Assert.Equal(112173, area);
    }
}
