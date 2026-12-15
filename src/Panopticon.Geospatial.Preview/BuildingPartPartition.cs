#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Grid;

namespace Panopticon.Geospatial.Preview;

// Partitions one building part into structure sections: one storey section per (cell, storey) and one roof section per
// cell. A cell is a section cell when its interior meets the footprint. Wall and roof triangles are split at cell and storey
// boundaries so every emitted triangle lies in exactly one section; the emitted shape is the same as the unpartitioned mesh.
internal sealed class BuildingPartPartition
{
    private const int LatticeSpan = BuildingStructure.LatticeCellsPerCellAxis;
    private const double LatticeSpacing = ChunkLayout.SampleSpacingGameUnits;
    private const double CellEpsilonArea = 1e-9;
    private const double MinimumPieceLength = 1e-6;
    private const double InwardProbe = 1e-3;
    private const double MinimumCrossMagnitude = 1e-9;
    private const double CellSize = BuildingStoreyLayout.CellSizeGameUnits;

    private readonly BuildingStoreyLayout _layout;
    private readonly List<PartitionSection> _sections = [];
    private readonly List<(int X, int Y)> _cells = [];
    private readonly Dictionary<(int X, int Y, int Storey), int> _sectionIndex = [];
    private readonly Dictionary<int, SortedSet<WallEdge>> _wallEdges = [];

    public BuildingPartPartition(BuildingStoreyLayout layout, Geometry footprint)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(footprint);
        _layout = layout;

        var envelope = footprint.EnvelopeInternal;
        for (var cellX = (int)Math.Floor(envelope.MinX / CellSize); cellX <= (int)Math.Floor(envelope.MaxX / CellSize); cellX++)
        {
            for (var cellY = (int)Math.Floor(envelope.MinY / CellSize); cellY <= (int)Math.Floor(envelope.MaxY / CellSize); cellY++)
            {
                if (footprint.Intersection(Square(cellX * CellSize, cellY * CellSize, (cellX + 1) * CellSize, (cellY + 1) * CellSize)).Area > CellEpsilonArea)
                {
                    AddCell(cellX, cellY);
                }
            }
        }

        if (_cells.Count == 0)
        {
            // A footprint with no interior area still needs one section so its walls and roof have a home.
            AddCell((int)Math.Floor(envelope.Centre.X / CellSize), (int)Math.Floor(envelope.Centre.Y / CellSize));
        }

        _cells.Sort((left, right) => left.Y != right.Y ? left.Y.CompareTo(right.Y) : left.X.CompareTo(right.X));

