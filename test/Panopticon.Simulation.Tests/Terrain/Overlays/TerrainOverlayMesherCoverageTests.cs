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

public sealed class TerrainOverlayMesherCoverageTests
{
    // Legacy game units (10 per lattice cell), matching TerrainOverlayMesherTests.
    private const double MetersPerLegacyUnit = HeightMap.HorizontalScale / HeightMap.LegacyHorizontalScale;
    private const double SampleSpacing = 0.5;
    private const double BarycentricSlack = 1e-6;

    private static readonly (double X, double Y)[] LotRing =
    [
        (230.33548730014263, 2645.4098082943196),
        (292.6899498905143, 2728.48245004874),
        (315.1031847464335, 2800.9242641683322),
        (303.78012437073346, 2817.7486900900176),
        (308.96230672884565, 2827.8827974743886),
        (289.79891836747106, 2840.3439383227815),
        (294.7209326175605, 2860.544481751047),
        (274.04027027744075, 2866.6889448521847),
        (255.16374703995353, 2851.5658262210195),
        (226.6007866852506, 2821.9950977307094),
        (245.6099107784214, 2799.9312014122224),
        (198.87316701603746, 2662.9912865921374),
    ];

    [Fact]
    public void ParkingLot_FlatHeights_MeshCoversPolygon()
    {
        var heights = HeightsFrom(384, (_, _) => 12);

        var coverage = MeasureCoverage(heights, LotRing);

        Assert.True(Math.Abs(coverage.AreaRatio - 1.0) <= 1e-4,
            $"flat: area ratio {coverage.AreaRatio}, mesh area {coverage.MeshArea}, polygon area {coverage.PolygonArea}");
        Assert.True(coverage.UncoveredFraction <= 0.001,
            $"flat: uncovered fraction {coverage.UncoveredFraction} ({coverage.Uncovered}/{coverage.Samples} samples)");
    }

    [Fact]
    public void ParkingLot_RoughHeights_MeshCoversPolygon()
    {
        var heights = HeightsFrom(384, (x, y) => (x * 7 + y * 3) % 13);

        var coverage = MeasureCoverage(heights, LotRing);

        Assert.True(Math.Abs(coverage.AreaRatio - 1.0) <= 1e-4,
            $"rough: area ratio {coverage.AreaRatio}, mesh area {coverage.MeshArea}, polygon area {coverage.PolygonArea}");
        Assert.True(coverage.UncoveredFraction <= 0.001,
            $"rough: uncovered fraction {coverage.UncoveredFraction} ({coverage.Uncovered}/{coverage.Samples} samples)");
    }

    private readonly record struct Coverage(double MeshArea, double PolygonArea, int Samples, int Uncovered)
    {
        internal double AreaRatio => MeshArea / PolygonArea;

        internal double UncoveredFraction => Samples == 0 ? 0 : (double)Uncovered / Samples;
    }

    private static Coverage MeasureCoverage(HeightMap heights, (double X, double Y)[] ring)
    {
        var overlay = CreateOverlay("lot", ring);
        var mesh = TerrainOverlayMesher.Build(heights, overlay);
        var triangles = Triangles(mesh).ToArray();

        // Mesher clips to the lattice; samples outside the lattice are excluded rather than counted as gaps.
        var border = heights.BorderWidth;
        var latticeMinX = -border * HeightMap.HorizontalScale;
        var latticeMaxX = (heights.Width - 1 - border) * HeightMap.HorizontalScale;
        var latticeMinY = -border * HeightMap.HorizontalScale;
        var latticeMaxY = (heights.Height - 1 - border) * HeightMap.HorizontalScale;

        var minX = ring.Min(p => p.X);
        var maxX = ring.Max(p => p.X);
        var minY = ring.Min(p => p.Y);
        var maxY = ring.Max(p => p.Y);

        var samples = 0;
        var uncovered = 0;
        for (var gx = Math.Floor(minX); gx <= maxX; gx += SampleSpacing)
        {
            for (var gy = Math.Floor(minY); gy <= maxY; gy += SampleSpacing)
            {
                if (!PointInPolygon(gx, gy, ring))
                {
                    continue;
                }

                var px = gx * MetersPerLegacyUnit;
                var py = gy * MetersPerLegacyUnit;
                if (px < latticeMinX || px > latticeMaxX || py < latticeMinY || py > latticeMaxY)
                {
                    continue;
                }

                samples++;
                if (!triangles.Any(t => InTriangle(px, py, t)))
                {
                    uncovered++;
                }
            }
        }

        return new Coverage(XyAreaMeters(triangles), PolygonArea(ring) * MetersPerLegacyUnit * MetersPerLegacyUnit, samples, uncovered);
    }

    private static double XyAreaMeters((Vector2 A, Vector2 B, Vector2 C)[] triangles)
    {
        double area = 0;
        foreach (var (a, b, c) in triangles)
        {
            area += Math.Abs((double)(b.X - a.X) * (c.Y - a.Y) - (double)(b.Y - a.Y) * (c.X - a.X)) / 2.0;
        }

        return area;
    }

    private static bool InTriangle(double px, double py, (Vector2 A, Vector2 B, Vector2 C) t)
    {
        var (ax, ay) = ((double)t.A.X, (double)t.A.Y);
        var (bx, by) = ((double)t.B.X, (double)t.B.Y);
        var (cx, cy) = ((double)t.C.X, (double)t.C.Y);
        var det = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
        if (Math.Abs(det) < 1e-18)
        {
            return false;
        }

        var l1 = ((px - ax) * (cy - ay) - (cx - ax) * (py - ay)) / det;
        var l2 = ((bx - ax) * (py - ay) - (px - ax) * (by - ay)) / det;
        var l0 = 1 - l1 - l2;
        return l0 >= -BarycentricSlack && l1 >= -BarycentricSlack && l2 >= -BarycentricSlack;
    }

    private static bool PointInPolygon(double x, double y, (double X, double Y)[] ring)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            var (xi, yi) = ring[i];
            var (xj, yj) = ring[j];
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static double PolygonArea((double X, double Y)[] ring)
    {
        double sum = 0;
        for (var i = 0; i < ring.Length; i++)
        {
            var next = ring[(i + 1) % ring.Length];
            sum += ring[i].X * next.Y - next.X * ring[i].Y;
        }

        return Math.Abs(sum) / 2.0;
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

    private static TerrainOverlay CreateOverlay(string id, (double X, double Y)[] outer)
    {
        var positions = outer
            .Select(point => new TerrainOverlayPosition(point.X * MetersPerLegacyUnit, point.Y * MetersPerLegacyUnit))
            .ToArray();
        return new TerrainOverlay(id, "test-source", "parking", positions, null);
    }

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
}
