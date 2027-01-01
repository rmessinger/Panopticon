#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Client;

internal sealed class JetContactSurface
{
    private readonly List<Triangle> _triangles = new();
    private float _pavementCeilingAboveOrigin = float.NegativeInfinity;
    private float _originZ;

    internal void SetPavementCeiling(float ceilingAboveOrigin, float originZ)
    {
        _pavementCeilingAboveOrigin = ceilingAboveOrigin;
        _originZ = originZ;
    }

    internal void Add(Vector3 a, Vector3 b, Vector3 c)
    {
        var normal = Vector3.Cross(b - a, c - a);
        if (normal.Z > 0 && normal.Z / normal.Length() >= 0.98f)
        {
            _triangles.Add(new Triangle(a, b, c));
        }
    }

    internal float? GetHeight(float x, float y, float heightLimit, bool includeAboveCeiling)
    {
        var top = float.NegativeInfinity;
        foreach (var triangle in _triangles)
        {
            var denominator = (triangle.B.Y - triangle.C.Y) * (triangle.A.X - triangle.C.X)
                + (triangle.C.X - triangle.B.X) * (triangle.A.Y - triangle.C.Y);
            var first = ((triangle.B.Y - triangle.C.Y) * (x - triangle.C.X)
                + (triangle.C.X - triangle.B.X) * (y - triangle.C.Y)) / denominator;
            var second = ((triangle.C.Y - triangle.A.Y) * (x - triangle.C.X)
                + (triangle.A.X - triangle.C.X) * (y - triangle.C.Y)) / denominator;
            var third = 1 - first - second;
            if (first < 0 || second < 0 || third < 0)
            {
                continue;
            }

            var height = first * triangle.A.Z + second * triangle.B.Z + third * triangle.C.Z;
            if (height <= heightLimit
                && (includeAboveCeiling || height <= _originZ + _pavementCeilingAboveOrigin + 0.0001f)
                && height > top)
            {
                top = height;
            }
        }

        return float.IsNegativeInfinity(top) ? null : top;
    }

    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C);
}
