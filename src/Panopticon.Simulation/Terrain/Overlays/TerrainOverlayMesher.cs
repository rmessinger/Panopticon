using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Graphics.Shaders;
using Panopticon.Utilities;

namespace Panopticon.Terrain.Overlays;

/// <summary>
/// Drapes one polygon overlay over the terrain lattice. The overlay is triangulated in world units,
/// each triangle is split into pieces that lie inside one lattice cell and one terrain half-cell,
/// and every vertex takes height and normal from the terrain triangle that contains it.
/// </summary>
internal static class TerrainOverlayMesher
{
    private const double AreaEpsilon = 1e-9;
    private const double SideEpsilon = 1e-9;
    private const double CornerSnapDistance = 1e-9;

    internal static TerrainOverlayMesh DrapeTriangle(HeightMap heightMap, Vector3 a, Vector3 b, Vector3 c)
    {
        var builder = new MeshBuilder(heightMap);
        builder.AddTriangle(new(a.X, a.Y), new(b.X, b.Y), new(c.X, c.Y));
        return builder.Build();
    }

    internal static TerrainOverlayMesh Build(HeightMap heightMap, TerrainOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(heightMap);
        ArgumentNullException.ThrowIfNull(overlay);

        var triangles = Triangulate(overlay);
        if (triangles.Count == 0)
        {
            return new TerrainOverlayMesh([], []);
        }

        var builder = new MeshBuilder(heightMap);
        foreach (var triangle in triangles)
        {
            builder.AddTriangle(triangle[0], triangle[1], triangle[2]);
        }

        return builder.Build();
    }

    /// <summary>
    /// Returns world-space triangles (counter-clockwise), or an empty list when the overlay cannot be
    /// triangulated within the 16-bit index limit.
    /// </summary>
    private static List<Point[]> Triangulate(TerrainOverlay overlay)
    {
        var result = new List<Point[]>();
        if (overlay.OuterRing.Count < 3)
        {
            return result;
        }

        var sources = new Dictionary<Vector2, Point>();
        var shape = ToFloatRing(overlay.OuterRing, sources);
        foreach (var hole in overlay.InnerRings ?? Array.Empty<IReadOnlyList<TerrainOverlayPosition>>())
        {
            if (hole.Count < 3)
            {
                continue;
            }

            var holeVertices = ToFloatRing(hole, sources);
            var cut = Triangulator.CutHoleInShape(shape, holeVertices);
            // A failed bridge returns the shape unchanged, which would fill the hole.
            if (cut.Length != shape.Length + holeVertices.Length + 2 || cut.Length > ushort.MaxValue)
            {
                return result;
            }

            shape = cut;
        }

        Triangulator.Triangulate(shape, WindingOrder.CounterClockwise, out var vertices, out var indices);
        for (var i = 0; i < indices.Length; i += 3)
        {
            result.Add([
                ToPoint(vertices[indices[i]], sources),
                ToPoint(vertices[indices[i + 1]], sources),
                ToPoint(vertices[indices[i + 2]], sources),
            ]);
        }

        return result;
    }

    private static Vector2[] ToFloatRing(IReadOnlyList<TerrainOverlayPosition> ring, Dictionary<Vector2, Point> sources)
    {
        var result = new Vector2[ring.Count];
        for (var i = 0; i < ring.Count; i++)
        {
            var point = new Point(ring[i].X, ring[i].Y);
            var key = new Vector2((float)point.X, (float)point.Y);
            // Triangulator works in single precision; the first double source for a rounded key wins.
            sources.TryAdd(key, point);
            result[i] = key;
        }

        return result;
    }

    private static Point ToPoint(Vector2 vertex, Dictionary<Vector2, Point> sources) =>
        sources.TryGetValue(vertex, out var point) ? point : new Point(vertex.X, vertex.Y);

    /// <summary>
    /// Splits lattice-space triangles into pieces per cell and per terrain half-cell, then emits them.
    /// Lattice coordinates are world / HorizontalScale + border.
    /// </summary>
    private sealed class MeshBuilder
    {
        private static readonly double Scale = HeightMap.HorizontalScale;

