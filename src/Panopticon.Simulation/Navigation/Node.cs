using System;
using System.Collections.Generic;
using Priority_Queue;

namespace Panopticon.Navigation;

[Flags]
public enum Passability
{
    Impassable,
    Passable,
    ImpassableForTeams,
    ImpassableForAir,
}

public class Node : FastPriorityQueueNode
{
    private const int CardinalDirCost = 10;
    // A very accurate appoximation for sqrt(2) * 10
    private const int DiagonalDirCost = 14;

    private readonly Graph _graph;
    public Passability Passability { get; set; }
    public int X { get; }
    public int Y { get; }

    public int ShortestKnownDistance;
    public Node CameFrom;

    // WI-N1-01: set to the owning graph's current search generation when the node is expanded;
    // replaces the per-search visited HashSet.
    internal long SearchGeneration;

    internal Node(Graph graph, int x, int y)
    {
        X = x;
        Y = y;
        _graph = graph;
        Passability = Passability.Passable;
    }

    internal bool IsPassable => Passability == Passability.Passable;

    // Diagonal distance heuristic (http://theory.stanford.edu/~amitp/GameProgramming/Heuristics.html)
    // Integer variant inspired by this comment: https://stackoverflow.com/a/32635858
    internal int EstimateDistance(Node target)
    {
        var dx = Math.Abs(X - target.X);
        var dy = Math.Abs(Y - target.Y);
        return CardinalDirCost * (dx + dy) + (DiagonalDirCost - 2 * CardinalDirCost) * Math.Min(dx, dy);
    }

    internal void GetAdjacentNodes(List<(Node, int)> adjacentNodes, Passability requiredPassability = Passability.Passable)
    {
        foreach (var (step, chordCell, cost) in Neighbours)
        {
            // WP1177: a mixed-sign diagonal's chord runs through a third cell, so the search
            // requires that cell to be passable, mirroring PathOptimizer.IsDirectLinePassable.
            // Same-sign diagonals only touch their start and end cells and cardinals stay on
            // one lattice line, so their (0,0) chord offset skips the extra check.
            if (_graph.TryGetNode(X + step.X, Y + step.Y, out var node)
                && node.Passability.HasFlag(requiredPassability)
                && ChordCellPassable(X, Y, chordCell, requiredPassability))
            {
                adjacentNodes.Add((node, cost));
            }
        }
    }

    private bool ChordCellPassable(int x, int y, (int X, int Y) chordCell, Passability requiredPassability) =>
        chordCell == (0, 0)
        || (_graph.TryGetNode(x + chordCell.X, y + chordCell.Y, out var node)
            && node.Passability.HasFlag(requiredPassability));

    private static readonly ((int X, int Y) Step, (int X, int Y) ChordCell, int Cost)[] Neighbours = {
        // Top
        ((0, -1), (0, 0), CardinalDirCost),
        // Top left
        ((-1, -1), (0, 0), DiagonalDirCost),
        // Left
        ((-1, 0), (0, 0), CardinalDirCost),
        // Bottom left: chord cell (X-1, Y)
        ((-1, 1), (-1, 0), DiagonalDirCost),
        // Bottom
        ((0, 1), (0, 0), CardinalDirCost),
        // Bottom right
        ((1, 1), (0, 0), DiagonalDirCost),
        // Right
        ((1, 0), (0, 0), CardinalDirCost),
        // Top right: chord cell (X, Y-1)
        ((1, -1), (0, -1), DiagonalDirCost)
    };
}
