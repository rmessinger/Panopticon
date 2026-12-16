using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.Navigation;
using Xunit;

namespace Panopticon.Tests.Navigation;

// WP1175 guardrail over the real deepdivide grid: a consecutive smoothed pair that is not a
// consecutive raw pair is a smoothing shortcut, and every cell such a chord crosses must be
// passable. Smoothing itself cannot repair a search-owned raw step whose chord crosses an
// impassable cell, so raw pairs are excluded from the check.
public class PathEqualityCorpusChordTests
{
    [Fact]
    public void SmoothedShortcutsNeverCrossAnImpassableCell()
    {
        // The smoothing toggle is process-global; a parallel test may have switched it off,
        // in which case SmoothPath removes nothing and there are no shortcuts to check.
        if (!PathOptimizer.EnablePathSmoothing)
        {
            return;
        }

        var fixturePath = Path.Combine(Environment.CurrentDirectory, "Navigation", "PathEqualityCorpus.json");
        var fixture = PathEqualityCorpus.Load(fixturePath);
        var graph = PathEqualityCorpus.BuildGraph(fixture);

        foreach (var pathCase in fixture.Cases)
        {
            if (!pathCase.Reachable)
            {
                continue;
            }

            var startNode = graph.GetNode(pathCase.StartX, pathCase.StartY);
            var endNode = graph.GetNode(pathCase.EndX, pathCase.EndY);
            var raw = graph.Search(startNode, endNode);
            PathOptimizer.RemoveRedundantNodes(raw);
            var rawPairs = CollectConsecutivePairs(raw);

            var smoothed = new List<Node>(raw);
            PathOptimizer.SmoothPath(smoothed, graph);

            for (var i = 0; i + 1 < smoothed.Count; i++)
            {
                var start = smoothed[i];
                var end = smoothed[i + 1];
                if (rawPairs.Contains((start.X, start.Y, end.X, end.Y)))
                {
                    continue;
                }

                foreach (var cell in DirectLineReference.CrossedCells(start.X, start.Y, end.X, end.Y))
                {
                    Assert.True(
                        graph.TryGetNode(cell.X, cell.Y, out var node) && node.IsPassable,
                        $"{pathCase.Name}: shortcut ({start.X},{start.Y})->({end.X},{end.Y}) crosses impassable cell ({cell.X},{cell.Y}).");
                }
            }
        }
    }

    private static HashSet<(int StartX, int StartY, int EndX, int EndY)> CollectConsecutivePairs(List<Node> nodes)
    {
        var pairs = new HashSet<(int, int, int, int)>();
        for (var i = 0; i + 1 < nodes.Count; i++)
        {
            pairs.Add((nodes[i].X, nodes[i].Y, nodes[i + 1].X, nodes[i + 1].Y));
        }

        return pairs;
    }
}
