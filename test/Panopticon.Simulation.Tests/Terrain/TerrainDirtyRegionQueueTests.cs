#nullable enable

using System.Linq;
using System.Numerics;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Simulation.Tests.Terrain;

public sealed class TerrainDirtyRegionQueueTests
{
    // 65 lattice vertices per side: 4 patch columns and rows (vertices 0..64, patches every 16 vertices).
    private const int Lattice = 65;

    private static TerrainDirtyRegionQueue CreateQueue(int width = Lattice, int height = Lattice) =>
        new(width, height, HeightMap.HorizontalScale, 0);

    [Fact]
    public void InteriorVertex_MarksOnlyItsPatch()
    {
        var queue = CreateQueue();

        queue.Enqueue(new Rectangle(2, 2, 1, 1));

        Assert.Equal(new[] { new TerrainPatchCoordinate(0, 0) }, queue.Drain(Vector3.Zero, int.MaxValue));
    }

    [Fact]
    public void SharedEdgeVertex_MarksBothAdjacentPatches()
    {
        var queue = CreateQueue();

        queue.Enqueue(new Rectangle(16, 0, 1, 1));

        var drained = queue.Drain(Vector3.Zero, int.MaxValue);
        Assert.Equal(2, drained.Count);
        Assert.Contains(new TerrainPatchCoordinate(0, 0), drained);
        Assert.Contains(new TerrainPatchCoordinate(1, 0), drained);
    }

    [Fact]
    public void VertexPastSharedEdge_MarksOnlyNextPatch()
    {
        var queue = CreateQueue();

        queue.Enqueue(new Rectangle(17, 0, 1, 1));

        Assert.Equal(new[] { new TerrainPatchCoordinate(1, 0) }, queue.Drain(Vector3.Zero, int.MaxValue));
    }

    [Fact]
    public void RangeSpanningPatches_MarksEachOverlappingPatchOnce()
    {
        var queue = CreateQueue();

        // Vertices 10..39 overlap patch columns 0, 1, 2 and rows 0, 1, 2.
        queue.Enqueue(new Rectangle(10, 10, 30, 30));

        Assert.Equal(9, queue.Count);
    }

    [Fact]
    public void RepeatedChangesToOnePatch_CollapseToOneEntry()
    {
        var queue = CreateQueue();

        for (var i = 0; i < 5; i++)
        {
            queue.Enqueue(new Rectangle(4, 4, 2, 2));
        }

        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void Count_StaysBoundedByPatchCount_UnderRepeatedFullLatticeChanges()
    {
        var queue = CreateQueue();

        for (var i = 0; i < 100; i++)
        {
            queue.Enqueue(new Rectangle(0, 0, Lattice, Lattice));
        }

        Assert.Equal(16, queue.Count);
    }

    [Fact]
    public void Drain_ReturnsNearestFirstAndRespectsBudget()
    {
        var queue = CreateQueue();
        queue.Enqueue(new Rectangle(0, 0, Lattice, Lattice));

        // Camera between the centres of patch columns 0 and 1, close to row 0.
        var camera = new Vector3(20f * HeightMap.HorizontalScale, 3f * HeightMap.HorizontalScale, 0f);

        var first = queue.Drain(camera, 8);

        Assert.Equal(8, first.Count);
        Assert.Equal(8, queue.Count);
        Assert.Equal(new TerrainPatchCoordinate(1, 0), first[0]);

        var distances = first.Select(coordinate => Vector2.DistanceSquared(CentreOf(coordinate), new Vector2(camera.X, camera.Y))).ToArray();
        Assert.Equal(distances.OrderBy(d => d).ToArray(), distances);

        var remaining = queue.Drain(camera, 8);
        Assert.Equal(8, remaining.Count);
        Assert.Equal(0, queue.Count);
        Assert.Empty(first.Intersect(remaining));
    }

    [Fact]
    public void Drain_ZeroBudget_LeavesQueueUnchanged()
    {
        var queue = CreateQueue();
        queue.Enqueue(new Rectangle(2, 2, 1, 1));

        Assert.Empty(queue.Drain(Vector3.Zero, 0));
        Assert.Equal(1, queue.Count);
    }

    [Fact]
    public void LatticeBounds_ClipsLastPatchToLattice()
    {
        // 60 vertices: patch column 3 covers vertices 48..59.
        var queue = CreateQueue(60, 60);

        Assert.Equal(new Rectangle(48, 48, 12, 12), queue.LatticeBounds(new TerrainPatchCoordinate(3, 3)));
        Assert.Equal(new Rectangle(0, 0, 17, 17), queue.LatticeBounds(new TerrainPatchCoordinate(0, 0)));
    }

    [Fact]
    public void EmptyRectangle_IsIgnored()
    {
        var queue = CreateQueue();

        queue.Enqueue(new Rectangle(4, 4, 0, 3));

        Assert.Equal(0, queue.Count);
    }

    private static Vector2 CentreOf(TerrainPatchCoordinate coordinate) =>
        new Vector2(coordinate.X * 16 + 8, coordinate.Y * 16 + 8) * HeightMap.HorizontalScale;
}
