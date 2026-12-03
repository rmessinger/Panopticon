using System;
using System.Collections.Generic;
using Panopticon.Geospatial.Grid;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Bilinear sample of a package height lattice. Node indices address <c>elevations[I, J]</c>; <c>GameZ</c> is in game units.</summary>
public sealed record SedanPackageProofGridSample(
    string SiteId,
    double GameX,
    double GameY,
    double GridX,
    double GridY,
    int ChunkX,
    int ChunkY,
    int I0,
    int J0,
    int I1,
    int J1,
    double FractionX,
    double FractionY,
    double GameZ,
    bool CrossesChunkSeam,
    bool TouchesMapEdge);

/// <summary>Budget A result: restored metres against the frozen LiDAR truth, under the 1.0 m engineering limit.</summary>
public sealed record SedanPackageProofBudgetA(string SiteId, double TruthMeters, double GridGameZ, double RestoredMeters, double ResidualMeters, bool Passed);

/// <summary>Budget B result: package height against the engine-side grid height, under one height quantum.</summary>
public sealed record SedanPackageProofBudgetB(string SiteId, double PayloadGameZ, double GridGameZ, double ResidualGameUnits, bool Passed);

/// <summary>A lattice cell addressed by index I (game X axis) and J (game Y axis).</summary>
public readonly record struct SedanPackageProofCell(int I, int J);

/// <summary>
/// Cell-level comparison of two height lattices. <see cref="OutsideFootprint"/> and <see cref="InsideProtected"/>
/// list changed cells in row-major order (I outer, J inner); <see cref="MaxDeltaUnits"/> spans the whole lattice.
/// </summary>
public sealed record SedanPackageProofGridDiff(int ChangedCellCount, int MaxDeltaUnits, IReadOnlyList<SedanPackageProofCell> OutsideFootprint, IReadOnlyList<SedanPackageProofCell> InsideProtected);

/// <summary>
/// Height-lattice mathematics for the Sedan package proof. Lattice indices include the border; the package path
/// applies no crop offset, so grid coordinate = game coordinate / <see cref="NodeSpacingGameUnits"/> + border width.
/// Measures bilinear interpolation of stored 16-bit heights only; it does not compare terrain between nodes.
/// </summary>
public static class SedanPackageProofGrid
{
    /// <summary>One legacy height quantum in game units, which is also one 16-bit height step; equals <see cref="SedanProofBudgets.BudgetBLimitGameUnits"/>.</summary>
    public const double HeightQuantumGameUnits = 0.0390625d;

    /// <summary>Lattice spacing in game units, equal to <see cref="ChunkLayout.SampleSpacingGameUnits"/>.</summary>
    public const double NodeSpacingGameUnits = ChunkLayout.SampleSpacingGameUnits;

