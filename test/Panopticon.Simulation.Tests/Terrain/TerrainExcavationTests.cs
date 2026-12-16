#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class TerrainExcavationTests
{
    private const int Stride = MapChunkGeometry.IntervalsPerChunkAxis;

    private const int LatticeCountX = (2 * Stride) + 37;

    private const int LatticeCountY = Stride + 53;

    private const float Scale = HeightMap.HorizontalScale;

    [Fact]
    public void SingleStampExcavatesTheProfileAtTheCentreVertex()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);

        layer.Apply(stamp);

        Assert.InRange(layer.GetExcavation(60, 50), 1.5f - 0.01f, 1.5f + 0.01f);
        Assert.InRange(layer.GetDelta(60, 50), -1.5f - 0.01f, -1.5f + 0.01f);
        Assert.InRange(store.GetHeight(60, 50), (HeightAt(60, 50) - 1.5f) - 0.01f, (HeightAt(60, 50) - 1.5f) + 0.01f);
    }

    [Fact]
    public void RepeatStampsOnOneCentreReachOnePointFourOneAndOnePointSevenThreeTimesTheSingleDepth()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var expected = new[] { 1.5f, 1.5f * MathF.Sqrt(2f), 1.5f * MathF.Sqrt(3f) };

        foreach (var depth in expected)
        {
            layer.Apply(stamp);

            var excavation = layer.GetExcavation(60, 50);
            var height = store.GetHeight(60, 50);

            Assert.InRange(excavation, depth - 0.01f, depth + 0.01f);
            Assert.InRange(height, (HeightAt(60, 50) - depth) - 0.01f, (HeightAt(60, 50) - depth) + 0.01f);
        }
    }

    [Fact]
    public void CompositionExponentOneSumsStampDepths()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, TerrainExcavationRules.Default with { CompositionExponent = 1f });

        layer.Apply(Stamp(60, 50, radiusCells: 6f, depth: 1.0f));
        layer.Apply(Stamp(60, 50, radiusCells: 6f, depth: 0.5f));

        Assert.InRange(layer.GetExcavation(60, 50), 1.5f - 0.01f, 1.5f + 0.01f);
    }

    [Fact]
    public void VeryLargeCompositionExponentKeepsTheDeepestStamp()
    {
        var rules = TerrainExcavationRules.Default with { CompositionExponent = 1_000_000f };
        var deepFirst = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, rules);
        var shallowFirst = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, rules);

        deepFirst.Apply(Stamp(60, 50, radiusCells: 6f, depth: 1.5f));
        deepFirst.Apply(Stamp(60, 50, radiusCells: 6f, depth: 1.0f));
        shallowFirst.Apply(Stamp(60, 50, radiusCells: 6f, depth: 1.0f));
        shallowFirst.Apply(Stamp(60, 50, radiusCells: 6f, depth: 1.5f));

        Assert.InRange(deepFirst.GetExcavation(60, 50), 1.5f - 0.01f, 1.5f + 0.01f);
        Assert.InRange(shallowFirst.GetExcavation(60, 50), 1.5f - 0.01f, 1.5f + 0.01f);
    }

    [Fact]
    public void DepthNeverExceedsMaxExcavation()
    {
        var store = LoadedStore();
        var layer = new TerrainDeformationLayer(store, LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 3f);

        for (var i = 0; i < 12; i++)
        {
            layer.Apply(stamp);

            Assert.True(layer.GetExcavation(60, 50) <= 7.5f + 0.005f, $"apply {i}: excavation {layer.GetExcavation(60, 50)}");
        }

        Assert.InRange(layer.GetExcavation(60, 50), 7.5f - 0.01f, 7.5f + 0.01f);

        var freshLayer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);

        freshLayer.Apply(Stamp(60, 50, radiusCells: 6f, depth: 20f));

        Assert.InRange(freshLayer.GetExcavation(60, 50), 7.5f - 0.01f, 7.5f + 0.01f);
        Assert.InRange(freshLayer.GetDelta(60, 50), -7.5f - 0.01f, -7.5f + 0.01f);
    }

    [Fact]
    public void ExcavationComposesInEitherOrderWithinOneCentimetre()
    {
        var first = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var second = Stamp(64, 53, radiusCells: 5f, depth: 2f);
        var forward = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var reverse = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);

        forward.Apply(first);
        forward.Apply(second);
        reverse.Apply(second);
        reverse.Apply(first);

        for (var y = 40; y <= 62; y++)
        {
            for (var x = 50; x <= 72; x++)
            {
                var forwardExcavation = forward.GetExcavation(x, y);
                var reverseExcavation = reverse.GetExcavation(x, y);

                Assert.InRange(forwardExcavation, reverseExcavation - 0.011f, reverseExcavation + 0.011f);
            }
        }
    }

    private static TerrainDeformationStamp Stamp(float latticeX, float latticeY, float radiusCells, float depth) =>
        new(new Vector2(latticeX * Scale, latticeY * Scale), radiusCells * Scale, depth);

    private static float Distance(int x, int y, TerrainDeformationStamp stamp)
    {
        var dx = (x * Scale) - stamp.Center.X;
        var dy = (y * Scale) - stamp.Center.Y;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    // Small smooth base surface. Values stay near 20 m so float error is far below one centimetre.
    private static float HeightAt(int latticeX, int latticeY) => 20f + (0.001f * (latticeX + (7 * latticeY)));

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
