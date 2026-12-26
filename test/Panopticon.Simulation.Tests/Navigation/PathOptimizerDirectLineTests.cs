using System;
using System.Linq;
using System.Numerics;
using Panopticon.Data.Map;
using Panopticon.Mods.Generals;
using Panopticon.Navigation;
using Panopticon.Terrain;
using Xunit;
using NavigationClass = Panopticon.Navigation.Navigation;

namespace Panopticon.Tests.Navigation;

// WP1175: IsDirectLinePassable must consult every cell the continuous segment crosses, not a
// Bresenham sample of node centres. The old results noted per test are what the previous
// Bresenham walk returned for the same blocked cell.
public class PathOptimizerDirectLineTests
{
    private static Graph CreateGraph(int width, int height) => new(width, height);

    private static void Block(Graph graph, int x, int y)
    {
        graph.GetNode(x, y).Passability = Passability.Impassable;
    }

    private static bool Passable(Graph graph, int startX, int startY, int endX, int endY) =>
        PathOptimizer.IsDirectLinePassable(graph.GetNode(startX, startY), graph.GetNode(endX, endY), graph);

    // Mirrors the AreaPassabilityTests pattern: 16x16 cells, no border, so world position and
    // lattice position map onto each other through HeightMap.HorizontalScale.
    private static NavigationClass CreateNavigation()
    {
        var blendTileData = BlendTileData.Create(16, 16, GeneralsMapDefaults.DefaultTextureName);
        var heightMapData = HeightMapData.Create(0, new ushort[16, 16]);
        var heightMap = new HeightMap(heightMapData);
        return new NavigationClass(blendTileData, heightMap);
    }

    private static Vector2 World(double x, double y) =>
        new((float)x * HeightMap.HorizontalScale, (float)y * HeightMap.HorizontalScale);

    [Fact]
    public void ChordCellOutsideTheBresenhamCellsBlocks()
    {
        var graph = CreateGraph(64, 64);
        Block(graph, 27, 3);

        // The chord passes through cell (27, 3); the Bresenham walk never visits that row
        // there (old: true).
        Assert.False(Passable(graph, 2, 1, 30, 4));
    }

    [Fact]
    public void ChordCellBehindTheBresenhamRowBlocks()
    {
        var graph = CreateGraph(64, 64);
        Block(graph, 8, 1);

        // Same chord, cell one row above the Bresenham samples (old: true).
        Assert.False(Passable(graph, 2, 1, 30, 4));
    }

    [Fact]
    public void CellTheChordNeverEntersDoesNotBlock()
    {
        var first = CreateGraph(64, 64);
        Block(first, 28, 4);

        // (28, 4) is the old walk's cell in that column; the chord itself runs through
        // (28, 3) (old: false).
        Assert.True(Passable(first, 2, 1, 30, 4));

        var second = CreateGraph(64, 64);
        Block(second, 8, 2);

        // The chord runs through row 1 here, never row 2 (old: false).
        Assert.True(Passable(second, 2, 1, 30, 4));
    }

    [Fact]
    public void CornerPassVisitsTheCornerCellAndTheCellEntered()
    {
        // (4,0) -> (0,2) passes exactly through lattice corner (2,1): the lookup owns that
        // corner in cell (2,1), the next cell entered is (1,1), and nothing else is touched.
        var corner = CreateGraph(64, 64);
        Block(corner, 2, 1);
        Assert.False(Passable(corner, 4, 0, 0, 2));

        var before = CreateGraph(64, 64);
        Block(before, 2, 0);
        Assert.False(Passable(before, 4, 0, 0, 2));

        var entered = CreateGraph(64, 64);
        Block(entered, 1, 1);
        Assert.False(Passable(entered, 4, 0, 0, 2));
    }

    [Fact]
    public void CornerPassBetweenDiagonalNeighboursStaysAllowed()
    {
        var first = CreateGraph(64, 64);
        Block(first, 1, 0);
        Assert.True(Passable(first, 4, 0, 0, 2));

        var second = CreateGraph(64, 64);
        Block(second, 6, 5);
        Assert.True(Passable(second, 5, 5, 9, 9));

        var third = CreateGraph(64, 64);
        Block(third, 5, 6);
        Assert.True(Passable(third, 5, 5, 9, 9));

        var fourth = CreateGraph(64, 64);
        Block(fourth, 6, 9);
        Assert.True(Passable(fourth, 5, 9, 9, 5));
    }