        private readonly HeightMap _heightMap;
        private readonly double _border;
        private readonly int _cellsX;
        private readonly int _cellsY;
        private readonly List<Point> _worldPositions = new();
        private readonly Dictionary<Point, uint> _indexByPosition = new();
        private readonly List<uint> _indices = new();

        internal MeshBuilder(HeightMap heightMap)
        {
            _heightMap = heightMap;
            _border = heightMap.BorderWidth;
            _cellsX = heightMap.Width - 1;
            _cellsY = heightMap.Height - 1;
        }

        internal void AddTriangle(Point a, Point b, Point c)
        {
            var lattice = new[] { ToLattice(a), ToLattice(b), ToLattice(c) };
            var signedArea = Cross(lattice[0], lattice[1], lattice[2]);
            if (signedArea == 0 || double.IsNaN(signedArea))
            {
                return;
            }

            // Counter-clockwise order keeps the inside tests below consistent.
            if (signedArea < 0)
            {
                (lattice[1], lattice[2]) = (lattice[2], lattice[1]);
            }

            var minX = Math.Min(lattice[0].X, Math.Min(lattice[1].X, lattice[2].X));
            var maxX = Math.Max(lattice[0].X, Math.Max(lattice[1].X, lattice[2].X));
            var minY = Math.Min(lattice[0].Y, Math.Min(lattice[1].Y, lattice[2].Y));
            var maxY = Math.Max(lattice[0].Y, Math.Max(lattice[1].Y, lattice[2].Y));

            var firstX = Math.Max(0, (int)Math.Floor(minX));
            var lastX = Math.Min(_cellsX - 1, (int)Math.Ceiling(maxX) - 1);
            var firstY = Math.Max(0, (int)Math.Floor(minY));
            var lastY = Math.Min(_cellsY - 1, (int)Math.Ceiling(maxY) - 1);
            for (var j = firstY; j <= lastY; j++)
            {
                for (var i = firstX; i <= lastX; i++)
                {
                    AddCellPieces(lattice[0], lattice[1], lattice[2], i, j);
                }
            }
        }

        internal TerrainOverlayMesh Build()
        {
            var vertices = new RoadShaderResources.RoadVertex[_worldPositions.Count];
            for (var index = 0; index < vertices.Length; index++)
            {
                vertices[index] = CreateVertex(_worldPositions[index]);
            }

            return new TerrainOverlayMesh(vertices, _indices.ToArray());
        }

        /// <summary>
        /// Every piece vertex is computed from the triangle and cell edges that define it, never
        /// from a previously clipped piece, so neighbouring pieces produce bit-identical points.
        /// </summary>
        private void AddCellPieces(Point a, Point b, Point c, int i, int j)
        {
            var x0 = (double)i;
            var x1 = i + 1.0;
            var y0 = (double)j;
            var y1 = j + 1.0;
            var diagonal = i + j + 1.0;
            var cellMin = new Point(x0, y0);
            var cellMax = new Point(x1, y1);

            // Long diagonal ribbons can span thousands of empty cells. Test the most
            // interior corner against each edge before allocating clipping scratch.
            if (Outside(a, b) || Outside(b, c) || Outside(c, a))
            {
                return;
            }

            bool Outside(Point p, Point q) =>
                EdgeSide(p, q, new Point(q.Y > p.Y ? x0 : x1, q.X > p.X ? y1 : y0)) < -SideEpsilon;

            var candidates = new List<Point>(12);
            foreach (var corner in new[] { a, b, c })
            {
                if (InCell(corner, x0, y0, x1, y1))
                {
                    candidates.Add(corner);
                }
            }

            foreach (var corner in new[] { cellMin, new Point(x1, y0), cellMax, new Point(x0, y1) })
            {
                if (InsideTriangle(a, b, c, corner))
                {
                    candidates.Add(corner);
                }
            }

            var edges = new[] { (a, b), (b, c), (c, a) };
            foreach (var (p, q) in edges)
            {
                AddCrossing(candidates, p, q, LineKind.VerticalX, x0, x0, x1, y0, y1, cellMin, cellMax);
                AddCrossing(candidates, p, q, LineKind.VerticalX, x1, x0, x1, y0, y1, cellMin, cellMax);
                AddCrossing(candidates, p, q, LineKind.HorizontalY, y0, x0, x1, y0, y1, cellMin, cellMax);
                AddCrossing(candidates, p, q, LineKind.HorizontalY, y1, x0, x1, y0, y1, cellMin, cellMax);
                AddCrossing(candidates, p, q, LineKind.Diagonal, diagonal, x0, x1, y0, y1, cellMin, cellMax);
            }

            var unique = new List<Point>(candidates.Count);
            foreach (var candidate in candidates)
            {
                if (!unique.Contains(candidate))
                {
                    unique.Add(candidate);
                }
            }

            // Terrain triangle A is u + v <= 1, triangle B is u + v >= 1.
            EmitPiece(unique.Where(p => p.X + p.Y - diagonal <= SideEpsilon));
            EmitPiece(unique.Where(p => p.X + p.Y - diagonal >= -SideEpsilon));
        }

