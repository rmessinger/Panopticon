using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Data.Map;
using Panopticon.Mathematics;
using Panopticon.Mods.Generals;
using Panopticon.Navigation;
using Panopticon.Terrain;
using Xunit;
using NavigationClass = Panopticon.Navigation.Navigation;

namespace Panopticon.Tests.Navigation;

// WP1177: Graph.Search must refuse mixed-sign diagonal steps whose chord crosses an
// impassable cell, matching PathOptimizer.IsDirectLinePassable.
// Run: dotnet test test/Panopticon.Simulation.Tests --filter "FullyQualifiedName~GraphDiagonalStepTests"
[Collection("Navigation")]
public class GraphDiagonalStepTests
{
    // A diagonal step from (5,5) to (6,4) runs its chord through the blocked cell (5,4);
    // the search must take the two cardinal steps around it instead. Search returns the
    // route without the start node, so the exact sequence is [(6,5),(6,4)].
    [Fact]
    public void Search_RefusesAPlusMinusDiagonalStepThroughABlockedCell()
    {
        var graph = new Graph(9, 9);
        graph.GetNode(5, 4).Passability = Passability.Impassable;

        var result = graph.Search(graph.GetNode(5, 5), graph.GetNode(6, 4));

        Assert.NotNull(result);
        Assert.Equal(new[] { (6, 5), (6, 4) }, result.Select(node => (node.X, node.Y)));
    }

    // The mirrored step (5,5) to (4,6) runs through the blocked cell (4,5).
    [Fact]
    public void Search_RefusesAMinusPlusDiagonalStepThroughABlockedCell()
    {
        var graph = new Graph(9, 9);
        graph.GetNode(4, 5).Passability = Passability.Impassable;

        var result = graph.Search(graph.GetNode(5, 5), graph.GetNode(4, 6));

        Assert.NotNull(result);
        Assert.Equal(new[] { (5, 6), (4, 6) }, result.Select(node => (node.X, node.Y)));
    }

    // The refusal is a property of the step, not of the travel direction.
    [Fact]
    public void Search_RefusesTheBlockedChordInBothTravelDirections()
    {
        var down = new Graph(9, 9);
        down.GetNode(5, 4).Passability = Passability.Impassable;

        var downResult = down.Search(down.GetNode(6, 4), down.GetNode(5, 5));
        Assert.NotNull(downResult);
        Assert.Equal(new[] { (6, 5), (5, 5) }, downResult.Select(node => (node.X, node.Y)));

        var up = new Graph(9, 9);
        up.GetNode(4, 5).Passability = Passability.Impassable;

        var upResult = up.Search(up.GetNode(4, 6), up.GetNode(5, 5));
        Assert.NotNull(upResult);
        Assert.Equal(new[] { (5, 6), (5, 5) }, upResult.Select(node => (node.X, node.Y)));
    }

    // WP1177 keeps the corner cut the smoothing walk allows: a same-sign diagonal only
    // touches its start and end cells, so blocked side cells must not split it. Search
    // returns the route without the start node.
    [Fact]
    public void Search_KeepsSameSignDiagonalStepsBetweenBlockedSideCells()
    {
        var cut = new Graph(9, 9);
        cut.GetNode(6, 5).Passability = Passability.Impassable;
        cut.GetNode(5, 6).Passability = Passability.Impassable;

        var cutResult = cut.Search(cut.GetNode(5, 5), cut.GetNode(6, 6));
        Assert.NotNull(cutResult);
        Assert.Equal(new[] { (6, 6) }, cutResult.Select(node => (node.X, node.Y)));

        var mirrored = new Graph(9, 9);
        mirrored.GetNode(4, 5).Passability = Passability.Impassable;
        mirrored.GetNode(5, 4).Passability = Passability.Impassable;

        var mirroredResult = mirrored.Search(mirrored.GetNode(5, 5), mirrored.GetNode(4, 4));
        Assert.NotNull(mirroredResult);
        Assert.Equal(new[] { (4, 4) }, mirroredResult.Select(node => (node.X, node.Y)));
    }

