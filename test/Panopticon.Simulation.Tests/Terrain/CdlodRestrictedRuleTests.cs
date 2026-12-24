#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Panopticon.Terrain.Cdlod;
using Xunit;

namespace Panopticon.Simulation.Tests.Terrain;

public sealed class CdlodRestrictedRuleTests
{
    private const int LatticeWidth = 529;
    private const int LatticeHeight = 513;
    private const int CameraX = 245;
    private const int CameraY = 225;

    // Height used for the culled children in the frustum-edge scenario: above the camera, so they fail the frustum test.
    private const float AboveCameraHeight = 500f;

    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    [Fact]
    public void NodesNearCameraStayAtGreedyLevelAfterRestrictedEnforcement()
    {
        var map = CreateRollingHeightMap(LatticeWidth, LatticeHeight);
        var provider = new CachedHeightRangeProvider(map);

        // A scaled footprint around the camera makes the greedy pass refine that neighbourhood to LOD0, while the
        // surrounding nodes stay coarse. The restricted pass must keep the camera's nodes fine. Select runs
        // VerifyRestrictedRule internally and throws on violation.
        provider.SetDrapeCoverage(CdlodDrapeCoverage.Create(map.Width, map.Height, new[] { new RectangleF(200f, 180f, 90f, 90f) }));

        var selection = new CdlodQuadtree(map.Width, map.Height, provider, 4096, 2f).Select(CameraOver(CameraX, CameraY));

        var nearCamera = selection.Nodes.Where(selected => Contains(selected.Node.ClippedExtent(map.Width, map.Height), CameraX, CameraY)).ToList();
        Assert.Single(nearCamera);
        Assert.Equal(0, nearCamera[0].Node.Level);
    }

    [Fact]
    public void FineNodeNextToCoarseNodeWithCulledChildrenKeepsGreedyLevel()
    {
        // The coarse node (4,4,L2) stays visible, but all of its descendants sit above the camera and fail the
        // frustum test. Its fine neighbour (15,16,L0) is refined by the drape scale. The restricted pass must
        // split the coarse node into its culled children rather than merge the fine neighbour up.
        var map = CreateRollingHeightMap(LatticeWidth, LatticeHeight);
        var coarse = new CdlodNode(4, 4, 2);
        var provider = new HiddenChildrenProvider(new CachedHeightRangeProvider(map), coarse);
        provider.Inner.SetDrapeCoverage(CdlodDrapeCoverage.Create(map.Width, map.Height, new[] { new RectangleF(244f, 260f, 8f, 8f) }));

        var selection = new CdlodQuadtree(map.Width, map.Height, provider, 4096, 2f).Select(CameraOver(240, 260));

        var fine = selection.Nodes.Single(selected => Contains(selected.Node.ClippedExtent(map.Width, map.Height), 248, 264));
        Assert.Equal(0, fine.Node.Level);
        AssertCoarserEdgesMatchNeighbours(selection, map.Width, map.Height);
    }

    [Fact]
    public void CapacityLimitedEnforcementConvergesWithoutViolation()
    {
        // Full-lattice scale with a 40-node budget: the greedy pass exhausts capacity long before the
        // scaled nodes reach LOD0, so the restricted pass must resolve every violation by merging.
        // Select runs VerifyRestrictedRule internally and throws if a violation survives.
        var map = CreateRollingHeightMap(LatticeWidth, LatticeHeight);
        var provider = new CachedHeightRangeProvider(map);
        provider.SetDrapeCoverage(CdlodDrapeCoverage.Create(map.Width, map.Height, new[] { new RectangleF(0f, 0f, map.Width, map.Height) }));
        var quadtree = new CdlodQuadtree(map.Width, map.Height, provider, 40, 2f);

        foreach (var (x, y) in new[] { (CameraX, CameraY), (50, 60), (400, 100), (100, 400), (480, 470) })
        {
            var selection = quadtree.Select(CameraOver(x, y));
            Assert.InRange(selection.Nodes.Count, 1, 40);
        }
    }

    [Fact]
    public void SelectionNeverExceedsNodeCapacity()
    {
        var map = CreateRollingHeightMap(LatticeWidth, LatticeHeight);
        var provider = new CachedHeightRangeProvider(map);
        provider.SetDrapeCoverage(CdlodDrapeCoverage.Create(map.Width, map.Height, new[] { new RectangleF(0f, 0f, map.Width, map.Height) }));

        foreach (var capacity in new[] { 1, 2, 7, 13, 40, 100 })
        {
            var selection = new CdlodQuadtree(map.Width, map.Height, provider, capacity, 2f).Select(CameraOver(CameraX, CameraY));
            Assert.True(selection.Nodes.Count <= capacity, $"Capacity {capacity} exceeded: {selection.Nodes.Count} nodes.");
        }
    }