        private enum LineKind
        {
            VerticalX,
            HorizontalY,
            Diagonal,
        }

        private static void AddCrossing(
            List<Point> candidates,
            Point p,
            Point q,
            LineKind kind,
            double value,
            double x0,
            double x1,
            double y0,
            double y1,
            Point cellMin,
            Point cellMax)
        {
            // Canonical endpoint order: both triangles sharing this edge compute the same point.
            if (Compare(p, q) > 0)
            {
                (p, q) = (q, p);
            }

            var sp = Signed(p, kind, value);
            var sq = Signed(q, kind, value);
            if ((sp > 0 && sq > 0) || (sp < 0 && sq < 0) || sp == sq)
            {
                return;
            }

            var t = sp / (sp - sq);
            var point = t <= 0 ? p
                : t >= 1 ? q
                : new Point(p.X + t * (q.X - p.X), p.Y + t * (q.Y - p.Y));
            if (kind == LineKind.VerticalX)
            {
                point = point with { X = value };
            }
            else if (kind == LineKind.HorizontalY)
            {
                point = point with { Y = value };
            }

            if (!InCell(point, x0, y0, x1, y1))
            {
                return;
            }

            point = SnapToCorner(point, cellMin, cellMax);
            candidates.Add(point);
        }

        private static Point SnapToCorner(Point point, Point cellMin, Point cellMax)
        {
            var corners = new[] { cellMin, new Point(cellMax.X, cellMin.Y), cellMax, new Point(cellMin.X, cellMax.Y) };
            foreach (var corner in corners)
            {
                if (Math.Abs(point.X - corner.X) <= CornerSnapDistance && Math.Abs(point.Y - corner.Y) <= CornerSnapDistance)
                {
                    return corner;
                }
            }

            return point;
        }

        private static double Signed(Point p, LineKind kind, double value) => kind switch
        {
            LineKind.VerticalX => p.X - value,
            LineKind.HorizontalY => p.Y - value,
            _ => p.X + p.Y - value,
        };

        /// <summary>
        /// Fans a convex piece from its interior centroid. A boundary fan can emit zero-area triangles
        /// on straight runs, which breaks watertightness; the centroid is never on the boundary.
        /// </summary>
        private void EmitPiece(IEnumerable<Point> pieceCandidates)
        {
            var points = pieceCandidates.ToList();
            if (points.Count < 3)
            {
                return;
            }

            var centre = new Point(points.Average(p => p.X), points.Average(p => p.Y));
            var ordered = points
                .OrderBy(p => Math.Atan2(p.Y - centre.Y, p.X - centre.X))
                .ToList();

            double area = 0;
            for (var k = 0; k < ordered.Count; k++)
            {
                var next = ordered[(k + 1) % ordered.Count];
                area += ordered[k].X * next.Y - next.X * ordered[k].Y;
            }

            if (area / 2.0 < AreaEpsilon)
            {
                return;
            }

            var centreIndex = IndexOf(centre);
            for (var k = 0; k < ordered.Count; k++)
            {
                var next = ordered[(k + 1) % ordered.Count];
                _indices.Add(centreIndex);
                _indices.Add(IndexOf(ordered[k]));
                _indices.Add(IndexOf(next));
            }
        }

