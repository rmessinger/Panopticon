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

public sealed class TerrainPatchStreamerStaleTests
{
    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const int Size = 257;

    private sealed class StalePatch
    {
        public StalePatch(CdlodSelectedNode selected, int band, TerrainPatchGeometryResult? geometry)
        {
            Selected = selected;
            Band = band;
            Geometry = geometry;
        }

        public CdlodSelectedNode Selected { get; }

        public CdlodNode Node => Selected.Node;

        public int Band { get; }

        public TerrainPatchGeometryResult? Geometry { get; }
    }

    private static HeightMap CreateSyntheticHeightMap(int width, int height, Func<int, int, ushort>? elevationFunc = null)
    {
        var elevations = new ushort[width + 1, height + 1];
        for (var y = 0; y <= height; y++)
        {
            for (var x = 0; x <= width; x++)
            {
                elevations[x, y] = elevationFunc != null
                    ? elevationFunc(x, y)
                    : (ushort)((x * 17 + y * 31 + (x ^ y) * 7) % 2000 + 100);
            }
        }

        return new HeightMap(HeightMapData.Create(0, elevations));
    }

    private static CdlodSelectedNode Selected(int x, int y, int level) =>
        new(new CdlodNode(x, y, level), 0f, CdlodEdges.None);

    private static CdlodSelection SelectionOf(params CdlodSelectedNode[] nodes) => new(nodes);

    /// <summary>True when every lattice point in the bounds lies inside a live patch footprint.</summary>
    private static bool Covers(IEnumerable<CdlodNode> live, Rectangle bounds)
    {
        var extents = live.Select(node => node.ClippedExtent(Size, Size)).ToArray();
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        {
            for (var x = bounds.Left; x < bounds.Right; x++)
            {
                var covered = extents.Any(extent =>
                    x >= extent.Left && x < extent.Right && y >= extent.Top && y < extent.Bottom);
                if (!covered)
                {
                    return false;
                }
            }
        }

        return true;
    }

    [Fact]
    public void MarkStale_RebuildsIntersectingNodesAtEveryLevel_ReplacingEachBeforeRetiringIt()
    {
        var live = new List<CdlodNode>();
        var events = new List<string>();
        var streamer = new TerrainPatchStreamer<StalePatch>(
            (selected, band) =>
            {
                live.Add(selected.Node);
                events.Add($"create {selected.Node}");
                return new StalePatch(selected, band, null);
            },
            patch =>
            {
                live.Remove(patch.Node);
                events.Add($"release {patch.Node}");
            });

        var nodeA = Selected(0, 0, 0);
        var nodeB = Selected(1, 0, 0);
        var coarseC = Selected(0, 0, 1);
        var farD = Selected(2, 2, 1);
        var selection = SelectionOf(nodeA, nodeB, coarseC, farD);

        streamer.Update(selection);
        events.Clear();

        var changed = new Rectangle(2, 2, 4, 4);
        streamer.MarkStaleIntersecting(changed, Size, Size);

        // Marking alone keeps every patch resident and drawn.
        Assert.Equal(4, streamer.ResidentCount);
        Assert.Empty(events);
        Assert.True(Covers(live, changed));

        streamer.Update(selection);

        Assert.Equal(4, streamer.ResidentCount);
        Assert.Equal(
            new[] { $"create {nodeA.Node}", $"release {nodeA.Node}", $"create {coarseC.Node}", $"release {coarseC.Node}" },
            events);
        Assert.True(Covers(live, changed));
    }

    [Fact]
    public void MarkStale_KeepsEveryPatchFootprintDrawnAcrossFrames()
    {
        var map = CreateSyntheticHeightMap(Size, Size);
        var quadtree = new CdlodQuadtree(Size, Size, new CachedHeightRangeProvider(map), 4096, 2.0f);
        var selection = quadtree.Select(OverviewCamera(400f * S));

        var live = new List<CdlodNode>();
        var streamer = new TerrainPatchStreamer<StalePatch>(
            (selected, band) =>
            {
                live.Add(selected.Node);
                return new StalePatch(selected, band, null);
            },
            patch => live.Remove(patch.Node));
        streamer.Update(selection);

        // The overview frustum sees the centre of the map only.
        var changed = new Rectangle(120, 120, 16, 16);
        Assert.True(Covers(live, changed));

        streamer.MarkStaleIntersecting(changed, Size, Size);
        Assert.True(Covers(live, changed));

        streamer.Update(selection);
        Assert.True(Covers(live, changed));
    }

