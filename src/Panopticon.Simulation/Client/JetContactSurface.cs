#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Client;

internal sealed class JetContactSurface
{
    // Wider than float rounding in the barycentric test at airfield coordinates, so the box reject drops only triangles that cannot contain the point.
    private const float BoundsMargin = 0.01f;
    private const float CellSize = 4f;

    private readonly List<Triangle> _triangles = new();
    private float _pavementCeilingAboveOrigin = float.NegativeInfinity;
    private float _originZ;

    // Uniform grid over the expanded triangle bounds, built on the first height query.
    // Cell c lists, in _cellTriangles[_cellStart[c]..._cellStart[c + 1]), the triangles whose expanded box overlaps it.
    private bool _indexed;
    private float _gridMinX = float.PositiveInfinity;
    private float _gridMinY = float.PositiveInfinity;
    private float _gridMaxX = float.NegativeInfinity;
    private float _gridMaxY = float.NegativeInfinity;
    private int _columns = 1;
    private int _rows = 1;
    private int[] _cellStart = Array.Empty<int>();
    private int[] _cellTriangles = Array.Empty<int>();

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
            _triangles.Add(new Triangle(
                a,
                b,
                c,
                MathF.Min(a.X, MathF.Min(b.X, c.X)),
                MathF.Max(a.X, MathF.Max(b.X, c.X)),
                MathF.Min(a.Y, MathF.Min(b.Y, c.Y)),
                MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
            _indexed = false;
        }
    }

    internal float? GetHeight(float x, float y, float heightLimit, bool includeAboveCeiling)
    {
        var top = float.NegativeInfinity;
        if (!_indexed)
        {
            BuildIndex();
        }

        // Also rejects NaN, for which the original scan found no height either.
        if (!(x >= _gridMinX && x <= _gridMaxX && y >= _gridMinY && y <= _gridMaxY))
        {
            return null;
        }

        var cell = CellIndex(y, _gridMinY, _rows) * _columns + CellIndex(x, _gridMinX, _columns);
        for (var i = _cellStart[cell]; i < _cellStart[cell + 1]; i++)
        {
            var triangle = _triangles[_cellTriangles[i]];
            if (x < triangle.MinX - BoundsMargin || x > triangle.MaxX + BoundsMargin
                || y < triangle.MinY - BoundsMargin || y > triangle.MaxY + BoundsMargin)
            {
                continue;
            }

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

    private void BuildIndex()
    {
        _indexed = true;
        _cellStart = new int[2];
        _cellTriangles = Array.Empty<int>();
        if (_triangles.Count == 0)
        {
            _gridMinX = float.PositiveInfinity;
            _gridMinY = float.PositiveInfinity;
            _gridMaxX = float.NegativeInfinity;
            _gridMaxY = float.NegativeInfinity;
            _columns = 1;
            _rows = 1;
            return;
        }

        var minX = float.PositiveInfinity;
        var minY = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var maxY = float.NegativeInfinity;
        foreach (var triangle in _triangles)
        {
            minX = MathF.Min(minX, triangle.MinX - BoundsMargin);
            minY = MathF.Min(minY, triangle.MinY - BoundsMargin);
            maxX = MathF.Max(maxX, triangle.MaxX + BoundsMargin);
            maxY = MathF.Max(maxY, triangle.MaxY + BoundsMargin);
        }

        _gridMinX = minX;
        _gridMinY = minY;
        _gridMaxX = maxX;
        _gridMaxY = maxY;
        _columns = CellIndex(maxX, minX, int.MaxValue) + 1;
        _rows = CellIndex(maxY, minY, int.MaxValue) + 1;
        var cellCount = _columns * _rows;

        var counts = new int[cellCount];
        for (var i = 0; i < _triangles.Count; i++)
        {
            GetCellRange(_triangles[i], out var column0, out var column1, out var row0, out var row1);
            for (var row = row0; row <= row1; row++)
            {
                for (var column = column0; column <= column1; column++)
                {
                    counts[row * _columns + column]++;
                }
            }
        }

        _cellStart = new int[cellCount + 1];
        for (var cell = 0; cell < cellCount; cell++)
        {
            _cellStart[cell + 1] = _cellStart[cell] + counts[cell];
        }

        _cellTriangles = new int[_cellStart[cellCount]];
        var cursor = new int[cellCount];
        Array.Copy(_cellStart, cursor, cellCount);
        for (var i = 0; i < _triangles.Count; i++)
        {
            GetCellRange(_triangles[i], out var column0, out var column1, out var row0, out var row1);
            for (var row = row0; row <= row1; row++)
            {
                for (var column = column0; column <= column1; column++)
                {
                    _cellTriangles[cursor[row * _columns + column]++] = i;
                }
            }
        }
    }

    private void GetCellRange(in Triangle triangle, out int column0, out int column1, out int row0, out int row1)
    {
        column0 = CellIndex(triangle.MinX - BoundsMargin, _gridMinX, _columns);
        column1 = CellIndex(triangle.MaxX + BoundsMargin, _gridMinX, _columns);
        row0 = CellIndex(triangle.MinY - BoundsMargin, _gridMinY, _rows);
        row1 = CellIndex(triangle.MaxY + BoundsMargin, _gridMinY, _rows);
    }

    // Monotone in value, so a point inside a box always maps into the box's cell range.
    private static int CellIndex(float value, float min, int count)
    {
        var index = MathF.Floor((value - min) / CellSize);
        return index >= count - 1 ? count - 1 : (int)index;
    }

    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, float MinX, float MaxX, float MinY, float MaxY);
}
