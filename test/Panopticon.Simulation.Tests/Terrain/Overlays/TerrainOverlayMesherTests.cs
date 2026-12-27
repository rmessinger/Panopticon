using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Data.Map;
using Panopticon.Graphics.Shaders;
using Panopticon.Mods.Generals;
using Panopticon.Terrain;
using Panopticon.Terrain.Overlays;
using Xunit;

namespace Panopticon.Tests.Terrain.Overlays;

public sealed class TerrainOverlayMesherTests
{
    private const double BoundaryTolerance = 1e-3;

    // Test rings are written in legacy game units (10 per lattice cell) and converted to runtime
    // meters at construction; areas are compared back in legacy units.
    private const double MetersPerLegacyUnit = HeightMap.HorizontalScale / HeightMap.LegacyHorizontalScale;

    [Fact]
    public void FlatSquare_AreaMatchesPolygonAndSitsOnFlatTerrainHeight()
    {
        var heights = HeightsFrom(8, (_, _) => 12);
        var overlay = CreateOverlay("square", [(5, 5), (35, 5), (35, 45), (5, 45)]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        Assert.NotEmpty(mesh.Indices);
        AssertRelativelyEqual(1200.0, XyArea(mesh), 1e-5);
        var expectedZ = heights.GetHeight(0, 0);
        foreach (var vertex in mesh.Vertices)
        {
            AssertNear(expectedZ, vertex.Position.Z, 1e-4, "flat overlay Z");
        }
    }

    [Fact]
    public void ConcaveRingWithHole_AreaIsOuterMinusHole_AndHoleIsNotCovered()
    {
        var heights = HeightsFrom(8, (_, _) => 0);
        var outer = new (double X, double Y)[] { (10, 10), (70, 10), (70, 70), (40, 40), (10, 70) };
        var hole = new (double X, double Y)[] { (20, 15), (35, 15), (35, 25), (20, 25) };
        var overlay = CreateOverlay("concave", outer, [hole]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        AssertRelativelyEqual(Area(outer) - Area(hole), XyArea(mesh), 1e-5);
        var holeRing = ToPoints(hole);
        foreach (var vertex in mesh.Vertices)
        {
            var point = new Vector2(vertex.Position.X, vertex.Position.Y);
            Assert.False(IsStrictlyInside(point, [holeRing]), $"vertex {point} lies inside the hole");
        }

        foreach (var (a, b, c) in Triangles(mesh))
        {
            var centroid = (a + b + c) / 3f;
            Assert.False(IsStrictlyInside(centroid, [holeRing]), $"triangle centroid {centroid} lies inside the hole");
        }
    }

    [Fact]
    public void SlopedNonPlanarCell_UsesTriangleWeightsNotBilinear()
    {
        var heights = HeightsFrom(3, (x, y) => x == 1 && y == 1 ? 40 : 0);
        var overlay = CreateOverlay("cell", [(0, 0), (10, 0), (10, 10), (0, 10)]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        var scale = heights.VerticalScale;
        Assert.NotEmpty(mesh.Vertices);
        foreach (var vertex in mesh.Vertices)
        {
            var u = vertex.Position.X / HeightMap.HorizontalScale;
            var v = vertex.Position.Y / HeightMap.HorizontalScale;
            var planeHeight = u + v <= 1 ? 0.0 : 40.0 * scale * (u + v - 1);
            AssertNear(planeHeight, vertex.Position.Z, 1e-4, "sloped cell Z");
        }

        var sampled = SampleZ(mesh, Meters(5), Meters(5));
        Assert.NotNull(sampled);
        Assert.True(Math.Abs(sampled.Value - heights.GetHeight(Meters(5), Meters(5))) > 1.0,
            "mesh Z at the cell centre matches the bilinear height");
    }

    [Fact]
    public void SlopedPlanarCell_EveryVertexLiesOnThePlane()
    {
        var heights = HeightsFrom(6, (x, y) => x + 2 * y + 5);
        var overlay = CreateOverlay("plane", [(3, 4), (47, 9), (21, 38)]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        Assert.NotEmpty(mesh.Vertices);
        var scale = heights.VerticalScale;
        foreach (var vertex in mesh.Vertices)
        {
            var lattice = (vertex.Position.X / HeightMap.HorizontalScale) + (2 * vertex.Position.Y / HeightMap.HorizontalScale) + 5;
            AssertNear(lattice * scale, vertex.Position.Z, 1e-3, "planar Z");
        }
    }

    [Fact]
    public void AcrossSeveralCells_EdgesAreWatertight()
    {
        var heights = HeightsFrom(8, (x, y) => (x * 7 + y * 3) % 13);
        var outer = new (double X, double Y)[] { (3.5, 4.25), (43, 6), (38.5, 46), (21, 28), (4, 44) };
        var hole = new (double X, double Y)[] { (15, 12), (25, 12), (22, 18) };
        var overlay = CreateOverlay("watertight", outer, [hole]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        AssertRelativelyEqual(Area(outer) - Area(hole), XyArea(mesh), 1e-5);
        AssertWatertight(mesh, [ToPoints(outer), ToPoints(hole)]);
    }

    [Fact]
    public void LatticeAlignedEdgesAndDiagonals_AreWatertightAndExact()
    {
        var heights = HeightsFrom(8, (x, y) => (x * 4 + y * 9) % 7);
        var lShape = new (double X, double Y)[] { (10, 10), (60, 10), (60, 30), (30, 30), (30, 60), (10, 60) };
        var lHole = new (double X, double Y)[] { (15, 15), (25, 15), (25, 25), (15, 25) };
        var lOverlay = CreateOverlay("l-shape", lShape, [lHole]);
        var triangle = new (double X, double Y)[] { (0, 0), (70, 0), (70, 70) };
        var triangleOverlay = CreateOverlay("diagonal", triangle);

        var lMesh = TerrainOverlayMesher.Build(heights, lOverlay);
        AssertRelativelyEqual(Area(lShape) - Area(lHole), XyArea(lMesh), 1e-5);
        AssertWatertight(lMesh, [ToPoints(lShape), ToPoints(lHole)]);

        var triangleMesh = TerrainOverlayMesher.Build(heights, triangleOverlay);
        AssertRelativelyEqual(Area(triangle), XyArea(triangleMesh), 1e-5);
        AssertWatertight(triangleMesh, [ToPoints(triangle)]);
    }

    [Fact]
    public void Normals_EqualWeightedLatticeNormals()
    {
        var heights = HeightsFrom(8, (x, y) => (x * 5 + y * y) % 11);
        var overlay = CreateOverlay("normals", [(2.5, 3.5), (61, 7), (55, 58), (9, 44)]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        Assert.NotEmpty(mesh.Vertices);
        foreach (var vertex in mesh.Vertices)
        {
            var expected = ExpectedWeightedNormal(heights, vertex.Position.X, vertex.Position.Y);
            AssertNear(expected.X, vertex.Normal.X, 1e-5, "normal X");
            AssertNear(expected.Y, vertex.Normal.Y, 1e-5, "normal Y");
            AssertNear(expected.Z, vertex.Normal.Z, 1e-5, "normal Z");
        }
    }

    [Fact]
    public void PolygonOutsideLattice_ProducesEmptyMesh()
    {
        var heights = HeightsFrom(8, (_, _) => 0);
        var overlay = CreateOverlay("outside", [(200, 200), (300, 200), (300, 300), (200, 300)]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        Assert.Empty(mesh.Vertices);
        Assert.Empty(mesh.Indices);
    }

    [Fact]
    public void PolygonCrossingLatticeEdge_IsClippedToLattice()
    {
        var heights = HeightsFrom(8, (_, _) => 0);
        var overlay = CreateOverlay("clipped", [(-30, 10), (30, 10), (30, 40), (-30, 40)]);

        var mesh = TerrainOverlayMesher.Build(heights, overlay);

        AssertRelativelyEqual(900.0, XyArea(mesh), 1e-5);
        foreach (var vertex in mesh.Vertices)
        {
            Assert.True(vertex.Position.X >= -BoundaryTolerance, "vertex left of the lattice");
        }
    }

    [Fact]
    public void OverlaysSharingAnEdge_ProduceIdenticalVerticesAlongIt()
    {
        var heights = HeightsFrom(8, (x, y) => (x * 3 + y) % 9);
        var left = CreateOverlay("left", [(5, 5), (35, 5), (35, 45), (5, 45)]);
        var right = CreateOverlay("right", [(35, 5), (65, 5), (65, 45), (35, 45)]);

        var leftY = AlongLine(TerrainOverlayMesher.Build(heights, left), Meters(35));
        var rightY = AlongLine(TerrainOverlayMesher.Build(heights, right), Meters(35));

        Assert.NotEmpty(leftY);
        Assert.Equal(leftY.Length, rightY.Length);
        for (var index = 0; index < leftY.Length; index++)
        {
            AssertNear(leftY[index], rightY[index], SharedEdgeTolerance, "shared edge Y");
        }
    }

    // Metric lattice coordinates (world / 3.048) are inexact, so points on a shared edge agree to
    // float rounding rather than bit for bit, and one mesh can carry near-coincident duplicates.
    private const float SharedEdgeTolerance = 1e-5f;

    private static float[] AlongLine(TerrainOverlayMesh mesh, float x)
    {
        var ys = mesh.Vertices
            .Where(vertex => Math.Abs(vertex.Position.X - x) <= SharedEdgeTolerance)
            .Select(vertex => vertex.Position.Y)
            .OrderBy(y => y)
            .ToList();
        var distinct = new List<float>();
        foreach (var y in ys)
        {
            if (distinct.Count == 0 || y - distinct[^1] > SharedEdgeTolerance)
            {
                distinct.Add(y);
            }
        }

        return distinct.ToArray();
    }

    private static HeightMap HeightsFrom(uint playableSize, Func<int, int, int> elevation)
    {
        var map = MapFile.CreateEmpty(playableSize, playableSize, 0, 0, GeneralsMapDefaults.DefaultTextureName);
        var elevations = map.HeightMapData.Elevations;
        for (var x = 0; x < elevations.GetLength(0); x++)
        {
            for (var y = 0; y < elevations.GetLength(1); y++)
            {
                elevations[x, y] = (ushort)elevation(x, y);
            }
        }

        return new HeightMap(map.HeightMapData);
    }

    private static TerrainOverlay CreateOverlay(string id, (double X, double Y)[] outer, (double X, double Y)[][]? holes = null)
    {
        return new TerrainOverlay(
            id,
            "test-source",
            "parking",
            ToPositions(outer),
            holes?.Select(ToPositions).ToArray());
    }

    private static IReadOnlyList<TerrainOverlayPosition> ToPositions((double X, double Y)[] points) =>
        points.Select(point => new TerrainOverlayPosition(point.X * MetersPerLegacyUnit, point.Y * MetersPerLegacyUnit)).ToArray();

    private static float Meters(double legacy) => (float)(legacy * MetersPerLegacyUnit);

    private static Vector2[] ToPoints((double X, double Y)[] points) =>
        points.Select(point => new Vector2(Meters(point.X), Meters(point.Y))).ToArray();

    private static IEnumerable<(Vector2 A, Vector2 B, Vector2 C)> Triangles(TerrainOverlayMesh mesh)
    {
        for (var i = 0; i < mesh.Indices.Length; i += 3)
        {
            yield return (
                Xy(mesh.Vertices[mesh.Indices[i]]),
                Xy(mesh.Vertices[mesh.Indices[i + 1]]),
                Xy(mesh.Vertices[mesh.Indices[i + 2]]));
        }
    }

    private static Vector2 Xy(RoadShaderResources.RoadVertex vertex) => new(vertex.Position.X, vertex.Position.Y);

    private static double XyArea(TerrainOverlayMesh mesh)
    {
        double area = 0;
        foreach (var (a, b, c) in Triangles(mesh))
        {
            area += Math.Abs((double)(b.X - a.X) * (c.Y - a.Y) - (double)(b.Y - a.Y) * (c.X - a.X)) / 2.0;
        }

        return area / (MetersPerLegacyUnit * MetersPerLegacyUnit);
    }

    private static double Area((double X, double Y)[] ring)
    {
        double sum = 0;
        for (var i = 0; i < ring.Length; i++)
        {
            var next = ring[(i + 1) % ring.Length];
            sum += ring[i].X * next.Y - next.X * ring[i].Y;
        }

        return Math.Abs(sum) / 2.0;
    }

    private static float? SampleZ(TerrainOverlayMesh mesh, float x, float y)
    {
        foreach (var (triangleA, triangleB, triangleC) in TriangleVertices(mesh))
        {
            var det = (double)(triangleB.Position.X - triangleA.Position.X) * (triangleC.Position.Y - triangleA.Position.Y)
                - (double)(triangleC.Position.X - triangleA.Position.X) * (triangleB.Position.Y - triangleA.Position.Y);
            if (Math.Abs(det) < 1e-12)
            {
                continue;
            }

            var l1 = ((x - triangleA.Position.X) * (triangleC.Position.Y - triangleA.Position.Y)
                - (triangleC.Position.X - triangleA.Position.X) * (y - triangleA.Position.Y)) / det;
            var l2 = ((triangleB.Position.X - triangleA.Position.X) * (y - triangleA.Position.Y)
                - (x - triangleA.Position.X) * (triangleB.Position.Y - triangleA.Position.Y)) / det;
            var l0 = 1 - l1 - l2;
            if (l0 >= -1e-9 && l1 >= -1e-9 && l2 >= -1e-9)
            {
                return (float)(l0 * triangleA.Position.Z + l1 * triangleB.Position.Z + l2 * triangleC.Position.Z);
            }
        }

        return null;
    }

    private static IEnumerable<(RoadShaderResources.RoadVertex A, RoadShaderResources.RoadVertex B, RoadShaderResources.RoadVertex C)> TriangleVertices(TerrainOverlayMesh mesh)
    {
        for (var i = 0; i < mesh.Indices.Length; i += 3)
        {
            yield return (mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]);
        }
    }

    private static Vector3 ExpectedWeightedNormal(HeightMap heights, float worldX, float worldY)
    {
        var fx = worldX / HeightMap.HorizontalScale + heights.BorderWidth;
        var fy = worldY / HeightMap.HorizontalScale + heights.BorderWidth;
        var i = Math.Clamp((int)Math.Floor(fx), 0, heights.Width - 2);
        var j = Math.Clamp((int)Math.Floor(fy), 0, heights.Height - 2);
        var u = fx - i;
        var v = fy - j;
        var n00 = heights.Normals[i, j];
        var n10 = heights.Normals[i + 1, j];
        var n01 = heights.Normals[i, j + 1];
        var n11 = heights.Normals[i + 1, j + 1];
        if (u + v <= 1)
        {
            return (float)(1 - u - v) * n00 + (float)u * n10 + (float)v * n01;
        }

        return (float)(u + v - 1) * n11 + (float)(1 - v) * n10 + (float)(1 - u) * n01;
    }

    private static void AssertWatertight(TerrainOverlayMesh mesh, IReadOnlyList<Vector2[]> rings)
    {
        var edgeUses = new Dictionary<(uint Low, uint High), int>();
        for (var i = 0; i < mesh.Indices.Length; i += 3)
        {
            for (var k = 0; k < 3; k++)
            {
                var a = mesh.Indices[i + k];
                var b = mesh.Indices[i + (k + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                edgeUses[key] = edgeUses.GetValueOrDefault(key) + 1;
            }
        }

        foreach (var (key, count) in edgeUses)
        {
            Assert.True(count <= 2, $"edge {key} used {count} times");
            var a = Xy(mesh.Vertices[key.Low]);
            var b = Xy(mesh.Vertices[key.High]);
            var endpointInside = IsStrictlyInside(a, rings) || IsStrictlyInside(b, rings);
            if (endpointInside)
            {
                Assert.True(count == 2, $"interior edge {a} to {b} used {count} times");
            }

            if (count == 1)
            {
                Assert.True(DistanceToRings(a, rings) < BoundaryTolerance, $"open edge endpoint {a} off the boundary");
                Assert.True(DistanceToRings(b, rings) < BoundaryTolerance, $"open edge endpoint {b} off the boundary");
            }
        }
    }

    private static bool IsStrictlyInside(Vector2 point, IReadOnlyList<Vector2[]> rings)
    {
        return DistanceToRings(point, rings) > BoundaryTolerance && IsInside(point, rings);
    }

    private static bool IsInside(Vector2 point, IReadOnlyList<Vector2[]> rings)
    {
        var inside = false;
        for (var index = 0; index < rings.Count; index++)
        {
            if (ContainsRing(point, rings[index]))
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static bool ContainsRing(Vector2 point, Vector2[] ring)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var a = ring[i];
            var b = ring[j];
            if ((a.Y > point.Y) != (b.Y > point.Y)
                && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static double DistanceToRings(Vector2 point, IReadOnlyList<Vector2[]> rings)
    {
        var distance = double.MaxValue;
        foreach (var ring in rings)
        {
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                distance = Math.Min(distance, DistanceToSegment(point, ring[j], ring[i]));
            }
        }

        return distance;
    }

    private static double DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = Math.Clamp(Vector2.Dot(point - a, ab) / Vector2.Dot(ab, ab), 0f, 1f);
        return Vector2.Distance(point, a + ab * t);
    }

    private static void AssertNear(double expected, double actual, double tolerance, string message)
    {
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{message}: expected {expected}, actual {actual}");
    }

    private static void AssertRelativelyEqual(double expected, double actual, double relative)
    {
        Assert.True(Math.Abs(expected - actual) <= Math.Abs(expected) * relative,
            $"expected {expected}, actual {actual}");
    }
}