    [Fact]
    public void MarkStale_ReplacementGeometryMatchesChangedHeights()
    {
        var map = CreateSyntheticHeightMap(Size, Size);
        var created = new List<StalePatch>();
        var streamer = new TerrainPatchStreamer<StalePatch>(
            (selected, band) =>
            {
                var geometry = TerrainPatchGeometry.Build(map, selected.Node, TerrainPatchStreamer<StalePatch>.QuantizeMorph(band), selected.CoarserEdges);
                var patch = new StalePatch(selected, band, geometry);
                created.Add(patch);
                return patch;
            },
            _ => { });

        var selection = SelectionOf(Selected(0, 0, 0));
        streamer.Update(selection);

        const int vertexIndex = (3 * 17) + 3;
        var oldHeight = created[^1].Geometry!.Positions[vertexIndex].Z;

        map.SetHeight(3, 3, 0f);
        streamer.MarkStaleIntersecting(new Rectangle(3, 3, 1, 1), Size, Size);
        streamer.Update(selection);

        var replacement = created[^1];
        Assert.Equal(2, created.Count);
        Assert.NotEqual(oldHeight, map.GetHeight(3, 3));
        Assert.Equal(map.GetHeight(3, 3), replacement.Geometry!.Positions[vertexIndex].Z, 1e-4f);
    }

    [Fact]
    public void MarkStale_ReplacementBudgetIsOnlyTheMarkedNodes()
    {
        var created = 0;
        var streamer = new TerrainPatchStreamer<StalePatch>(
            (selected, band) =>
            {
                created++;
                return new StalePatch(selected, band, null);
            },
            _ => { });

        var selection = SelectionOf(Selected(0, 0, 0), Selected(1, 0, 0), Selected(2, 0, 0), Selected(3, 0, 0));
        streamer.Update(selection);
        Assert.Equal(4, created);

        streamer.MarkStaleIntersecting(new Rectangle(40, 0, 2, 2), Size, Size);
        streamer.Update(selection);

        // Only the node covering X 32..48 intersects, so one replacement is built.
        Assert.Equal(5, created);
    }

    [Fact]
    public void InvalidatedHeightRange_ChangesNextSelection_WhenCraterRaisesNodeError()
    {
        var map = CreateSyntheticHeightMap(Size, Size, (_, _) => 100);
        var provider = new CachedHeightRangeProvider(map);
        var quadtree = new CdlodQuadtree(Size, Size, provider, 4096, 1.0f);
        var camera = OverviewCamera(40f * S);

        var flat = quadtree.Select(camera).Nodes.ToArray();
        var flatLevel = FinestLevelCovering(flat, 128, 128);

        map.SetHeight(128, 128, 0f);

        // The cache still holds the flat ranges until the change is invalidated.
        Assert.Equal(flat, quadtree.Select(camera).Nodes.ToArray());

        provider.Invalidate(new Rectangle(128, 128, 1, 1));

        var afterCrater = quadtree.Select(camera).Nodes.ToArray();
        Assert.NotEqual(flat, afterCrater);
        Assert.True(FinestLevelCovering(afterCrater, 128, 128) < flatLevel);
    }

    private static CdlodCamera OverviewCamera(float height)
    {
        var centre = 128f * HeightMap.HorizontalScale;
        var position = new Vector3(centre, centre, height);
        var view = Matrix4x4.CreateLookAt(position, new Vector3(centre, centre, 0f), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 4f, 1f, 1f * S, 5000f * S);
        return new CdlodCamera(position, new BoundingFrustum(view * proj), 1f);
    }

    private static int FinestLevelCovering(IEnumerable<CdlodSelectedNode> selection, int x, int y) =>
        selection
            .Where(selected =>
            {
                var extent = selected.Node.ClippedExtent(Size, Size);
                return x >= extent.Left && x < extent.Right && y >= extent.Top && y < extent.Bottom;
            })
            .Min(selected => selected.Node.Level);
}