    [Theory]
    [InlineData(LatticeWidth, LatticeHeight)]
    [InlineData(1025, 1025)]
    public void RandomCamerasAndFrustaProduceValidCuts(int width, int height)
    {
        var map = CreateRollingHeightMap(width, height);
        var provider = new CachedHeightRangeProvider(map);
        var nonEmpty = 0;

        for (var seed = 1; seed <= 200; seed++)
        {
            var random = new Random(seed);
            var maxNodes = seed % 3 switch
            {
                0 => 40,
                1 => 300,
                _ => 4096,
            };

            var rectWidth = 8 + random.Next(width / 2);
            var rectHeight = 8 + random.Next(height / 2);
            var rectX = random.Next(width);
            var rectY = random.Next(height);
            provider.SetDrapeCoverage(CdlodDrapeCoverage.Create(map.Width, map.Height, new[] { new RectangleF(rectX, rectY, rectWidth, rectHeight) }));

            var quadtree = new CdlodQuadtree(map.Width, map.Height, provider, maxNodes, 2f);
            var selection = quadtree.Select(RandomCamera(random, width, height));

            Assert.True(selection.Nodes.Count <= maxNodes, $"Seed {seed}: {selection.Nodes.Count} nodes exceeds {maxNodes}.");
            if (selection.Nodes.Count > 0)
            {
                nonEmpty++;
            }

            AssertAdjacentLevelsDifferByAtMostOne(selection, map.Width, map.Height, seed);
            AssertNoNodeContainsAnother(selection, seed);
            AssertCoarserEdgesMatchNeighbours(selection, map.Width, map.Height);
        }

        Assert.True(nonEmpty >= 150, $"Only {nonEmpty} of 200 cameras selected any node.");
    }

