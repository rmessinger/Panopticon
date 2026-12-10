using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Geospatial.Preview;

/// <summary>Deterministic placement of generated-building doors, windows, and chimneys.</summary>
public static class GeneratedBuildingKit
{
    /// <summary>Door width in metres.</summary>
    public const double DoorWidthMeters = 1.0;
    /// <summary>Door height in metres.</summary>
    public const double DoorHeightMeters = 2.1;
    /// <summary>Minimum door-wall slack in game units.</summary>
    public const double DoorWallSlackGameUnits = 1.2;
    /// <summary>Window width in metres.</summary>
    public const double WindowWidthMeters = 1.0;
    /// <summary>Window height in metres.</summary>
    public const double WindowHeightMeters = 1.2;
    /// <summary>Window sill height in metres.</summary>
    public const double WindowSillMeters = 1.0;
    /// <summary>Window spacing in metres.</summary>
    public const double WindowSpacingMeters = 3.0;
    /// <summary>Window corner margin in metres.</summary>
    public const double WindowCornerMarginMeters = 1.0;
    /// <summary>Vertical spacing between window rows in metres.</summary>
    public const double WindowRowSpacingMeters = 3.0;
    /// <summary>Chimney side length in metres.</summary>
    public const double ChimneySideMeters = 0.6;
    /// <summary>Chimney height in metres.</summary>
    public const double ChimneyHeightMeters = 0.8;
    /// <summary>Inset of detail faces from their support surface in game units.</summary>
    public const double DetailInsetGameUnits = 0.1;
    /// <summary>Skip reason for a missing usable ring.</summary>
    public const string SkipNoRing = "no-ring";
    /// <summary>Skip reason for walls too short for details.</summary>
    public const string SkipWallTooShort = "wall-too-short";
    /// <summary>Skip reason for a wall below the door height.</summary>
    public const string SkipWallTooLow = "wall-too-low";
    /// <summary>Skip reason for a building without a window row.</summary>
    public const string SkipBuildingTooLow = "building-too-low";
    /// <summary>Skip reason for a position overlapping the door.</summary>
    public const string SkipDoorSpan = "door-span";
    /// <summary>Skip reason for insufficient roof area.</summary>
    public const string SkipRoofTooSmall = "roof-too-small";
    /// <summary>Skip reason for a building whose roof is flat, so there is no chimney.</summary>
    public const string SkipRoofNotGabled = "roof-not-gabled";

