#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Mathematics;

namespace Panopticon.Terrain.Cdlod;

/// <summary>
/// Patch-granularity mask of the lattice cells that drape footprints (overlays, roads, water) touch.
/// A cell spans <see cref="TerrainPatchGeometry.Intervals"/> lattice intervals, so every CDLOD node
/// covers whole cells. Footprints are padded by one lattice point before marking.
/// </summary>
internal sealed class CdlodDrapeCoverage
{
    internal const float DrapeErrorScale = 64f;

    private const int CellIntervals = TerrainPatchGeometry.Intervals;

    private readonly int _cellsX;
    private readonly int _cellsY;

    // Summed-area table of marked cells. Entry (x, y) counts marked cells with index below (x, y).
    private readonly int[] _prefix;

    public static CdlodDrapeCoverage Empty { get; } = new(0, 0, Array.Empty<int>());

    private CdlodDrapeCoverage(int cellsX, int cellsY, int[] prefix)
    {
        _cellsX = cellsX;
        _cellsY = cellsY;
        _prefix = prefix;
        IsEmpty = prefix.Length == 0 || prefix[^1] == 0;
    }

    public bool IsEmpty { get; }

    /// <summary>Builds the mask from lattice-space footprints. Footprints outside the lattice are ignored.</summary>
    public static CdlodDrapeCoverage Create(int latticeWidth, int latticeHeight, IEnumerable<RectangleF> latticeFootprints)
    {
        ArgumentNullException.ThrowIfNull(latticeFootprints);
        ArgumentOutOfRangeException.ThrowIfLessThan(latticeWidth, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(latticeHeight, 2);

        var cellsX = ((latticeWidth - 1) / CellIntervals) + 1;
        var cellsY = ((latticeHeight - 1) / CellIntervals) + 1;
        var stride = cellsX + 1;

        // Difference array: each footprint is four writes, then one pass turns it into per-cell counts.
        var counts = new int[stride * (cellsY + 1)];
        var anyMarked = false;
        foreach (var footprint in latticeFootprints)
        {
            if (!TryPaddedCellRange(footprint, latticeWidth, latticeHeight, out var x0, out var x1, out var y0, out var y1))
            {
                continue;
            }

            anyMarked = true;
            counts[(y0 * stride) + x0]++;
            counts[(y0 * stride) + x1 + 1]--;
            counts[((y1 + 1) * stride) + x0]--;
            counts[((y1 + 1) * stride) + x1 + 1]++;
        }

        if (!anyMarked)
        {
            return Empty;
        }

        for (var y = 0; y < cellsY; y++)
        {
            for (var x = 0; x < cellsX; x++)
            {
                var index = (y * stride) + x;
                var left = x > 0 ? counts[index - 1] : 0;
                var above = y > 0 ? counts[index - stride] : 0;
                var corner = (x > 0 && y > 0) ? counts[index - stride - 1] : 0;
                counts[index] += left + above - corner;
            }
        }

        var prefix = new int[stride * (cellsY + 1)];
        for (var y = 0; y < cellsY; y++)
        {
            for (var x = 0; x < cellsX; x++)
            {
                var marked = counts[(y * stride) + x] > 0 ? 1 : 0;
                prefix[((y + 1) * stride) + x + 1] = marked + prefix[(y * stride) + x + 1] + prefix[((y + 1) * stride) + x] - prefix[(y * stride) + x];
            }
        }

        return new CdlodDrapeCoverage(cellsX, cellsY, prefix);
    }

    /// <summary>
    /// True when any cell touched by the node's lattice points is marked. The extent is the node's
    /// <see cref="CdlodNode.ClippedExtent"/>, whose points run from X to Right - 1 inclusive.
    /// </summary>
    public bool Intersects(Rectangle latticeExtent)
    {
        if (IsEmpty || latticeExtent.Width <= 0 || latticeExtent.Height <= 0)
        {
            return false;
        }

        var x0 = Math.Clamp(latticeExtent.X / CellIntervals, 0, _cellsX - 1);
        var x1 = Math.Clamp((latticeExtent.Right - 1) / CellIntervals, 0, _cellsX - 1);
        var y0 = Math.Clamp(latticeExtent.Y / CellIntervals, 0, _cellsY - 1);
        var y1 = Math.Clamp((latticeExtent.Bottom - 1) / CellIntervals, 0, _cellsY - 1);

        var stride = _cellsX + 1;
        var total = _prefix[((y1 + 1) * stride) + x1 + 1]
            - _prefix[((y1 + 1) * stride) + x0]
            - _prefix[(y0 * stride) + x1 + 1]
            + _prefix[(y0 * stride) + x0];

        return total > 0;
    }

    private static bool TryPaddedCellRange(
        RectangleF footprint,
        int latticeWidth,
        int latticeHeight,
        out int x0,
        out int x1,
        out int y0,
        out int y1)
    {
        x0 = x1 = y0 = y1 = 0;
        if (!TryPointRange(footprint.Left, footprint.Right, latticeWidth, out var pointX0, out var pointX1)
            || !TryPointRange(footprint.Top, footprint.Bottom, latticeHeight, out var pointY0, out var pointY1))
        {
            return false;
        }

        x0 = pointX0 / CellIntervals;
        x1 = pointX1 / CellIntervals;
        y0 = pointY0 / CellIntervals;
        y1 = pointY1 / CellIntervals;
        return true;
    }

    /// <summary>Clamped inclusive point range covered by [min, max] after one lattice point of padding.</summary>
    private static bool TryPointRange(float min, float max, int count, out int first, out int last)
    {
        first = 0;
        last = 0;

        var low = MathF.Min(min, max);
        var high = MathF.Max(min, max);
        if (!float.IsFinite(low) || !float.IsFinite(high))
        {
            return false;
        }

        var paddedLow = MathF.Floor(low) - 1f;
        var paddedHigh = MathF.Ceiling(high) + 1f;
        if (paddedHigh < 0f || paddedLow > count - 1)
        {
            return false;
        }

        first = (int)MathF.Max(paddedLow, 0f);
        last = (int)MathF.Min(paddedHigh, count - 1);
        return true;
    }
}
