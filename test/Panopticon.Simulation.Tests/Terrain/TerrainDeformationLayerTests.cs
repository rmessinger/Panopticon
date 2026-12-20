#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class TerrainDeformationLayerTests
{
    private const int Stride = MapChunkGeometry.IntervalsPerChunkAxis;

    private const int LatticeCountX = (2 * Stride) + 37;

    private const int LatticeCountY = Stride + 53;

    private const float Scale = HeightMap.HorizontalScale;

    private static readonly ChunkKey KeyA = new(0, 0);

    private static readonly ChunkKey KeyB = new(1, 0);

    [Fact]
    public void StampLowersVerticesToProfileWithinOneCentimetre()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6.5f, depth: 1.5f);

        layer.Apply(stamp);

        var checkedInside = 0;

        for (var y = 40; y <= 60; y++)
        {
            for (var x = 50; x <= 70; x++)
            {
                var r = Distance(x, y, stamp);

                if (r >= stamp.Radius)
                {
                    continue;
                }

                var expected = HeightAt(x, y) + ProfileDelta(r, stamp);
                Assert.InRange(store.GetHeight(x, y), expected - 0.01f, expected + 0.01f);
                checkedInside++;
            }
        }

        Assert.True(checkedInside > 100);
    }

    [Fact]
    public void VerticesOutsideTheEjectaRingKeepBaseHeight()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6.5f, depth: 1.5f);

        layer.Apply(stamp);

        for (var y = 40; y <= 60; y++)
        {
            for (var x = 50; x <= 70; x++)
            {
                if (Distance(x, y, stamp) <= (2.5f * stamp.Radius))
                {
                    continue;
                }

                Assert.Equal(HeightAt(x, y), store.GetHeight(x, y));
                Assert.Equal(0f, layer.GetDelta(x, y));
            }
        }

        var rimChecked = 0;

        for (var y = 40; y <= 60; y++)
        {
            for (var x = 50; x <= 70; x++)
            {
                var r = Distance(x, y, stamp);

                if (r < stamp.Radius || r >= (1.2f * stamp.Radius))
                {
                    continue;
                }

                Assert.True(layer.GetDelta(x, y) > 0f, $"Rim vertex ({x},{y}) has delta {layer.GetDelta(x, y)}.");
                Assert.InRange(store.GetHeight(x, y), HeightAt(x, y) + (layer.GetDelta(x, y)) - 0.01f, HeightAt(x, y) + (layer.GetDelta(x, y)) + 0.01f);
                rimChecked++;
            }
        }

        Assert.True(rimChecked > 0);
    }

    [Fact]
    public void OverlappingStampsComposeExcavationInEitherOrderWhileEjectaDependsOnOrder()
    {
        // Excavation composes order independently, but ejecta deposit depends on impact order, so the surface is not order independent.
        var first = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var second = Stamp(64, 53, radiusCells: 5f, depth: 2.0f);

        var forward = LoadedStore();
        var forwardLayer = new TerrainDeformationLayer(forward, LatticeCountX, LatticeCountY, Scale, 0);
        forwardLayer.Apply(first);
        forwardLayer.Apply(second);

        var reverse = LoadedStore();
        var reverseLayer = new TerrainDeformationLayer(reverse, LatticeCountX, LatticeCountY, Scale, 0);
        reverseLayer.Apply(second);
        reverseLayer.Apply(first);

        for (var y = 40; y <= 62; y++)
        {
            for (var x = 50; x <= 72; x++)
            {
                Assert.InRange(forwardLayer.GetExcavation(x, y), reverseLayer.GetExcavation(x, y) - 0.011f, reverseLayer.GetExcavation(x, y) + 0.011f);
            }
        }

        Assert.Equal(0, SumDeltaCm(forwardLayer));
        Assert.Equal(0, SumDeltaCm(reverseLayer));
    }

    [Fact]
    public void ReapplyingStampDeepensWithDiminishingReturns()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);

        var first = layer.Apply(stamp);
        var second = layer.Apply(stamp);

        Assert.True(first.ChangedVertices > 0);
        Assert.True(second.ChangedVertices > 0);
        Assert.Equal(2, layer.Version);
        Assert.InRange(layer.GetExcavation(60, 50), (1.5f * MathF.Sqrt(2f)) - 0.01f, (1.5f * MathF.Sqrt(2f)) + 0.01f);
    }

    [Fact]
    public void OnlyIntersectingTilesAreAllocated()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);

        Assert.Empty(layer.Tiles);

        layer.Apply(Stamp(40, 40, radiusCells: 2f, depth: 0.5f));

        Assert.Equal(new[] { new TerrainDeltaTileKey(2, 2) }, layer.Tiles.Keys.ToArray());
    }

    [Fact]
    public void VersionIncrementsOnlyWhenAVertexChanges()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var outside = Stamp(-200, -200, radiusCells: 3f, depth: 1f);

        Assert.Equal(0, layer.Version);

        var none = layer.Apply(outside);
        Assert.Equal(0, none.ChangedVertices);
        Assert.Equal(0, layer.Version);

        var changed = layer.Apply(Stamp(60, 50, radiusCells: 3f, depth: 1f));
        Assert.True(changed.ChangedVertices > 0);
        Assert.Equal(1, layer.Version);
    }

    [Fact]
    public void ChangedBoundsCoverEveryChangedVertex()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);

        var result = layer.Apply(stamp);

        var changedCount = 0;

        for (var y = 0; y < LatticeCountY; y++)
        {
            for (var x = 0; x < LatticeCountX; x++)
            {
                if (layer.GetDelta(x, y) == 0f)
                {
                    continue;
                }

                changedCount++;
                var bounds = result.LatticeBounds;
                Assert.InRange(x, bounds.Left, bounds.Right - 1);
                Assert.InRange(y, bounds.Top, bounds.Bottom - 1);
            }
        }

        Assert.Equal(changedCount, result.ChangedVertices);
    }

    [Fact]
    public void StampAcrossChunkBorderUpdatesApronCopiesOnBothSides()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(Stride, 50, radiusCells: 4f, depth: 1.5f);

        layer.Apply(stamp);

        const int apron = MapChunkGeometry.ApronSamplesPerSide;

        foreach (var x in new[] { Stride - 1, Stride, Stride + 1 })
        {
            var expected = HeightAt(x, 50) + ProfileDelta(Distance(x, 50, stamp), stamp);
            Assert.InRange(store.GetHeight(x, 50), expected - 0.01f, expected + 0.01f);

            var leftApron = store.GetStoredHeight(KeyA, x + apron, 50 + apron);
            var rightStored = store.GetStoredHeight(KeyB, x - (Stride - apron), 50 + apron);
            Assert.Equal(store.GetHeight(x, 50), leftApron);
            Assert.Equal(store.GetHeight(x, 50), rightStored);
        }
    }

    [Fact]
    public void ApplyRejectsNonPositiveRadius()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => layer.Apply(Stamp(10, 10, radiusCells: 0f, depth: 1f)));
    }

    private static TerrainDeformationStamp Stamp(float latticeX, float latticeY, float radiusCells, float depth) =>
        new(new Vector2(latticeX * Scale, latticeY * Scale), radiusCells * Scale, depth);

    private static float Distance(int x, int y, TerrainDeformationStamp stamp)
    {
        var dx = (x * Scale) - stamp.Center.X;
        var dy = (y * Scale) - stamp.Center.Y;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    private static float ProfileDelta(float r, TerrainDeformationStamp stamp)
    {
        if (r >= stamp.Radius)
        {
            return 0f;
        }

        var t = r / stamp.Radius;
        return -stamp.Depth * (1f - (t * t));
    }

    // Small smooth base surface. Values stay near 20 m so float error is far below one centimetre.
    private static float HeightAt(int latticeX, int latticeY) => 20f + (0.001f * (latticeX + (7 * latticeY)));

    private static long SumDeltaCm(TerrainDeformationLayer layer)
    {
        long sum = 0;

        foreach (var tile in layer.Tiles.Values)
        {
            for (var i = 0; i < TerrainDeltaTile.PointCount; i++)
            {
                sum += tile.DeltaCm[i];
            }
        }

        return sum;
    }

    private static RuntimeTerrainChunkStore LoadedStore()
    {
        var store = new RuntimeTerrainChunkStore(new InterchangeChunkSource(BuildLayout()), 6);
        store.LoadRegion(0, 0, 2, 1);
        return store;
    }

    private static TerrainLayout BuildLayout()
    {
        var chunks = new List<Chunk>();

        for (var cy = 0; cy < 2; cy++)
        {
            for (var cx = 0; cx < 3; cx++)
            {
                var coreWidth = CoreExtent(LatticeCountX, cx);
                var coreHeight = CoreExtent(LatticeCountY, cy);
                var storedWidth = coreWidth + (2 * MapChunkGeometry.ApronSamplesPerSide);
                var storedHeight = coreHeight + (2 * MapChunkGeometry.ApronSamplesPerSide);
                var heights = new float[storedWidth * storedHeight];

                for (var sy = 0; sy < storedHeight; sy++)
                {
                    for (var sx = 0; sx < storedWidth; sx++)
                    {
                        var latticeX = Math.Clamp((cx * Stride) - 1 + sx, 0, LatticeCountX - 1);
                        var latticeY = Math.Clamp((cy * Stride) - 1 + sy, 0, LatticeCountY - 1);
                        heights[(sy * storedWidth) + sx] = HeightAt(latticeX, latticeY);
                    }
                }

                chunks.Add(new Chunk(new ChunkKey(cx, cy), new HeightLayer(heights), null, null, null));
            }
        }

        return new TerrainLayout(
            new MapQuantity(10, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            LatticeCountX,
            LatticeCountY,
            3,
            2,
            0,
            new GeospatialTransform(null, null, null, 1.0, null, null, null),
            MapNodataPolicy.Fail,
            3,
            (uint)(LatticeCountX * LatticeCountY),
            [new MapTerrainBorder(0, 0, (uint)(LatticeCountX - 1), (uint)(LatticeCountY - 1))],
            chunks);
    }

    private static int CoreExtent(int latticeCount, int chunkIndex) =>
        Math.Min(MapChunkGeometry.CorePointsPerAxis, latticeCount - (chunkIndex * Stride));
}