    /// <summary>Places one door on the longest wall of a ring.</summary>
    public static GeneratedBuildingKitDoor PlaceDoor(IReadOnlyList<GeneratedBuildingKitPoint> ring, double metersPerGameUnit, double verticalExaggeration, double eaveZ, Func<double, double, double> groundHeightAt)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentNullException.ThrowIfNull(groundHeightAt);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(metersPerGameUnit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(verticalExaggeration);
        var points = CounterClockwise(ring);
        if (points.Count < 3)
        {
            return new(null, SkipNoRing, -1, 0, 0, null);
        }

        var best = -1;
        var longest = double.NegativeInfinity;
        for (var i = 0; i < points.Count; i++)
        {
            var length = Distance(points[i], points[(i + 1) % points.Count]);
            if (length > longest + 1e-9)
            {
                longest = length;
                best = i;
            }

        }

        var threshold = DoorWidthMeters / metersPerGameUnit + DoorWallSlackGameUnits;
        if (longest < threshold)
        {
            return new(null, SkipWallTooShort, best, longest / 2, DoorWidthMeters / metersPerGameUnit / 2, null);
        }

        var a = points[best];
        var b = points[(best + 1) % points.Count];
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthEdge = Math.Sqrt(dx * dx + dy * dy);
        var ux = dx / lengthEdge;
        var uy = dy / lengthEdge;
        var center = new GeneratedBuildingKitPoint((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var ground = groundHeightAt(center.X, center.Y);
        var top = ground + DoorHeightMeters * verticalExaggeration / metersPerGameUnit;
        if (top > eaveZ)
        {
            return new(null, SkipWallTooLow, best, lengthEdge / 2, DoorWidthMeters / metersPerGameUnit / 2, center);
        }

        var normalX = uy;
        var normalY = -ux;
        var half = DoorWidthMeters / metersPerGameUnit / 2;
        var left = center.X - ux * half + normalX * DetailInsetGameUnits;
        var leftY = center.Y - uy * half + normalY * DetailInsetGameUnits;
        var right = center.X + ux * half + normalX * DetailInsetGameUnits;
        var rightY = center.Y + uy * half + normalY * DetailInsetGameUnits;
        var quad = MakeQuad(left, leftY, ground, right, rightY, top, normalX, normalY, 0);
        return new(quad, null, best, lengthEdge / 2, half, center);
    }

    /// <summary>Places window rows along the outer walls of a building ring.</summary>
    public static GeneratedBuildingKitWindows PlaceWindows(IReadOnlyList<GeneratedBuildingKitPoint> ring, double heightMeters, double metersPerGameUnit, double verticalExaggeration, double floorZ, GeneratedBuildingKitDoor? door)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(metersPerGameUnit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(verticalExaggeration);
        var skips = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var quads = new List<GeneratedBuildingKitQuad>();
        var rowSills = new List<double>();
        for (var sill = WindowSillMeters; sill + WindowHeightMeters <= heightMeters - 0.5; sill += WindowRowSpacingMeters)
        {
            rowSills.Add(sill);
        }

        if (rowSills.Count == 0)
        {
            Count(skips, SkipBuildingTooLow);
            return new(quads, skips);
        }

        var points = CounterClockwise(ring);
        if (points.Count < 3)
        {
            Count(skips, SkipNoRing);
            return new(quads, skips);
        }

        for (var edge = 0; edge < points.Count; edge++)
        {
            var a = points[edge];
            var b = points[(edge + 1) % points.Count];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            var ux = dx / length;
            var uy = dy / length;
            var usable = length - 2 * WindowCornerMarginMeters / metersPerGameUnit;
            if (usable < WindowWidthMeters / metersPerGameUnit)
            {
                Count(skips, SkipWallTooShort);
                continue;
            }

            var count = Math.Min((int)Math.Floor(usable / (WindowWidthMeters / metersPerGameUnit)), Math.Max(1, (int)(usable / (WindowSpacingMeters / metersPerGameUnit) + 0.5)));
            for (var j = 0; j < count; j++)
            {
                var s = WindowCornerMarginMeters / metersPerGameUnit + (j + 0.5) * usable / count;
                var sameDoorEdge = door is { Quad: not null } && door.EdgeIndex == edge;
                if (sameDoorEdge && Math.Abs(s - door!.SCenter) <= door.HalfWidth + 0.5 / metersPerGameUnit)
                {
                    Count(skips, SkipDoorSpan);
                    continue;
                }

                var centerX = a.X + ux * s;
                var centerY = a.Y + uy * s;
                var nx = uy;
                var ny = -ux;
                foreach (var sill in rowSills)
                {
                    var half = WindowWidthMeters / metersPerGameUnit / 2;
                    var z = floorZ + sill * verticalExaggeration / metersPerGameUnit;
                    var top = z + WindowHeightMeters * verticalExaggeration / metersPerGameUnit;
                    quads.Add(MakeQuad(centerX - ux * half + nx * DetailInsetGameUnits, centerY - uy * half + ny * DetailInsetGameUnits, z,
                        centerX + ux * half + nx * DetailInsetGameUnits, centerY + uy * half + ny * DetailInsetGameUnits, top, nx, ny, 0));
                }

            }

        }

        return new(quads, skips);
    }

    /// <summary>Places a chimney inside a gabled roof hull.</summary>
    public static GeneratedBuildingKitChimney PlaceChimney(GeneratedBuildingKitRoofFrame frame, IReadOnlyList<GeneratedBuildingKitPoint> hull, double metersPerGameUnit, double verticalExaggeration)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(hull);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(metersPerGameUnit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(verticalExaggeration);
        if (frame.RidgeUMax - frame.RidgeUMin <= 0)
        {
            return new(Array.Empty<GeneratedBuildingKitQuad>(), SkipRoofTooSmall);
        }

        var half = ChimneySideMeters / metersPerGameUnit / 2;
        var uCenter = frame.RidgeUMin + 0.75 * (frame.RidgeUMax - frame.RidgeUMin);
        var hu = Math.Min(half, 0.12 * (frame.RidgeUMax - frame.RidgeUMin));
        var hn = Math.Min(half, 0.25 * frame.TMax);
        var plus = double.PositiveInfinity;
        var minus = double.PositiveInfinity;
        foreach (var u in new[] { uCenter - hu, uCenter + hu })
        {
            var values = new List<double>();
            for (var i = 0; i < hull.Count; i++)
            {
                var p = ToRoof(frame, hull[i]);
                var q = ToRoof(frame, hull[(i + 1) % hull.Count]);
                if ((p.U <= u) != (q.U <= u))
                {
                    values.Add(p.T + (u - p.U) / (q.U - p.U) * (q.T - p.T));
                }
            }

            if (values.Count == 0)
            {
                return new(Array.Empty<GeneratedBuildingKitQuad>(), SkipRoofTooSmall);
            }

            plus = Math.Min(plus, values.Max());
            minus = Math.Min(minus, -values.Min());
        }

        if (plus < 0 || minus < 0)
        {
            return new(Array.Empty<GeneratedBuildingKitQuad>(), SkipRoofTooSmall);
        }

        var tCenter = Math.Min(0.35 * frame.TMax, plus - hn);
        if (tCenter - hn < -minus)
        {
            return new(Array.Empty<GeneratedBuildingKitQuad>(), SkipRoofTooSmall);
        }

        var bottom = frame.RidgeZ - frame.Pitch * (Math.Abs(tCenter) + hn);
        var top = frame.RidgeZ - frame.Pitch * Math.Abs(tCenter) + ChimneyHeightMeters * verticalExaggeration / metersPerGameUnit;
        var u0 = uCenter - hu;
        var u1 = uCenter + hu;
        var t0 = tCenter - hn;
        var t1 = tCenter + hn;
        GeneratedBuildingKitPoint Point(double u, double t)
        {
            return new(
                frame.Origin.X + u * frame.Axis.X + t * frame.Perpendicular.X,
                frame.Origin.Y + u * frame.Axis.Y + t * frame.Perpendicular.Y);
        }

        var faces = new List<GeneratedBuildingKitQuad>
        {
            RoofFace(Point(u0,t0), Point(u1,t0), bottom, top, -frame.Perpendicular.X, -frame.Perpendicular.Y, 0),
            RoofFace(Point(u1,t1), Point(u0,t1), bottom, top, frame.Perpendicular.X, frame.Perpendicular.Y, 0),
            RoofFace(Point(u0,t1), Point(u0,t0), bottom, top, -frame.Axis.X, -frame.Axis.Y, 0),
            RoofFace(Point(u1,t0), Point(u1,t1), bottom, top, frame.Axis.X, frame.Axis.Y, 0),
            MakeQuad(Point(u0,t0).X, Point(u0,t0).Y, top, Point(u1,t0).X, Point(u1,t0).Y, top, 0, 0, 1,
                Point(u1,t1).X, Point(u1,t1).Y, Point(u0,t1).X, Point(u0,t1).Y),
        };
        return new(faces, null);
    }

    private static GeneratedBuildingKitQuad RoofFace(GeneratedBuildingKitPoint left, GeneratedBuildingKitPoint right, double bottom, double top, double nx, double ny, double nz) =>
        MakeQuad(left.X, left.Y, bottom, right.X, right.Y, top, nx, ny, nz);

    private static GeneratedBuildingKitQuad MakeQuad(double lx, double ly, double bottom, double rx, double ry, double top, double nx, double ny, double nz) =>
        MakeQuad(lx, ly, bottom, rx, ry, top, nx, ny, nz, rx, ry, lx, ly);

    private static GeneratedBuildingKitQuad MakeQuad(double lx, double ly, double bottom, double rx, double ry, double top, double nx, double ny, double nz, double capRx, double capRy, double capLx, double capLy)
    {
        var bl = new BuildingVertex(lx, ly, bottom, nx, ny, nz, 0, 1);
        var br = new BuildingVertex(rx, ry, bottom, nx, ny, nz, 1, 1);
        var tr = new BuildingVertex(capRx, capRy, top, nx, ny, nz, 1, 0);
        var tl = new BuildingVertex(capLx, capLy, top, nx, ny, nz, 0, 0);
        return new(bl, br, tr, tl, nx, ny, nz);
    }

    private static List<GeneratedBuildingKitPoint> CounterClockwise(IReadOnlyList<GeneratedBuildingKitPoint> ring)
    {
        var points = ring.ToList();
        if (points.Count > 1 && points[0] == points[^1])
        {
            points.RemoveAt(points.Count - 1);
        }

        var area = 0d;
        for (var i = 0; i < points.Count; i++)
        {
            area += points[i].X * points[(i + 1) % points.Count].Y - points[(i + 1) % points.Count].X * points[i].Y;
        }

        if (area < 0)
        {
            points.Reverse();
        }

        return points;
    }

    private static (double U, double T) ToRoof(GeneratedBuildingKitRoofFrame frame, GeneratedBuildingKitPoint point)
    {
        var dx = point.X - frame.Origin.X;
        var dy = point.Y - frame.Origin.Y;
        return (dx * frame.Axis.X + dy * frame.Axis.Y, dx * frame.Perpendicular.X + dy * frame.Perpendicular.Y);
    }

    private static double Distance(GeneratedBuildingKitPoint a, GeneratedBuildingKitPoint b)
    {
        var x = b.X - a.X;
        var y = b.Y - a.Y;
        return Math.Sqrt(x * x + y * y);
    }

    private static void Count(SortedDictionary<string, int> skips, string reason) => skips[reason] = skips.GetValueOrDefault(reason) + 1;
}