        private uint IndexOf(Point lattice)
        {
            var world = ToWorld(lattice);
            if (_indexByPosition.TryGetValue(world, out var index))
            {
                return index;
            }

            index = (uint)_worldPositions.Count;
            _worldPositions.Add(world);
            _indexByPosition.Add(world, index);
            return index;
        }

        private RoadShaderResources.RoadVertex CreateVertex(Point world)
        {
            var fx = world.X / Scale + _border;
            var fy = world.Y / Scale + _border;
            var i = Math.Clamp((int)Math.Floor(fx), 0, _cellsX - 1);
            var j = Math.Clamp((int)Math.Floor(fy), 0, _cellsY - 1);
            var u = fx - i;
            var v = fy - j;

            var h00 = _heightMap.GetHeight(i, j);
            var h10 = _heightMap.GetHeight(i + 1, j);
            var h01 = _heightMap.GetHeight(i, j + 1);
            var h11 = _heightMap.GetHeight(i + 1, j + 1);
            var n00 = _heightMap.Normals[i, j];
            var n10 = _heightMap.Normals[i + 1, j];
            var n01 = _heightMap.Normals[i, j + 1];
            var n11 = _heightMap.Normals[i + 1, j + 1];

            double z;
            Vector3 normal;
            if (u + v <= 1)
            {
                var w0 = 1 - u - v;
                var w1 = u;
                var w2 = v;
                z = w0 * h00 + w1 * h10 + w2 * h01;
                normal = Weighted(n00, n10, n01, w0, w1, w2);
            }
            else
            {
                var w0 = u + v - 1;
                var w1 = 1 - v;
                var w2 = 1 - u;
                z = w0 * h11 + w1 * h10 + w2 * h01;
                normal = Weighted(n11, n10, n01, w0, w1, w2);
            }

            return new RoadShaderResources.RoadVertex
            {
                // Z sits exactly on the terrain plane. TerrainOverlay.vert biases depth toward the camera
                // instead of lifting the position, because a world lift quantizes away at distance.
                Position = new Vector3((float)world.X, (float)world.Y, (float)z),
                Normal = normal,
                UV = new Vector2((float)fx, (float)fy),
            };
        }

        private static Vector3 Weighted(Vector3 n0, Vector3 n1, Vector3 n2, double w0, double w1, double w2) => new(
            (float)(w0 * n0.X + w1 * n1.X + w2 * n2.X),
            (float)(w0 * n0.Y + w1 * n1.Y + w2 * n2.Y),
            (float)(w0 * n0.Z + w1 * n1.Z + w2 * n2.Z));

        private Point ToLattice(Point world) => new(world.X / Scale + _border, world.Y / Scale + _border);

        private Point ToWorld(Point lattice) => new((lattice.X - _border) * Scale, (lattice.Y - _border) * Scale);

        private static bool InCell(Point p, double x0, double y0, double x1, double y1) =>
            p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1;

        private static bool InsideTriangle(Point a, Point b, Point c, Point p) =>
            EdgeSide(a, b, p) >= -SideEpsilon
            && EdgeSide(b, c, p) >= -SideEpsilon
            && EdgeSide(c, a, p) >= -SideEpsilon;

        /// <summary>
        /// Left-of-edge value for the directed edge a to b. Evaluated in canonical order so the two
        /// triangles that share an edge decide identically for a point on it.
        /// </summary>
        private static double EdgeSide(Point a, Point b, Point p)
        {
            return Compare(a, b) <= 0 ? Cross(a, b, p) : -Cross(b, a, p);
        }

        private static double Cross(Point a, Point b, Point p) =>
            (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

        private static int Compare(Point a, Point b)
        {
            var x = a.X.CompareTo(b.X);
            return x != 0 ? x : a.Y.CompareTo(b.Y);
        }
    }

    private readonly record struct Point(double X, double Y);
}