    [Fact]
    public void DownRightDiagonalRunsThroughTheCellsBelowItsSteps()
    {
        var belowStart = CreateGraph(64, 64);
        Block(belowStart, 5, 8);
        Assert.False(Passable(belowStart, 5, 9, 9, 5));

        var belowMidpoint = CreateGraph(64, 64);
        Block(belowMidpoint, 6, 7);
        Assert.False(Passable(belowMidpoint, 5, 9, 9, 5));

        var cornerCell = CreateGraph(64, 64);
        Block(cornerCell, 6, 8);
        Assert.False(Passable(cornerCell, 5, 9, 9, 5));
    }

    [Fact]
    public void StartAndEndCellsAreExempt()
    {
        var start = CreateGraph(64, 64);
        Block(start, 2, 1);

        // A unit standing on an impassable cell can still plan off it.
        Assert.True(Passable(start, 2, 1, 30, 4));

        var end = CreateGraph(64, 64);
        Block(end, 30, 4);

        // The end cell is the caller's concern; the walk itself never checks it.
        Assert.True(Passable(end, 2, 1, 30, 4));
    }

    [Fact]
    public void AxisAlignedSegmentAlongALatticeLineStaysInThatRow()
    {
        var onRow = CreateGraph(64, 64);
        Block(onRow, 7, 5);
        Assert.False(Passable(onRow, 5, 5, 9, 5));

        var offRow = CreateGraph(64, 64);
        Block(offRow, 7, 4);
        Assert.True(Passable(offRow, 5, 5, 9, 5));
    }

    [Fact]
    public void SameLatticePointIsPassable()
    {
        var graph = CreateGraph(64, 64);
        Block(graph, 5, 5);

        Assert.True(Passable(graph, 5, 5, 5, 5));
    }

    [Fact]
    public void IntegerSegmentsMatchSampledReference()
    {
        const int size = 24;
        var graph = CreateGraph(size, size);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if ((x * 7 + y * 13 + x * y) % 9 == 0)
                {
                    Block(graph, x, y);
                }
            }
        }

        var random = new Random(1175);
        for (var i = 0; i < 4000; i++)
        {
            var startX = random.Next(size);
            var startY = random.Next(size);
            var endX = random.Next(size);
            var endY = random.Next(size);
            if (startX == endX && startY == endY)
            {
                continue;
            }

            // Reference endpoints are lattice points, so every crossed cell is on-graph.
            var expected = DirectLineReference.CrossedCells(startX, startY, endX, endY)
                .All(cell => graph.GetNode(cell.X, cell.Y).IsPassable);
            Assert.Equal(expected, Passable(graph, startX, startY, endX, endY));
        }
    }

    [Fact]
    public void LivePositionLegFollowsTheRealSegment()
    {
        // (0.1, 0.9) -> (4, 2) crosses cells (0,1), (1,1), (2,1) and (3,1); the old walk
        // substituted the endpoint nodes' corner points and checked (1,1), (2,1) and (3,2).
        var onChord = CreateNavigation();
        Block(onChord.Graph, 0, 1);
        Assert.False(PathOptimizer.IsDirectLinePassable(onChord, World(0.1, 0.9), World(4, 2)));

        var offChord = CreateNavigation();
        Block(offChord.Graph, 3, 2);
        Assert.True(PathOptimizer.IsDirectLinePassable(offChord, World(0.1, 0.9), World(4, 2)));
    }

    [Fact]
    public void WorldPositionsMatchSampledReference()
    {
        var navigation = CreateNavigation();
        var random = new Random(4400);
        for (var i = 0; i < 2000; i++)
        {
            var startWorld = World(random.Next(129) / 8f, random.Next(129) / 8f);
            var endWorld = World(random.Next(129) / 8f, random.Next(129) / 8f);

            // Reference runs on the same lattice doubles the walk sees (world divided by
            // HorizontalScale in float, then widened). Endpoints off the 16x16 grid have no
            // node, and the overload rejects those before any cell walk.
            var expected = EndpointOnGraph(navigation, startWorld)
                && EndpointOnGraph(navigation, endWorld)
                && DirectLineReference.CrossedCells(
                        startWorld.X / HeightMap.HorizontalScale,
                        startWorld.Y / HeightMap.HorizontalScale,
                        endWorld.X / HeightMap.HorizontalScale,
                        endWorld.Y / HeightMap.HorizontalScale)
                    .All(cell => navigation.Graph.GetNode(cell.X, cell.Y).IsPassable);
            Assert.Equal(expected, PathOptimizer.IsDirectLinePassable(navigation, startWorld, endWorld));
        }
    }

    private static bool EndpointOnGraph(NavigationClass navigation, Vector2 world) =>
        navigation.GetNodeAt(new Vector3(world, 0f)) != null;
}