    /// <summary>Samples the lattice at a game position; nodes clamp to the grid and the seam and edge flags describe the four used nodes.</summary>
    public static SedanPackageProofGridSample SampleBilinear(ushort[,] elevations, int borderWidth, string siteId, double gameX, double gameY)
    {
        ArgumentNullException.ThrowIfNull(elevations);
        ArgumentNullException.ThrowIfNull(siteId);
        ArgumentOutOfRangeException.ThrowIfNegative(borderWidth);

        var width = elevations.GetLength(0);
        var height = elevations.GetLength(1);

        if (width == 0 || height == 0)
        {
            throw new ArgumentException("The elevation lattice is empty.", nameof(elevations));
        }

        var gridX = (gameX / NodeSpacingGameUnits) + borderWidth;
        var gridY = (gameY / NodeSpacingGameUnits) + borderWidth;
        var (i0, i1, fractionX) = AxisNodes(gridX, width);
        var (j0, j1, fractionY) = AxisNodes(gridY, height);

        var atJ0Low = elevations[i0, j0] * HeightQuantumGameUnits;
        var atJ0High = elevations[i1, j0] * HeightQuantumGameUnits;
        var atJ1Low = elevations[i0, j1] * HeightQuantumGameUnits;
        var atJ1High = elevations[i1, j1] * HeightQuantumGameUnits;
        var alongJ0 = (atJ0Low * (1d - fractionX)) + (atJ0High * fractionX);
        var alongJ1 = (atJ1Low * (1d - fractionX)) + (atJ1High * fractionX);
        var gameZ = (alongJ0 * (1d - fractionY)) + (alongJ1 * fractionY);

        return new SedanPackageProofGridSample(
            siteId,
            gameX,
            gameY,
            gridX,
            gridY,
            (int)Math.Floor(gameX / ChunkLayout.ChunkSpanGameUnits),
            (int)Math.Floor(gameY / ChunkLayout.ChunkSpanGameUnits),
            i0,
            j0,
            i1,
            j1,
            fractionX,
            fractionY,
            gameZ,
            ChunkIndexOf(i0) != ChunkIndexOf(i1) || ChunkIndexOf(j0) != ChunkIndexOf(j1),
            IsEdge(i0, width) || IsEdge(i1, width) || IsEdge(j0, height) || IsEdge(j1, height));
    }

    /// <summary>Budget A for one site: the residual of the restored metres against the frozen truth, compared with <see cref="SedanProofBudgets.EngineeringLimitMeters"/>.</summary>
    public static SedanPackageProofBudgetA BudgetA(string siteId, double truthMeters, double gridGameZ, double verticalOriginMeters, double metersPerGameUnit, double verticalExaggeration)
    {
        ArgumentNullException.ThrowIfNull(siteId);

        var residual = SedanProofBudgets.BudgetAResidualMeters(verticalOriginMeters, gridGameZ, truthMeters, metersPerGameUnit, verticalExaggeration);
        var restored = SedanProofBudgets.RestoredEngineMeters(verticalOriginMeters, gridGameZ, 0d, metersPerGameUnit, verticalExaggeration);

        return new SedanPackageProofBudgetA(siteId, truthMeters, gridGameZ, restored, residual, residual <= SedanProofBudgets.EngineeringLimitMeters);
    }

    /// <summary>Budget B for one site: the package height against the grid height, compared with <see cref="SedanProofBudgets.BudgetBLimitGameUnits"/>; the package path applies no crop minimum.</summary>
    public static SedanPackageProofBudgetB BudgetB(string siteId, double payloadGameZ, double gridGameZ)
    {
        ArgumentNullException.ThrowIfNull(siteId);

        var residual = SedanProofBudgets.BudgetBResidualGameUnits(gridGameZ, payloadGameZ, 0d);

        return new SedanPackageProofBudgetB(siteId, payloadGameZ, gridGameZ, residual, residual <= SedanProofBudgets.BudgetBLimitGameUnits);
    }

    /// <summary>The floored grid cell containing a game position, not clamped to the grid.</summary>
    public static SedanPackageProofCell CellOf(double gameX, double gameY, int borderWidth)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(borderWidth);

