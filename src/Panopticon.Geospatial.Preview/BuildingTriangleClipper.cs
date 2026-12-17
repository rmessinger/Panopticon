#nullable enable

using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Geospatial.Preview;

// Sutherland-Hodgman clipping of convex building polygons against a half-plane nx * x + ny * y + d >= 0.
// Vertex attributes interpolate linearly along clipped edges, which is exact for the planar UV and normal
// assignments the builder uses.
internal static class BuildingTriangleClipper
{
    public static List<BuildingVertex> ClipHalfPlane(IReadOnlyList<BuildingVertex> polygon, double nx, double ny, double d)
    {
        var output = new List<BuildingVertex>(polygon.Count + 1);

        for (var index = 0; index < polygon.Count; index++)
        {
            var current = polygon[index];
            var next = polygon[(index + 1) % polygon.Count];
            var currentValue = (nx * current.X) + (ny * current.Y) + d;
            var nextValue = (nx * next.X) + (ny * next.Y) + d;
            var currentInside = currentValue >= 0d;
            var nextInside = nextValue >= 0d;

            if (currentInside)
            {
                output.Add(current);
            }

            if (currentInside != nextInside)
            {
                output.Add(Lerp(current, next, currentValue / (currentValue - nextValue)));
            }
        }

        return output;
    }

    // Exact endpoints at t = 0 and t = 1 keep shared vertices bit-identical to the source triangle.
    public static BuildingVertex Lerp(BuildingVertex from, BuildingVertex to, double t)
    {
        if (t <= 0d)
        {
            return from;
        }

        if (t >= 1d)
        {
            return to;
        }

        return new BuildingVertex(
            from.X + ((to.X - from.X) * t),
            from.Y + ((to.Y - from.Y) * t),
            from.Z + ((to.Z - from.Z) * t),
            from.NormalX + ((to.NormalX - from.NormalX) * t),
            from.NormalY + ((to.NormalY - from.NormalY) * t),
            from.NormalZ + ((to.NormalZ - from.NormalZ) * t),
            from.U + ((to.U - from.U) * t),
            from.V + ((to.V - from.V) * t));
    }
}
