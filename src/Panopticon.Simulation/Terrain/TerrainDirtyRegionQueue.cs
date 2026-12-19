using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Mathematics;

namespace Panopticon.Terrain;

/// <summary>
/// Set of level-0 patch coordinates whose vertices changed height. Repeated changes to one patch
/// collapse into one entry, so the set is bounded by the patch count.
/// </summary>
public sealed class TerrainDirtyRegionQueue
{
    private const int TilesPerPatch = Terrain.PatchSize - 1;

    private readonly HashSet<TerrainPatchCoordinate> _dirty = new();
    private readonly int _latticeWidth;
    private readonly int _latticeHeight;
    private readonly int _patchColumns;
    private readonly int _patchRows;
    private readonly float _horizontalScale;
    private readonly int _borderWidth;

    public TerrainDirtyRegionQueue(int latticeWidth, int latticeHeight, float horizontalScale, int borderWidth)
    {
        _latticeWidth = latticeWidth;
        _latticeHeight = latticeHeight;
        _horizontalScale = horizontalScale;
        _borderWidth = borderWidth;
        _patchColumns = PatchCount(latticeWidth);
        _patchRows = PatchCount(latticeHeight);
    }

    public int MaxRebuildsPerFrame { get; set; } = 8;

    public int Count => _dirty.Count;

    /// <summary>
    /// Marks every patch whose vertices overlap the half-open lattice range as dirty. A vertex on a
    /// shared patch edge marks both patches.
    /// </summary>
    public void Enqueue(Rectangle latticeBounds)
    {
        if (latticeBounds.Width <= 0 || latticeBounds.Height <= 0)
        {
            return;
        }

        foreach (var column in PatchesOverlapping(latticeBounds.X, latticeBounds.Right, _patchColumns))
        {
            foreach (var row in PatchesOverlapping(latticeBounds.Y, latticeBounds.Bottom, _patchRows))
            {
                _dirty.Add(new TerrainPatchCoordinate(column, row));
            }
        }
    }

    /// <summary>
    /// Removes up to <paramref name="budget"/> entries, nearest to <paramref name="cameraPosition"/> first.
    /// </summary>
    public IReadOnlyList<TerrainPatchCoordinate> Drain(Vector3 cameraPosition, int budget)
    {
        if (budget <= 0 || _dirty.Count == 0)
        {
            return Array.Empty<TerrainPatchCoordinate>();
        }

        var camera = new Vector2(cameraPosition.X, cameraPosition.Y);
        var drained = _dirty
            .OrderBy(coordinate => Vector2.DistanceSquared(CentreOf(coordinate), camera))
            .ThenBy(coordinate => coordinate.Y)
            .ThenBy(coordinate => coordinate.X)
            .Take(budget)
            .ToArray();

        foreach (var coordinate in drained)
        {
            _dirty.Remove(coordinate);
        }

        return drained;
    }

    public void Clear() => _dirty.Clear();

    /// <summary>
    /// Lattice range of the patch's vertices, clipped to the lattice.
    /// </summary>
    public Rectangle LatticeBounds(TerrainPatchCoordinate coordinate)
    {
        var x = coordinate.X * TilesPerPatch;
        var y = coordinate.Y * TilesPerPatch;

        return new Rectangle(
            x,
            y,
            Math.Min(Terrain.PatchSize, _latticeWidth - x),
            Math.Min(Terrain.PatchSize, _latticeHeight - y));
    }

    private Vector2 CentreOf(TerrainPatchCoordinate coordinate)
    {
        var lattice = new Vector2(
            coordinate.X * TilesPerPatch + (Terrain.PatchSize / 2),
            coordinate.Y * TilesPerPatch + (Terrain.PatchSize / 2));

        return (lattice - new Vector2(_borderWidth)) * _horizontalScale;
    }

    private static int PatchCount(int latticeCount) => (latticeCount - 1 + TilesPerPatch - 1) / TilesPerPatch;

    private static IEnumerable<int> PatchesOverlapping(int start, int end, int patchCount)
    {
        var first = Math.Max(0, (start / TilesPerPatch) - 1);
        var last = Math.Min(patchCount - 1, (end - 1) / TilesPerPatch);

        for (var patch = first; patch <= last; patch++)
        {
            if ((patch * TilesPerPatch) + Terrain.PatchSize > start)
            {
                yield return patch;
            }
        }
    }
}