        return new SedanPackageProofCell(
            (int)Math.Floor((gameX / NodeSpacingGameUnits) + borderWidth),
            (int)Math.Floor((gameY / NodeSpacingGameUnits) + borderWidth));
    }

    /// <summary>Cells within <paramref name="radiusCells"/> (Chebyshev) of any bilinear node of each anchor, clamped to the grid.</summary>
    public static IReadOnlySet<SedanPackageProofCell> ProtectedCells(IEnumerable<(double GameX, double GameY)> anchors, int borderWidth, int radiusCells, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentOutOfRangeException.ThrowIfNegative(borderWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(radiusCells);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var protectedCells = new HashSet<SedanPackageProofCell>();

        foreach (var (gameX, gameY) in anchors)
        {
            var (i0, i1, _) = AxisNodes((gameX / NodeSpacingGameUnits) + borderWidth, width);
            var (j0, j1, _) = AxisNodes((gameY / NodeSpacingGameUnits) + borderWidth, height);
            var nodes = new[]
            {
                new SedanPackageProofCell(i0, j0),
                new SedanPackageProofCell(i1, j0),
                new SedanPackageProofCell(i0, j1),
                new SedanPackageProofCell(i1, j1),
            };

            foreach (var node in nodes)
            {
                protectedCells.UnionWith(Footprint(node, radiusCells, width, height));
            }
        }

        return protectedCells;
    }

    /// <summary>Every cell within <paramref name="radiusCells"/> (Chebyshev) of <paramref name="centre"/>, clamped to the grid.</summary>
    public static IReadOnlySet<SedanPackageProofCell> Footprint(SedanPackageProofCell centre, int radiusCells, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(radiusCells);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var cells = new HashSet<SedanPackageProofCell>();
        var minI = Math.Max(0, centre.I - radiusCells);
        var maxI = Math.Min(width - 1, centre.I + radiusCells);
        var minJ = Math.Max(0, centre.J - radiusCells);
        var maxJ = Math.Min(height - 1, centre.J + radiusCells);

        for (var i = minI; i <= maxI; i++)
        {
            for (var j = minJ; j <= maxJ; j++)
            {
                cells.Add(new SedanPackageProofCell(i, j));
            }
        }

        return cells;
    }

    /// <summary>
    /// Compares two lattices of equal dimensions. Reports the changed cells outside <paramref name="footprint"/> and
    /// inside <paramref name="protectedCells"/>, and the largest absolute change over the whole lattice.
    /// </summary>
    public static SedanPackageProofGridDiff Diff(ushort[,] before, ushort[,] after, IReadOnlySet<SedanPackageProofCell> footprint, IReadOnlySet<SedanPackageProofCell> protectedCells)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(footprint);
        ArgumentNullException.ThrowIfNull(protectedCells);

        if (before.GetLength(0) != after.GetLength(0) || before.GetLength(1) != after.GetLength(1))
        {
            throw new ArgumentException("The before and after lattices have different dimensions.", nameof(after));
        }

        var changedCount = 0;
        var maxDelta = 0;
        var outside = new List<SedanPackageProofCell>();
        var inside = new List<SedanPackageProofCell>();

        for (var i = 0; i < before.GetLength(0); i++)
        {
            for (var j = 0; j < before.GetLength(1); j++)
            {
                var delta = Math.Abs((int)after[i, j] - before[i, j]);

                if (delta == 0)
                {
                    continue;
                }

                changedCount++;
                maxDelta = Math.Max(maxDelta, delta);

                var cell = new SedanPackageProofCell(i, j);

                if (!footprint.Contains(cell))
                {
                    outside.Add(cell);
                }

                if (protectedCells.Contains(cell))
                {
                    inside.Add(cell);
                }
            }
        }

        return new SedanPackageProofGridDiff(changedCount, maxDelta, outside, inside);
    }

    /// <summary>Floors a grid coordinate and clamps the lower node to the axis; the upper node is the next node, clamped; the fraction is the clamped remainder.</summary>
    private static (int Lower, int Upper, double Fraction) AxisNodes(double gridCoordinate, int count)
    {
        var lower = (int)Math.Clamp(Math.Floor(gridCoordinate), 0d, count - 1d);
        var upper = Math.Min(lower + 1, count - 1);
        var fraction = Math.Clamp(gridCoordinate - lower, 0d, 1d);

        return (lower, upper, fraction);
    }

    /// <summary>Chunks tile the lattice with one shared edge node, so a node index maps to the chunk whose interval starts at or before it.</summary>
    private static int ChunkIndexOf(int nodeIndex)
    {
        return nodeIndex / ChunkLayout.IntervalsPerChunk;
    }

    private static bool IsEdge(int index, int count)
    {
        return index == 0 || index == count - 1;
    }
}
