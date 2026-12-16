using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.Navigation;
using Xunit;

namespace Panopticon.Tests.Navigation;

// Every leg of the raw search route and of the smoothed route must cross passable cells only.
// The search refuses mixed-sign diagonal steps through a blocked chord cell (WP1177), so raw
// pairs no longer need the exemption WP1175 gave them; smoothing can only remove nodes.
public class PathEqualityCorpusChordTests
{
    [Fact]
    public void CorpusRoutesNeverCrossAnImpassableCell()
    {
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
            AssertLegsCrossPassableCellsOnly(graph, pathCase.Name, "raw", raw);

            // The smoothing toggle is process-global; a parallel test may have switched it off,
            // in which case SmoothPath removes nothing and there is nothing further to check.
            if (!PathOptimizer.EnablePathSmoothing)
            {
                continue;
            }

            var smoothed = new List<Node>(raw);
            PathOptimizer.SmoothPath(smoothed, graph);
            AssertLegsCrossPassableCellsOnly(graph, pathCase.Name, "smoothed", smoothed);
        }
    }

    private static void AssertLegsCrossPassableCellsOnly(
        Graph graph, string caseName, string kind, List<Node> nodes)
    {
        for (var i = 0; i + 1 < nodes.Count; i++)
        {
            var start = nodes[i];
            var end = nodes[i + 1];
            foreach (var cell in DirectLineReference.CrossedCells(start.X, start.Y, end.X, end.Y))
            {
                Assert.True(
                    graph.TryGetNode(cell.X, cell.Y, out var node) && node.IsPassable,
                    $"{caseName}: {kind} leg ({start.X},{start.Y})->({end.X},{end.Y}) crosses impassable cell ({cell.X},{cell.Y}).");
            }
        }
    }
}
