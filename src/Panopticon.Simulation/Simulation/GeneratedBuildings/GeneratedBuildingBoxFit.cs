#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>
/// Fits one oriented box to all footprint parts of a building: the minimum-area rectangle over
/// convex hull edges. Every part is covered by the same box because a geometry persists one shape.
/// </summary>
internal static class GeneratedBuildingBoxFit
{
    // Degenerate footprints would otherwise yield zero-width colliders.
    private const float MinimumHalfExtent = 0.5f;

    public static GeneratedBuildingBox Fit(string identity, IEnumerable<VectorGeometry> footprints, double baseZ, double eaveZ)
    {
        var points = new List<(double X, double Y)>();
        foreach (var footprint in footprints)
        {
            CollectOuterRings(footprint, points);
        }

        if (points.Count == 0)
        {
            throw new InvalidDataException($"Generated building '{identity}' has no footprint points.");
        }

        var yaw = MinimumAreaYaw(points);
        var (cos, sin) = (Math.Cos(yaw), Math.Sin(yaw));

        var minU = double.MaxValue;
        var maxU = double.MinValue;
        var minV = double.MaxValue;
        var maxV = double.MinValue;
        foreach (var (x, y) in points)
        {
            var u = (x * cos) + (y * sin);
            var v = (-x * sin) + (y * cos);
            minU = Math.Min(minU, u);
            maxU = Math.Max(maxU, u);
            minV = Math.Min(minV, v);
            maxV = Math.Max(maxV, v);
        }

        var centerU = (minU + maxU) / 2;
        var centerV = (minV + maxV) / 2;

        return new GeneratedBuildingBox(
            CenterX: (float)((centerU * cos) - (centerV * sin)),
            CenterY: (float)((centerU * sin) + (centerV * cos)),
            Yaw: (float)yaw,
            HalfLength: Math.Max(MinimumHalfExtent, (float)((maxU - minU) / 2)),
            HalfWidth: Math.Max(MinimumHalfExtent, (float)((maxV - minV) / 2)),
            BaseZ: (float)baseZ,
            Height: (float)(eaveZ - baseZ));
    }

    private static void CollectOuterRings(VectorGeometry geometry, List<(double X, double Y)> points)
    {
        switch (geometry)
        {
            case VectorPolygonGeometry polygon:
                points.AddRange(polygon.OuterRing.Positions.Select(p => (p.X, p.Y)));
                break;

            case VectorMultiGeometry multi:
                foreach (var child in multi.Geometries)
                {
                    CollectOuterRings(child, points);
                }

                break;

            default:
                throw new InvalidDataException($"Unsupported building footprint geometry '{geometry.GetType().Name}'.");
        }
    }

    private static double MinimumAreaYaw(List<(double X, double Y)> points)
    {
        var hull = ConvexHull(points);
        if (hull.Count < 2)
        {
            return 0.0;
        }

        var bestYaw = 0.0;
        var bestArea = double.MaxValue;
        for (var i = 0; i < hull.Count; i++)
        {
            var a = hull[i];
            var b = hull[(i + 1) % hull.Count];
            var yaw = Math.Atan2(b.Y - a.Y, b.X - a.X);
            var (cos, sin) = (Math.Cos(yaw), Math.Sin(yaw));

            var minU = double.MaxValue;
            var maxU = double.MinValue;
            var minV = double.MaxValue;
            var maxV = double.MinValue;
            foreach (var (x, y) in hull)
            {
                var u = (x * cos) + (y * sin);
                var v = (-x * sin) + (y * cos);
                minU = Math.Min(minU, u);
                maxU = Math.Max(maxU, u);
                minV = Math.Min(minV, v);
                maxV = Math.Max(maxV, v);
            }

            var area = (maxU - minU) * (maxV - minV);
            if (area < bestArea)
            {
                bestArea = area;
                bestYaw = yaw;
            }
        }

        return bestYaw;
    }

    // Andrew's monotone chain; returns counter-clockwise hull without duplicated endpoints.
    private static List<(double X, double Y)> ConvexHull(List<(double X, double Y)> input)
    {
        var sorted = input.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (sorted.Count < 3)
        {
            return sorted;
        }

        var lower = new List<(double X, double Y)>();
        foreach (var p in sorted)
        {
            while (lower.Count >= 2 && Cross(lower[^2], lower[^1], p) <= 0)
            {
                lower.RemoveAt(lower.Count - 1);
            }

            lower.Add(p);
        }

        var upper = new List<(double X, double Y)>();
        for (var i = sorted.Count - 1; i >= 0; i--)
        {
            var p = sorted[i];
            while (upper.Count >= 2 && Cross(upper[^2], upper[^1], p) <= 0)
            {
                upper.RemoveAt(upper.Count - 1);
            }

            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }

    private static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
        ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));
}