    private static CdlodCamera RandomCamera(Random random, int width, int height)
    {
        var position = new Vector3(
            (float)(random.NextDouble() * (width - 1)) * HeightMap.HorizontalScale,
            (float)(random.NextDouble() * (height - 1)) * HeightMap.HorizontalScale,
            (float)(20.0 + (random.NextDouble() * 780.0)));

        var yaw = (float)(random.NextDouble() * Math.PI * 2.0);
        var pitch = (float)-(0.05 + (random.NextDouble() * 1.25));
        var direction = new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch));

        var view = Matrix4x4.CreateLookAt(position, position + (direction * 1000f), Vector3.UnitZ);
        var fov = (float)(0.4 + (random.NextDouble() * 1.0));
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(fov, 1.5f, 1f * S, 100000f * S);
        var screenHeight = (float)(720.0 + (random.NextDouble() * 720.0));

        return new CdlodCamera(position, new BoundingFrustum(view * projection), 0.5f * screenHeight * projection.M22);
    }

    private static void AssertAdjacentLevelsDifferByAtMostOne(CdlodSelection selection, int width, int height, int seed)
    {
        foreach (var (a, _, b) in Adjacencies(selection, width, height))
        {
            Assert.True(Math.Abs(a.Level - b.Level) <= 1, $"Seed {seed}: {a} (level {a.Level}) is adjacent to {b} (level {b.Level}).");
        }
    }

    private static void AssertNoNodeContainsAnother(CdlodSelection selection, int seed)
    {
        var nodes = new HashSet<CdlodNode>(selection.Nodes.Select(selected => selected.Node));
        foreach (var node in nodes)
        {
            for (var level = node.Level + 1; level <= 16; level++)
            {
                var shift = level - node.Level;
                var ancestor = new CdlodNode(node.X >> shift, node.Y >> shift, level);
                Assert.False(nodes.Contains(ancestor), $"Seed {seed}: {ancestor} contains {node}.");
            }
        }
    }

    private static void AssertCoarserEdgesMatchNeighbours(CdlodSelection selection, int width, int height)
    {
        var expected = new Dictionary<CdlodNode, CdlodEdges>();
        foreach (var selected in selection.Nodes)
        {
            expected[selected.Node] = CdlodEdges.None;
        }

        foreach (var (a, edge, b) in Adjacencies(selection, width, height))
        {
            if (b.Level == a.Level + 1)
            {
                expected[a] |= edge;
            }
        }

        foreach (var selected in selection.Nodes)
        {
            var actual = selected.CoarserEdges;
            var message = $"Node {selected.Node} expected {expected[selected.Node]} but selection reports {actual}.";
            Assert.True(expected[selected.Node] == actual, message);
        }
    }

    // Yields each adjacent ordered pair once per shared edge: (node, edge of node facing neighbour, neighbour).
    private static IEnumerable<(CdlodNode Node, CdlodEdges Edge, CdlodNode Neighbour)> Adjacencies(
        CdlodSelection selection,
        int width,
        int height)
    {
        var nodes = selection.Nodes.Select(selected => selected.Node).ToList();
        var extents = nodes.Select(node => node.ClippedExtent(width, height)).ToList();
        var byLeft = new Dictionary<int, List<int>>();
        var byRight = new Dictionary<int, List<int>>();
        var byStartRow = new Dictionary<int, List<int>>();
        var byTop = new Dictionary<int, List<int>>();
        for (var i = 0; i < nodes.Count; i++)
        {
            Add(byLeft, extents[i].X, i);
            Add(byRight, extents[i].Right - 1, i);
            Add(byStartRow, extents[i].Y, i);
            Add(byTop, extents[i].Bottom - 1, i);
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            var a = extents[i];
            // East: neighbour starts at a's last column and overlaps a's rows.
            foreach (var j in Lookup(byLeft, a.Right - 1))
            {
                var b = extents[j];
                if (a.Y < b.Bottom - 1 && b.Y < a.Bottom - 1)
                {
                    yield return (nodes[i], CdlodEdges.East, nodes[j]);
                }
            }

            // West: neighbour ends at a's first column and overlaps a's rows.
            foreach (var j in Lookup(byRight, a.X))
            {
                var b = extents[j];
                if (a.Y < b.Bottom - 1 && b.Y < a.Bottom - 1)
                {
                    yield return (nodes[i], CdlodEdges.West, nodes[j]);
                }
            }

            // North (increasing Y): neighbour starts at a's last row and overlaps a's columns.
            foreach (var j in Lookup(byStartRow, a.Bottom - 1))
            {
                var b = extents[j];
                if (a.X < b.Right - 1 && b.X < a.Right - 1)
                {
                    yield return (nodes[i], CdlodEdges.North, nodes[j]);
                }
            }

            // South: neighbour ends at a's first row and overlaps a's columns.
            foreach (var j in Lookup(byTop, a.Y))
            {
                var b = extents[j];
                if (a.X < b.Right - 1 && b.X < a.Right - 1)
                {
                    yield return (nodes[i], CdlodEdges.South, nodes[j]);
                }
            }
        }
    }

    private static void Add(Dictionary<int, List<int>> index, int key, int value)
    {
        if (!index.TryGetValue(key, out var list))
        {
            list = new List<int>();
            index[key] = list;
        }

        list.Add(value);
    }

    private static IEnumerable<int> Lookup(Dictionary<int, List<int>> index, int key)
    {
        return index.TryGetValue(key, out var list) ? list : Array.Empty<int>();
    }

    private static CdlodCamera CameraOver(int latticeX, int latticeY)
    {
        var centerX = latticeX * HeightMap.HorizontalScale;
        var centerY = latticeY * HeightMap.HorizontalScale;
        var position = new Vector3(centerX, centerY, 100f);
        var view = Matrix4x4.CreateLookAt(position, new Vector3(centerX, centerY, 0f), Vector3.UnitY);
        var projection = Matrix4x4.CreateOrthographic(60000f * S, 60000f * S, 1f * S, 1000000f * S);
        return new CdlodCamera(position, new BoundingFrustum(view * projection), 1000f);
    }

    private static bool Contains(Rectangle extent, int x, int y)
    {
        return x >= extent.X && x < extent.Right && y >= extent.Y && y < extent.Bottom;
    }

    private static HeightMap CreateRollingHeightMap(int width, int height)
    {
        var elevations = new ushort[width + 1, height + 1];
        for (var y = 0; y <= height; y++)
        {
            for (var x = 0; x <= width; x++)
            {
                var value = 1000.0
                    + (12.0 * Math.Sin(0.11 * x))
                    + (12.0 * Math.Cos(0.09 * y))
                    + (8.0 * Math.Sin((0.7 * x) + (0.5 * y)))
                    + (6.0 * Math.Cos((1.3 * x) - (0.9 * y)));
                elevations[x, y] = (ushort)Math.Round(value);
            }
        }

        return new HeightMap(HeightMapData.Create16Bit(0, elevations));
    }

    /// <summary>Reports the range of every node strictly below <see cref="Parent"/> as above the camera, so those nodes are culled.</summary>
    private sealed class HiddenChildrenProvider : ICdlodErrorProvider
    {
        private readonly CdlodNode _parent;

        public HiddenChildrenProvider(CachedHeightRangeProvider inner, CdlodNode parent)
        {
            Inner = inner;
            _parent = parent;
        }

        public CachedHeightRangeProvider Inner { get; }

        public (float Min, float Max) GetHeightRange(CdlodNode node)
        {
            if (node.Level < _parent.Level && (node.X >> (_parent.Level - node.Level)) == _parent.X && (node.Y >> (_parent.Level - node.Level)) == _parent.Y)
            {
                return (AboveCameraHeight, AboveCameraHeight + 1f);
            }

            return Inner.GetHeightRange(node);
        }

        public float GetErrorScale(CdlodNode node) => Inner.GetErrorScale(node);
    }
}