    // WP1177: the adjacency rule and the smoothing walk must agree on every 3x3
    // neighbourhood shape: interior, corner and edge centres, both centre passabilities,
    // all 256 ring assignments and all 4 diagonal steps. Off-graph diagonal targets have no
    // node on either side and are skipped.
    [Fact]
    public void DiagonalAdjacencyAgreesWithIsDirectLinePassable()
    {
        var graph = new Graph(7, 7);
        var failures = new List<string>();

        foreach (var (cx, cy) in new[] { (3, 3), (0, 0), (0, 3), (6, 6) })
        {
            var centre = graph.GetNode(cx, cy);
            foreach (var centrePassability in new[] { Passability.Passable, Passability.Impassable })
            {
                centre.Passability = centrePassability;

                for (var mask = 0; mask < 256; mask++)
                {
                    var blocked = new List<string>();
                    for (var i = 0; i < RingOffsets.Length; i++)
                    {
                        var (ox, oy) = RingOffsets[i];
                        if (!graph.TryGetNode(cx + ox, cy + oy, out var ringNode))
                        {
                            continue;
                        }

                        var passable = (mask & (1 << i)) != 0;
                        ringNode.Passability = passable ? Passability.Passable : Passability.Impassable;
                        if (!passable)
                        {
                            blocked.Add($"({cx + ox},{cy + oy})");
                        }
                    }

                    var adjacent = new List<(Node Node, int Cost)>();
                    centre.GetAdjacentNodes(adjacent);

                    foreach (var (dx, dy) in DiagonalSteps)
                    {
                        if (!graph.TryGetNode(cx + dx, cy + dy, out var target))
                        {
                            continue;
                        }

                        var expected = target.IsPassable && PathOptimizer.IsDirectLinePassable(centre, target, graph);
                        var actual = adjacent.Any(pair => pair.Node == target);
                        if (expected != actual)
                        {
                            failures.Add(
                                $"centre ({cx},{cy}) {centrePassability}, step ({dx},{dy}), " +
                                $"target ({target.X},{target.Y}) {(target.IsPassable ? "passable" : "impassable")}, " +
                                $"blocked ring cells [{string.Join(", ", blocked)}]: " +
                                $"expected {(expected ? "adjacent" : "not adjacent")} but was {(actual ? "adjacent" : "not adjacent")}");
                        }
                    }
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    // WP1177: region labels flood fill through GetAdjacentNodes, so two cells touching only
    // across a blocked chord cell must land in different regions.
    [Fact]
    public void Regions_SplitWhereAMixedSignDiagonalCrossesABlockedCell()
    {
        var split = new Graph(5, 5);
        FillImpassable(split);
        split.GetNode(1, 1).Passability = Passability.Passable;
        split.GetNode(2, 0).Passability = Passability.Passable;

        Assert.False(split.Regions.SameRegion(split.GetNode(1, 1), split.GetNode(2, 0)));

        var connected = new Graph(5, 5);
        FillImpassable(connected);
        connected.GetNode(1, 1).Passability = Passability.Passable;
        connected.GetNode(2, 2).Passability = Passability.Passable;

        Assert.True(connected.Regions.SameRegion(connected.GetNode(1, 1), connected.GetNode(2, 2)));
    }

    // WP1177: the returned route (which excludes the start node) must detour through the
    // cardinal cell (10,5) instead of taking the refused mixed-sign diagonal across the
    // blocked chord cell (9,4), and every leg must pass the smoothing walk.
    [Fact]
    public void CalculatePath_RoutesAroundABlockedChordCell()
    {
        var tiles = BlendTileData.Create(16, 16, GeneralsMapDefaults.DefaultTextureName);
        var heightMap = new HeightMap(HeightMapData.Create(0, new ushort[16, 16]));
        var navigation = new NavigationClass(tiles, heightMap);
        navigation.Graph.GetNode(9, 4).Passability = Passability.Impassable;

        var start = heightMap.GetPosition(9, 5);
        var end = heightMap.GetPosition(10, 4);
        var path = navigation.CalculatePath(start, end, out var endIsPassable);

        Assert.True(endIsPassable);
        Assert.Equal(2, path.Count);
        Assert.Equal(heightMap.GetPosition(10, 5), path[0]);
        Assert.Equal(end, path[1]);
        Assert.True(
            PathOptimizer.IsDirectLinePassable(navigation, start.Vector2XY(), path[0].Vector2XY()),
            $"leg start -> ({path[0]}) crosses impassable cells");
        Assert.True(
            PathOptimizer.IsDirectLinePassable(navigation, path[0].Vector2XY(), path[1].Vector2XY()),
            $"leg ({path[0]}) -> ({path[1]}) crosses impassable cells");
        Assert.False(PathOptimizer.IsDirectLinePassable(navigation, start.Vector2XY(), end.Vector2XY()));
    }

    private static void FillImpassable(Graph graph)
    {
        for (var y = 0; y < graph.Height; y++)
        {
            for (var x = 0; x < graph.Width; x++)
            {
                graph.GetNode(x, y).Passability = Passability.Impassable;
            }
        }
    }

    private static readonly (int X, int Y)[] DiagonalSteps =
    {
        (1, 1),
        (1, -1),
        (-1, 1),
        (-1, -1)
    };

    private static readonly (int X, int Y)[] RingOffsets =
    {
        (-1, -1),
        (-1, 0),
        (-1, 1),
        (0, -1),
        (0, 1),
        (1, -1),
        (1, 0),
        (1, 1)
    };
}
