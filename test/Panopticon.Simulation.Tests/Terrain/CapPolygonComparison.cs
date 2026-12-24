#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

/// <summary>
/// Order-independent comparison of generated-bridge cap faces against a rigidly rotated layout.
/// </summary>
/// <remarks>
/// The ear-clip triangulation of a cap may legitimately flip a diagonal under rotation. Ties in the
/// triangulation of a planar polygon are equally valid, so a cap is compared as a polygon (vertex set,
/// total area, boundary edges), not triangle by triangle.
/// </remarks>
internal static class CapPolygonComparison
{
    /// <summary>Relative tolerance on the total area of each cap polygon.</summary>
    internal const double AreaRelativeTolerance = 1e-4;

    /// <summary>One cap corner of <paramref name="a"/> matched to its nearest corner of <paramref name="b"/>.</summary>
    internal readonly record struct CornerPair(int FaceA, int CornerA, int FaceB, int CornerB);

    /// <summary>
    /// Asserts that every cap polygon of <paramref name="b"/> equals the rotated polygon of <paramref name="a"/>
    /// and returns the nearest-position corner pairs for attribute checks.
    /// </summary>
    internal static List<CornerPair> AssertCapsMatch(GeneratedBridgeLayout a, GeneratedBridgeLayout b, Matrix4x4 rotation, float positionTolerance)
    {
        var groupsA = GroupCaps(a);
        var groupsB = GroupCaps(b);
        Assert.Equal(new SortedSet<string>(groupsA.Keys), new SortedSet<string>(groupsB.Keys));

        var pairs = new List<CornerPair>();

        foreach (var (key, facesA) in groupsA)
        {
            var facesB = groupsB[key];
            Assert.Equal(facesA.Count, facesB.Count);

            var cornersA = Corners(a, facesA, rotation);
            var cornersB = Corners(b, facesB, Matrix4x4.Identity);

            foreach (var corner in cornersA)
            {
                var nearest = Nearest(corner.Position, cornersB);
                Assert.True(nearest.Distance <= positionTolerance, $"cap {key}: a rotated vertex has no match in the layout (nearest {nearest.Distance}).");
                pairs.Add(new CornerPair(corner.Face, corner.Corner, nearest.Corner.Face, nearest.Corner.Corner));
            }

            foreach (var corner in cornersB)
            {
                Assert.True(Nearest(corner.Position, cornersA).Distance <= positionTolerance, $"cap {key}: a layout vertex has no rotated match.");
            }

            var positionsA = cornersA.Select(corner => corner.Position).ToList();
            var positionsB = cornersB.Select(corner => corner.Position).ToList();

            var areaA = Area(positionsA);
            var areaB = Area(positionsB);
            Assert.True(
                Math.Abs(areaA - areaB) <= AreaRelativeTolerance * Math.Max(areaA, areaB),
                $"cap {key}: area {areaA} rotated vs {areaB} layout.");

            var boundaryA = BoundaryEdges(positionsA, positionTolerance);
            var boundaryB = BoundaryEdges(positionsB, positionTolerance);
            Assert.Equal(boundaryA.Count, boundaryB.Count);

            foreach (var edge in boundaryA)
            {
                Assert.True(boundaryB.Any(other => SameEdge(edge, other, positionTolerance)), $"cap {key}: a rotated boundary edge is missing from the layout.");
            }
        }

        return pairs;
    }

    private static Dictionary<string, List<int>> GroupCaps(GeneratedBridgeLayout layout)
    {
        var groups = new Dictionary<string, List<int>>();

        for (var face = 0; face < layout.Faces.Count; face++)
        {
            if (layout.FaceKinds[face] != GeneratedBridgeFaceKind.Cap)
            {
                continue;
            }

            // A cap's source face index encodes its loop, so each polygon is one group.
            var source = layout.Faces[face];
            var key = $"{source.PieceName}|{source.CopyIndex}|{source.SourceFaceIndex}";

            if (!groups.TryGetValue(key, out var members))
            {
                members = [];
                groups[key] = members;
            }

            members.Add(face);
        }

        return groups;
    }

    private static List<(int Face, int Corner, Vector3 Position)> Corners(GeneratedBridgeLayout layout, List<int> faces, Matrix4x4 transform)
    {
        var corners = new List<(int Face, int Corner, Vector3 Position)>(faces.Count * 3);

        foreach (var face in faces)
        {
            var source = layout.Faces[face];
            var points = new[] { source.A, source.B, source.C };

            for (var corner = 0; corner < 3; corner++)
            {
                corners.Add((face, corner, Vector3.Transform(points[corner], transform)));
            }
        }

        return corners;
    }

    private static (double Distance, (int Face, int Corner, Vector3 Position) Corner) Nearest(Vector3 point, List<(int Face, int Corner, Vector3 Position)> candidates)
    {
        var best = candidates[0];
        var bestDistance = double.MaxValue;

        foreach (var candidate in candidates)
        {
            var distance = Vector3.Distance(point, candidate.Position);

            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }

        return (bestDistance, best);
    }

    /// <summary>Total area of consecutive triangles (three corners each).</summary>
    private static double Area(List<Vector3> positions)
    {
        var total = 0d;

        for (var triangle = 0; triangle < positions.Count; triangle += 3)
        {
            total += 0.5d * Vector3.Cross(positions[triangle + 1] - positions[triangle], positions[triangle + 2] - positions[triangle]).Length();
        }

        return total;
    }

    /// <summary>Edges used by exactly one triangle, as unordered position pairs.</summary>
    private static List<(Vector3 P, Vector3 Q)> BoundaryEdges(List<Vector3> positions, float tolerance)
    {
        var edges = new List<(Vector3 P, Vector3 Q)>();

        for (var triangle = 0; triangle < positions.Count; triangle += 3)
        {
            edges.Add((positions[triangle], positions[triangle + 1]));
            edges.Add((positions[triangle + 1], positions[triangle + 2]));
            edges.Add((positions[triangle + 2], positions[triangle]));
        }

        return edges.Where(edge => edges.Count(other => SameEdge(edge, other, tolerance)) == 1).ToList();
    }

    private static bool SameEdge((Vector3 P, Vector3 Q) x, (Vector3 P, Vector3 Q) y, float tolerance)
    {
        return (Near(x.P, y.P, tolerance) && Near(x.Q, y.Q, tolerance)) || (Near(x.P, y.Q, tolerance) && Near(x.Q, y.P, tolerance));
    }

    private static bool Near(Vector3 p, Vector3 q, float tolerance) => Vector3.Distance(p, q) <= tolerance;
}
