#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class TerrainEjectaDepositTests
{
    private const int Stride = MapChunkGeometry.IntervalsPerChunkAxis;

    private const int LatticeCountX = (2 * Stride) + 37;

    private const int LatticeCountY = Stride + 53;

    private const float Scale = HeightMap.HorizontalScale;

    [Fact]
    public void StampDepositsTheRemovedVolumeSoLayerDeltasSumToZero()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);

        layer.Apply(stamp);

        Assert.Equal(0, SumDeltaCm(layer));

        var deposited = 0;
        var excavated = 0;

        for (var y = 0; y < LatticeCountY; y++)
        {
            for (var x = 0; x < LatticeCountX; x++)
            {
                var delta = layer.GetDelta(x, y);

                if (delta > 0)
                {
                    deposited++;

                    Assert.InRange(Distance(x, y, stamp), 0.85f * stamp.Radius, 2.5f * stamp.Radius);
                }

                if (layer.GetExcavation(x, y) > 0)
                {
                    excavated++;

                    Assert.True(Distance(x, y, stamp) < stamp.Radius, $"excavated vertex ({x},{y}) outside the stamp radius");
                    Assert.True(delta < 0, $"excavated vertex ({x},{y}) has delta {delta}");
                }
            }
        }

        Assert.True(deposited > 0, "no vertex received deposit");
        Assert.True(excavated > 0, "no vertex was excavated");
    }

    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.25f)]
    [InlineData(1.5f)]
    public void LayerSumEqualsRoundOfMinusRemovedTimesOneMinusEjectaFactor(float factor)
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, TerrainExcavationRules.Default with { EjectaFactor = factor });

        layer.Apply(Stamp(60, 50, radiusCells: 6f, depth: 1.5f));

        Assert.Equal((long)Math.Round(-RemovedCm(layer) * (1.0 - factor)), SumDeltaCm(layer));
    }

    [Fact]
    public void StampNearTheMapEdgeDropsOnlyTheOutsideShare()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, TerrainExcavationRules.Default with { EdgeNoise = 0f });
        var stamp = Stamp(0, 50, radiusCells: 6f, depth: 1.5f);

        layer.Apply(stamp);

        var removed = RemovedCm(layer);
        long placed = 0;

        for (var y = 0; y < LatticeCountY; y++)
        {
            for (var x = 0; x < LatticeCountX; x++)
            {
                placed += Cm(Math.Max(layer.GetDelta(x, y), 0f));
            }
        }

        Assert.True(placed > 0, $"no deposit placed, removed={removed}");
        Assert.True(placed < removed, $"placed={placed} removed={removed}");

        double sumWeightAll = 0;
        double sumWeightIn = 0;
        var ringVertexCount = 0;

        for (var y = 20; y <= 80; y++)
        {
            for (var x = -20; x <= 20; x++)
            {
                var distance = Distance(x, y, stamp);

                if (distance < stamp.Radius || distance > 2.5f * stamp.Radius)
                {
                    continue;
                }

                ringVertexCount++;
                var weight = MathF.Pow(stamp.Radius / distance, 3f);
                sumWeightAll += weight;

                if (x >= 0)
                {
                    sumWeightIn += weight;
                }
            }
        }

        var expectedDropped = removed * (1d - (sumWeightIn / sumWeightAll));

        Assert.True(
            Math.Abs((removed - placed) - expectedDropped) <= ringVertexCount + 2,
            $"removed={removed} placed={placed} dropped={removed - placed} expectedDropped={expectedDropped} ringVertexCount={ringVertexCount}");
    }

    [Fact]
    public void FilterRejectingABlockOfRingVerticesLeavesThemUnchangedAndTheTotalDepositUnchanged()
    {
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var unfilteredStore = LoadedStore();
        var unfiltered = new TerrainDeformationLayer(unfilteredStore, LatticeCountX, LatticeCountY, Scale, 0);
        var filteredStore = LoadedStore();
        var filtered = new TerrainDeformationLayer(filteredStore, LatticeCountX, LatticeCountY, Scale, 0);

        unfiltered.Apply(stamp);
        filtered.Apply(stamp, new BlockFilter());

        for (var y = 48; y <= 52; y++)
        {
            for (var x = 66; x <= 68; x++)
            {
                Assert.Equal(0f, filtered.GetDelta(x, y));
                Assert.Equal(HeightAt(x, y), filteredStore.GetHeight(x, y));
            }
        }

        Assert.Equal(0, SumDeltaCm(unfiltered));
        Assert.Equal(SumDeltaCm(unfiltered), SumDeltaCm(filtered));

        // The redistribution conserves the deposit total over the whole layer, so it is the vertices outside the
        // block that must receive strictly more; the block itself is asserted unchanged above.
        long unfilteredPlaced = 0;
        long filteredPlaced = 0;

        for (var y = 0; y < LatticeCountY; y++)
        {
            for (var x = 0; x < LatticeCountX; x++)
            {
                if (x >= 66 && x <= 68 && y >= 48 && y <= 52)
                {
                    continue;
                }

                unfilteredPlaced += Cm(Math.Max(unfiltered.GetDelta(x, y), 0f));
                filteredPlaced += Cm(Math.Max(filtered.GetDelta(x, y), 0f));
            }
        }

        Assert.True(filteredPlaced > unfilteredPlaced, $"filteredPlaced={filteredPlaced} unfilteredPlaced={unfilteredPlaced}");

        // Vertices the stamp actually excavated keep DeltaCm == -ExcavationCm on both layers. A vertex at the
        // float boundary of the disc (profile rounds to zero excavation) is never lowered, stays a deposit
        // candidate with near-maximum weight, and follows the redistribution instead.
        for (var y = 30; y <= 70; y++)
        {
            for (var x = 40; x <= 80; x++)
            {
                if (Distance(x, y, stamp) < stamp.Radius && unfiltered.GetExcavation(x, y) > 0)
                {
                    var unfilteredDelta = unfiltered.GetDelta(x, y);
                    var filteredDelta = filtered.GetDelta(x, y);

                    Assert.InRange(filteredDelta, unfilteredDelta - 0.001f, unfilteredDelta + 0.001f);
                }
            }
        }
    }

    [Fact]
    public void EjectaIntoAnExistingBowlRaisesItAndARepeatStampDigsItOutAgain()
    {
        var stampA = Stamp(60, 50, radiusCells: 4f, depth: 1.5f);
        var stampB = Stamp(70, 50, radiusCells: 4f, depth: 1.5f);
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);

        layer.Apply(stampA);

        var bowl = new List<(int X, int Y)>();
        var deltaA = new Dictionary<(int X, int Y), float>();
        var excavationA = new Dictionary<(int X, int Y), float>();

        for (var y = 40; y <= 60; y++)
        {
            for (var x = 50; x <= 70; x++)
            {
                if (Distance(x, y, stampA) < stampA.Radius)
                {
                    bowl.Add((x, y));
                    deltaA[(x, y)] = layer.GetDelta(x, y);
                    excavationA[(x, y)] = layer.GetExcavation(x, y);
                }
            }
        }

        layer.Apply(stampB);

        var deltaB = new Dictionary<(int X, int Y), float>();
        var raised = 0;

        foreach (var vertex in bowl)
        {
            deltaB[vertex] = layer.GetDelta(vertex.X, vertex.Y);

            Assert.Equal(excavationA[vertex], layer.GetExcavation(vertex.X, vertex.Y));

            if (deltaB[vertex] > deltaA[vertex])
            {
                raised++;
            }
        }

        Assert.True(raised > 0, "no A-bowl vertex was raised by B's ejecta");

        layer.Apply(stampA);

        long removedRepeat = 0;

        foreach (var vertex in bowl)
        {
            var excavationAfterRepeat = layer.GetExcavation(vertex.X, vertex.Y);

            Assert.InRange(layer.GetDelta(vertex.X, vertex.Y), -excavationAfterRepeat - 0.001f, -excavationAfterRepeat + 0.001f);
            removedRepeat += Cm(deltaB[vertex]) + Cm(excavationAfterRepeat);
        }

        var controlLayer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);

        controlLayer.Apply(stampA);
        controlLayer.Apply(stampA);

        long removedControl = 0;
        long depositGain = 0;

        foreach (var vertex in bowl)
        {
            removedControl += Cm(deltaA[vertex]) + Cm(controlLayer.GetExcavation(vertex.X, vertex.Y));
            depositGain += Cm(deltaB[vertex]) - Cm(deltaA[vertex]);
        }

        Assert.True(removedRepeat - removedControl == depositGain, $"removedRepeat={removedRepeat} removedControl={removedControl} depositGain={depositGain}");
        Assert.True(depositGain > 0, $"depositGain={depositGain}");
    }

    [Fact]
    public void ExposureIsNonzeroOverDepositedEjectaAndZeroBeyondTheEjectaRing()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);

        layer.Apply(stamp);

        for (var y = 0; y < LatticeCountY; y++)
        {
            for (var x = 0; x < LatticeCountX; x++)
            {
                if (layer.GetDelta(x, y) <= 0)
                {
                    continue;
                }

                var exposed = false;

                for (var ty = (4 * y) - 1; ty <= (4 * y); ty++)
                {
                    for (var tx = (4 * x) - 1; tx <= (4 * x); tx++)
                    {
                        if (layer.GetExposure(tx, ty) > 0)
                        {
                            exposed = true;
                        }
                    }
                }

                Assert.True(exposed, $"no exposure texel around deposited vertex ({x},{y})");
            }
        }

        // One cell past the ring still sees the bilinear tail of deposited corner vertices; two cells guarantee
        // every interpolated corner lies beyond the 2.5R deposition reach, so the value is exactly 0.
        var reach = (2.5f * stamp.Radius) + (2f * Scale);

        for (var ty = 120; ty <= 280; ty++)
        {
            for (var tx = 160; tx <= 320; tx++)
            {
                if (TexelDistance(tx, ty, stamp) >= reach)
                {
                    Assert.True(layer.GetExposure(tx, ty) == 0, $"texel ({tx},{ty}) exposure {layer.GetExposure(tx, ty)} at distance {TexelDistance(tx, ty, stamp) / Scale} cells");
                }
            }
        }

        for (var direction = 0; direction < 8; direction++)
        {
            var angle = (direction * MathF.PI) / 4f;
            var worldX = stamp.Center.X + ((1.5f * stamp.Radius) * MathF.Cos(angle));
            var worldY = stamp.Center.Y + ((1.5f * stamp.Radius) * MathF.Sin(angle));
            var tx = Math.Clamp((int)MathF.Floor(((worldX / Scale) * 4f)), 0, layer.ExposureWidth - 1);
            var ty = Math.Clamp((int)MathF.Floor(((worldY / Scale) * 4f)), 0, layer.ExposureHeight - 1);

            Assert.True(layer.GetExposure(tx, ty) > 0, $"no exposure in direction {direction} at texel ({tx},{ty})");
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 6)]
    [InlineData(10, 1)]
    [InlineData(10, 6)]
    public void RaisedGroundShowsDirtInProportionToItsTotalRise(int borderWidth, int stampCount)
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, borderWidth);
        var stamp = Stamp(60 - borderWidth, 50 - borderWidth, radiusCells: 5f, depth: 1f);

        for (var i = 0; i < stampCount; i++)
        {
            layer.Apply(stamp);
        }

        float Rise(int x, int y) => MathF.Max(layer.GetDelta(x, y), 0f);
        var fullDirt = 0;

        for (var ty = 100; ty < 300; ty++)
        {
            for (var tx = 140; tx < 340; tx++)
            {
                var latticeX = (tx + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell;
                var latticeY = (ty + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell;
                var x = (int)latticeX;
                var y = (int)latticeY;
                var top = float.Lerp(Rise(x, y), Rise(x + 1, y), latticeX - x);
                var bottom = float.Lerp(Rise(x, y + 1), Rise(x + 1, y + 1), latticeX - x);
                var rise = float.Lerp(top, bottom, latticeY - y);
                var expected = 255f * Math.Clamp(rise / TerrainExcavationRules.Default.EjectaExposureThickness, 0f, 1f);
                var actual = layer.GetExposure(tx, ty);
                var distance = Vector2.Distance(new Vector2(latticeX, latticeY), new Vector2(60f, 50f));

                Assert.True(actual >= expected - 1f, $"texel ({tx},{ty}) rose {rise} m but its exposure is {actual}, not {expected}");

                // Outside the bowl's dirt disc, only raised ground shows dirt.
                if (distance > 5f * 1.2f)
                {
                    Assert.True(actual <= expected + 1f, $"texel ({tx},{ty}) rose {rise} m but its exposure is {actual}, not {expected}");
                    fullDirt += actual == 255 ? 1 : 0;
                }
            }
        }

        // One hit thins out below full dirt beyond the disc. Repeated hits build the ring up to it.
        Assert.Equal(stampCount > 1, fullDirt > 1000);
    }

    [Fact]
    public void ResultBoundsCoverTheEjectaExtentAndEveryChangedVertex()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);

        var result = layer.Apply(stamp);

        Assert.True(result.LatticeBounds.Width >= 30, $"width={result.LatticeBounds.Width}");
        Assert.True(result.LatticeBounds.Height >= 30, $"height={result.LatticeBounds.Height}");

        var changed = 0;

        for (var y = 0; y < LatticeCountY; y++)
        {
            for (var x = 0; x < LatticeCountX; x++)
            {
                if (layer.GetDelta(x, y) == 0)
                {
                    continue;
                }

                changed++;

                Assert.True(x >= result.LatticeBounds.X && x <= (result.LatticeBounds.X + result.LatticeBounds.Width) - 1, $"vertex ({x},{y}) outside bounds in x");
                Assert.True(y >= result.LatticeBounds.Y && y <= (result.LatticeBounds.Y + result.LatticeBounds.Height) - 1, $"vertex ({x},{y}) outside bounds in y");
            }
        }

        Assert.Equal(changed, result.ChangedVertices);
    }

    private sealed class BlockFilter : ITerrainDepositFilter
    {
        public bool CanDeposit(int x, int y) => !(x >= 66 && x <= 68 && y >= 48 && y <= 52);
    }

    private static int Cm(float metres) => (int)MathF.Round(metres * 100f);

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

    // Fresh layer with one stamp: every excavated vertex keeps DeltaCm == -ExcavationCm, so -GetDelta is the removed depth.
    private static long RemovedCm(TerrainDeformationLayer layer)
    {
        long sum = 0;

        for (var y = 0; y < LatticeCountY; y++)
        {
            for (var x = 0; x < LatticeCountX; x++)
            {
                if (layer.GetExcavation(x, y) > 0)
                {
                    sum += Cm(-layer.GetDelta(x, y));
                }
            }
        }

        return sum;
    }

    private static TerrainDeformationStamp Stamp(float latticeX, float latticeY, float radiusCells, float depth) =>
        new(new Vector2(latticeX * Scale, latticeY * Scale), radiusCells * Scale, depth);

    private static float Distance(int x, int y, TerrainDeformationStamp stamp)
    {
        var dx = (x * Scale) - stamp.Center.X;
        var dy = (y * Scale) - stamp.Center.Y;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    private static float TexelDistance(int texelX, int texelY, TerrainDeformationStamp stamp)
    {
        var worldX = ((texelX + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell) * Scale;
        var worldY = ((texelY + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell) * Scale;
        var dx = worldX - stamp.Center.X;
        var dy = worldY - stamp.Center.Y;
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
