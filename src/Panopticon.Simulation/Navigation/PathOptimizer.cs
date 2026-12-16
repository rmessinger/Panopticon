using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Navigation;

public static class PathOptimizer
{
    public static bool EnablePathSmoothing { get; set; } = true;

    public static void RemoveRedundantNodes(List<Node> nodes)
    {
        var prevDirX = 0;
        var prevDirY = 0;

        for (var i = nodes.Count - 1; i > 0; i--)
        {
            var dirX = nodes[i].X - nodes[i - 1].X;
            var dirY = nodes[i].Y - nodes[i - 1].Y;

            if (dirX == prevDirX && dirY == prevDirY)
            {
                nodes.RemoveAt(i);
            }

            prevDirX = dirX;
            prevDirY = dirY;
        }
    }

    public static void SmoothPath(List<Node> nodes, Graph graph)
    {
        if (!EnablePathSmoothing)
        {
            return;
        }

        var currentStartIndex = 0;

        while (currentStartIndex < nodes.Count - 2)
        {
            var currentEndIndex = currentStartIndex + 2;
            while (currentEndIndex < nodes.Count)
            {
                if (IsDirectLinePassable(nodes[currentStartIndex], nodes[currentEndIndex], graph))
                {
                    nodes.RemoveAt(currentStartIndex + 1);
                }
                else
                {
                    currentStartIndex++;
                    break;
                }
            }
        }
    }

    // WI-N11-01: world-position variant for legs that start or end off the node lattice
    // (live unit positions, sidestep and detour splice points). Mirrors the node walk,
    // including its skip of the start cell: a unit already standing on an impassable cell
    // can still plan its way off it.
    internal static bool IsDirectLinePassable(Navigation navigation, Vector2 start, Vector2 end)
    {
        var startNode = navigation.GetNodeAt(new Vector3(start, 0.0f));
        var endNode = navigation.GetNodeAt(new Vector3(end, 0.0f));
        if (startNode == null || endNode == null || !endNode.IsPassable)
        {
            return false;
        }

        // WP1175: the callers pass live positions, so walk the true segment between them
        // instead of the endpoint cells' corner points.
        var startLattice = navigation.GetLatticePosition(start);
        var endLattice = navigation.GetLatticePosition(end);
        return CrossesOnlyPassableCells(navigation.Graph, startLattice.X, startLattice.Y, endLattice.X, endLattice.Y);
    }

    // WI-N7-02: shared with OffsetRouteValidator for offset retrace validation.
    internal static bool IsDirectLinePassable(Node start, Node end, Graph graph) =>
        CrossesOnlyPassableCells(graph, start.X, start.Y, end.X, end.Y);

    // WP1175: walks every cell the continuous segment crosses instead of rasterizing node
    // centres. Cell membership follows the navigation lookup (HeightMap.GetTilePositionOrNull):
    // cell (x, y) is the half-open square [x, x+1) x [y, y+1) over its lattice point, so the
    // walk compares exact lattice-line crossings in double arithmetic (no division). The start
    // cell stays exempt and the end cell is never reported as blocking, matching the caller
    // contracts; off-graph cells are impassable.
    private static bool CrossesOnlyPassableCells(Graph graph, double startX, double startY, double endX, double endY)
    {
        var deltaX = endX - startX;
        var deltaY = endY - startY;
        if (deltaX == 0 && deltaY == 0)
        {
            return true;
        }

        // Both endpoints inside one cell: the cell square is convex, so the whole segment
        // stays inside the exempt start and end cell.
        if ((int)startX == (int)endX && (int)startY == (int)endY)
        {
            return true;
        }

        var stepX = deltaX > 0 ? 1 : deltaX < 0 ? -1 : 0;
        var stepY = deltaY > 0 ? 1 : deltaY < 0 ? -1 : 0;
        var lengthX = Math.Abs(deltaX);
        var lengthY = Math.Abs(deltaY);
        var endCellX = (int)endX;
        var endCellY = (int)endY;
        var cellX = (int)startX;
        var cellY = (int)startY;

        while (true)
        {
            var nextLineX = stepX > 0 ? cellX + 1 : cellX;
            var nextLineY = stepY > 0 ? cellY + 1 : cellY;
            var crossingX = stepX == 0 ? double.PositiveInfinity : Math.Abs(nextLineX - startX) * lengthY;
            var crossingY = stepY == 0 ? double.PositiveInfinity : Math.Abs(nextLineY - startY) * lengthX;

            if (crossingX < crossingY)
            {
                cellX += stepX;
            }
            else if (crossingY < crossingX)
            {
                cellY += stepY;
            }
            else
            {
                // Corner pass: the lookup puts a lattice corner in exactly one cell, its own,
                // so the segment visits that cell and the one it enters next and nothing
                // else. Cutting between two blocked diagonal neighbours therefore stays
                // allowed, as it is for the search's diagonal moves. When the corner is the
                // end cell the end point is that corner, so nothing is entered past it.
                if (nextLineX == endCellX && nextLineY == endCellY)
                {
                    return true;
                }

                var enteredX = cellX + stepX;
                var enteredY = cellY + stepY;

                // The corner's own cell is a distinct cell only for mixed-sign directions;
                // otherwise it is the cell being left (already checked or the exempt start
                // cell) or the entered cell below.
                var cornerIsDistinct = (nextLineX != cellX || nextLineY != cellY)
                    && (nextLineX != enteredX || nextLineY != enteredY);
                if (cornerIsDistinct && !IsCellPassable(graph, nextLineX, nextLineY))
                {
                    return false;
                }

                cellX = enteredX;
                cellY = enteredY;
            }

            if (cellX == endCellX && cellY == endCellY)
            {
                return true;
            }

            if (!IsCellPassable(graph, cellX, cellY))
            {
                return false;
            }
        }
    }

    private static bool IsCellPassable(Graph graph, int x, int y) =>
        graph.TryGetNode(x, y, out var node) && node.IsPassable;
}