        for (var storey = 0; storey <= layout.StoreyCount; storey++)
        {
            var kind = storey == layout.StoreyCount ? BuildingSectionKind.Roof : BuildingSectionKind.Storey;

            foreach (var (cellX, cellY) in _cells)
            {
                _sectionIndex.Add((cellX, cellY, storey), _sections.Count);
                _sections.Add(new PartitionSection(kind, cellX, cellY, storey, MaskCellsOf(footprint, cellX, cellY)));
            }
        }
    }

    public IReadOnlyList<PartitionSection> Sections => _sections;

    /// <summary>Wall groups (edge keys) that own triangles in the section, in ascending key order.</summary>
    public IReadOnlyList<WallEdge> WallEdgesOf(int sectionIndex) =>
        _wallEdges.TryGetValue(sectionIndex, out var edges) ? edges.ToArray() : [];

    /// <summary>Section index for a point's cell and storey; nearest section cell when the exact cell is not a section cell.</summary>
    public int SectionForPoint(double x, double y, double z)
    {
        var storey = z > _layout.EaveZ ? _layout.StoreyCount : _layout.StoreyAt(z);
        return SectionAt(CellOf(x, y), storey, x, y);
    }

    /// <summary>Appends a wall quad strip for one ring edge, split at cell and storey boundaries. U runs from arcStart.</summary>
    public void AppendWallEdge(
        List<MeshTriangle> target,
        WallEdge edge,
        double startX,
        double startY,
        double endX,
        double endY,
        double normalX,
        double normalY,
        double arcStart,
        double edgeLength,
        double textureScale)
    {
        var breaks = EdgeBreaks(startX, startY, endX, endY);

        for (var index = 0; index + 1 < breaks.Count; index++)
        {
            var from = breaks[index];
            var to = breaks[index + 1];

            if ((to - from) * edgeLength <= MinimumPieceLength)
            {
                continue;
            }

            var (fromX, fromY) = Point(startX, startY, endX, endY, from);
            var (toX, toY) = Point(startX, startY, endX, endY, to);
            var (midX, midY) = Point(startX, startY, endX, endY, (from + to) / 2d);
            var probeX = midX - (normalX * InwardProbe);
            var probeY = midY - (normalY * InwardProbe);
            var cell = CellOf(probeX, probeY);
            var uFrom = (arcStart + (from * edgeLength)) * textureScale;
            var uTo = (arcStart + (to * edgeLength)) * textureScale;

            for (var storey = 0; storey < _layout.StoreyCount; storey++)
            {
                var sectionIndex = SectionAt(cell, storey, probeX, probeY);
                var bottomZ = _layout.LevelZ(storey);
                var topZ = _layout.LevelZ(storey + 1);
                var bottomV = (bottomZ - _layout.BaseZ) * textureScale;
                var topV = (topZ - _layout.BaseZ) * textureScale;
                var startBottom = new BuildingVertex(fromX, fromY, bottomZ, normalX, normalY, 0d, uFrom, bottomV);
                var startTop = new BuildingVertex(fromX, fromY, topZ, normalX, normalY, 0d, uFrom, topV);
                var endTop = new BuildingVertex(toX, toY, topZ, normalX, normalY, 0d, uTo, topV);
                var endBottom = new BuildingVertex(toX, toY, bottomZ, normalX, normalY, 0d, uTo, bottomV);
                target.Add(new MeshTriangle(startBottom, endTop, startTop, sectionIndex));
                target.Add(new MeshTriangle(startBottom, endBottom, endTop, sectionIndex));

                if (!_wallEdges.TryGetValue(sectionIndex, out var edges))
                {
                    edges = [];
                    _wallEdges.Add(sectionIndex, edges);
                }

                edges.Add(edge);
            }
        }
    }

    /// <summary>Appends a roof triangle clipped to every section cell it overlaps in plan view.</summary>
    public void AppendRoofTriangle(List<MeshTriangle> target, BuildingVertex a, BuildingVertex b, BuildingVertex c)
    {
        var triangle = new[] { a, b, c };
        var minX = Math.Min(a.X, Math.Min(b.X, c.X));
        var maxX = Math.Max(a.X, Math.Max(b.X, c.X));
        var minY = Math.Min(a.Y, Math.Min(b.Y, c.Y));
        var maxY = Math.Max(a.Y, Math.Max(b.Y, c.Y));

        for (var cellX = (int)Math.Floor(minX / CellSize); cellX <= (int)Math.Floor(maxX / CellSize); cellX++)
        {
            for (var cellY = (int)Math.Floor(minY / CellSize); cellY <= (int)Math.Floor(maxY / CellSize); cellY++)
            {
                var x0 = cellX * CellSize;
                var y0 = cellY * CellSize;
                var piece = BuildingTriangleClipper.ClipHalfPlane(triangle, 1d, 0d, -x0);

                if (piece.Count < 3)
                {
                    continue;
                }

                piece = BuildingTriangleClipper.ClipHalfPlane(piece, -1d, 0d, x0 + CellSize);
                piece = piece.Count < 3 ? piece : BuildingTriangleClipper.ClipHalfPlane(piece, 0d, 1d, -y0);
                piece = piece.Count < 3 ? piece : BuildingTriangleClipper.ClipHalfPlane(piece, 0d, -1d, y0 + CellSize);
                AppendFan(target, piece, SectionAt((cellX, cellY), _layout.StoreyCount, x0 + (CellSize / 2d), y0 + (CellSize / 2d)));
            }
        }
    }

    /// <summary>
    /// Appends a gable-end triangle split at the cell boundaries crossed by its hull edge. The edge runs from start to end
    /// with outward unit normal (outwardX, outwardY); each piece belongs to the roof section of the cell its inward probe lands in.
    /// </summary>
    public void AppendGableEndTriangle(
        List<MeshTriangle> target,
        BuildingVertex a,
        BuildingVertex b,
        BuildingVertex c,
        double startX,
        double startY,
        double endX,
        double endY,
        double outwardX,
        double outwardY)
    {
        var deltaX = endX - startX;
        var deltaY = endY - startY;
        var length = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY));
        var dirX = deltaX / length;
        var dirY = deltaY / length;
        var origin = (startX * dirX) + (startY * dirY);
        var triangle = new[] { a, b, c };
        var minAlong = Math.Min(Along(a), Math.Min(Along(b), Along(c)));
        var maxAlong = Math.Max(Along(a), Math.Max(Along(b), Along(c)));

        double Along(BuildingVertex vertex) => (vertex.X * dirX) + (vertex.Y * dirY) - origin;

        var breaks = AlongBreaks(startX, startY, endX, endY, dirX, dirY, length);

        for (var index = 0; index + 1 < breaks.Count; index++)
        {
            var from = Math.Max(breaks[index], minAlong);
            var to = Math.Min(breaks[index + 1], maxAlong);

            if (to - from <= MinimumPieceLength)
            {
                continue;
            }

            var piece = BuildingTriangleClipper.ClipHalfPlane(triangle, dirX, dirY, -origin - from);
            piece = piece.Count < 3 ? piece : BuildingTriangleClipper.ClipHalfPlane(piece, -dirX, -dirY, origin + to);

            if (piece.Count < 3)
            {
                continue;
            }

            var mid = (from + to) / 2d;
            var probeX = startX + (mid * dirX) - (outwardX * InwardProbe);
            var probeY = startY + (mid * dirY) - (outwardY * InwardProbe);
            AppendFan(target, piece, SectionAt(CellOf(probeX, probeY), _layout.StoreyCount, probeX, probeY));
        }
    }

    private static void AppendFan(List<MeshTriangle> target, List<BuildingVertex> polygon, int section)
    {
        for (var index = 1; index + 1 < polygon.Count; index++)
        {
            var a = polygon[0];
            var b = polygon[index];
            var c = polygon[index + 1];
            var crossX = ((b.Y - a.Y) * (c.Z - a.Z)) - ((b.Z - a.Z) * (c.Y - a.Y));
            var crossY = ((b.Z - a.Z) * (c.X - a.X)) - ((b.X - a.X) * (c.Z - a.Z));
            var crossZ = ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
            var magnitude = Math.Sqrt((crossX * crossX) + (crossY * crossY) + (crossZ * crossZ));

            if (magnitude <= MinimumCrossMagnitude)
            {
                continue;
            }

            target.Add(new MeshTriangle(a, b, c, section));
        }
    }

    private static List<double> EdgeBreaks(double startX, double startY, double endX, double endY)
    {
        var breaks = new List<double> { 0d, 1d };
        AddGridBreaks(breaks, startX, endX);
        AddGridBreaks(breaks, startY, endY);
        return Normalize(breaks);
    }

    // Parameters t in (0, 1) where a segment with one-axis extent [start, end] crosses a multiple of CellSize.
    private static void AddGridBreaks(List<double> breaks, double start, double end)
    {
        var delta = end - start;

        if (delta == 0d)
        {
            return;
        }

        var low = Math.Min(start, end);
        var high = Math.Max(start, end);

        for (var line = (int)Math.Floor(low / CellSize); line <= (int)Math.Ceiling(high / CellSize); line++)
        {
            var t = ((line * CellSize) - start) / delta;

            if (t > 0d && t < 1d)
            {
                breaks.Add(t);
            }
        }
    }

    // Parameters in (0, length) along a unit direction where a segment crosses a multiple of CellSize on one axis.
    private static List<double> AlongBreaks(double startX, double startY, double endX, double endY, double dirX, double dirY, double length)
    {
        var breaks = new List<double> { 0d, length };
        AddAlongBreaks(breaks, startX, endX, dirX, length);
        AddAlongBreaks(breaks, startY, endY, dirY, length);
        return Normalize(breaks);
    }

    private static void AddAlongBreaks(List<double> breaks, double start, double end, double direction, double length)
    {
        if (direction == 0d)
        {
            return;
        }

        var low = Math.Min(start, end);
        var high = Math.Max(start, end);

        for (var line = (int)Math.Floor(low / CellSize); line <= (int)Math.Ceiling(high / CellSize); line++)
        {
            var t = ((line * CellSize) - start) / direction;

            if (t > 0d && t < length)
            {
                breaks.Add(t);
            }
        }
    }

    private static List<double> Normalize(List<double> values)
    {
        values.Sort();
        var result = new List<double>(values.Count);

        foreach (var value in values)
        {
            if (result.Count == 0 || value - result[^1] > 1e-12)
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static (double X, double Y) Point(double startX, double startY, double endX, double endY, double t)
    {
        if (t <= 0d)
        {
            return (startX, startY);
        }

        if (t >= 1d)
        {
            return (endX, endY);
        }

        return (startX + ((endX - startX) * t), startY + ((endY - startY) * t));
    }

    private static (int X, int Y) CellOf(double x, double y) =>
        ((int)Math.Floor(x / CellSize), (int)Math.Floor(y / CellSize));

    private static IReadOnlyList<BuildingLatticeCell> MaskCellsOf(Geometry footprint, int cellX, int cellY)
    {
        var mask = new List<BuildingLatticeCell>(LatticeSpan * LatticeSpan);

        for (var offsetY = 0; offsetY < LatticeSpan; offsetY++)
        {
            for (var offsetX = 0; offsetX < LatticeSpan; offsetX++)
            {
                var latticeX = (cellX * LatticeSpan) + offsetX;
                var latticeY = (cellY * LatticeSpan) + offsetY;
                var square = Square(latticeX * LatticeSpacing, latticeY * LatticeSpacing, (latticeX + 1) * LatticeSpacing, (latticeY + 1) * LatticeSpacing);

                if (footprint.Intersects(square))
                {
                    mask.Add(new BuildingLatticeCell(latticeX, latticeY));
                }
            }
        }

        return mask;
    }

    private static Polygon Square(double minX, double minY, double maxX, double maxY)
    {
        var factory = GeometryFactory.Default;
        var ring = factory.CreateLinearRing(
        [
            new Coordinate(minX, minY),
            new Coordinate(maxX, minY),
            new Coordinate(maxX, maxY),
            new Coordinate(minX, maxY),
            new Coordinate(minX, minY),
        ]);
        return factory.CreatePolygon(ring);
    }

    private void AddCell(int cellX, int cellY)
    {
        if (!_cells.Contains((cellX, cellY)))
        {
            _cells.Add((cellX, cellY));
        }
    }

    private int SectionAt((int X, int Y) cell, int storey, double x, double y)
    {
        if (_sectionIndex.TryGetValue((cell.X, cell.Y, storey), out var index))
        {
            return index;
        }

        var nearest = _cells[0];
        var bestDistance = double.PositiveInfinity;

        foreach (var candidate in _cells)
        {
            var centerX = (candidate.X + 0.5d) * CellSize;
            var centerY = (candidate.Y + 0.5d) * CellSize;
            var distance = ((centerX - x) * (centerX - x)) + ((centerY - y) * (centerY - y));

            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearest = candidate;
            }
        }

        return _sectionIndex[(nearest.X, nearest.Y, storey)];
    }

    /// <summary>One section of the partition. Storey StoreyCount is the roof of its cell.</summary>
    public sealed record PartitionSection(BuildingSectionKind Kind, int CellX, int CellY, int Storey, IReadOnlyList<BuildingLatticeCell> MaskCells);

    /// <summary>Identity of one ring edge of a part: polygon index, ring index (0 outer, 1 and up inner), and edge index.</summary>
    public readonly record struct WallEdge(int Polygon, int Ring, int Edge) : IComparable<WallEdge>
    {
        public int CompareTo(WallEdge other)
        {
            var polygon = Polygon.CompareTo(other.Polygon);

            if (polygon != 0)
            {
                return polygon;
            }

            var ring = Ring.CompareTo(other.Ring);
            return ring != 0 ? ring : Edge.CompareTo(other.Edge);
        }
    }
}
