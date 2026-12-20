using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class TerrainDeformationLayerExposureTests
{
    private const int Stride = MapChunkGeometry.IntervalsPerChunkAxis;

    private const int LatticeCountX = (2 * Stride) + 37;

    private const int LatticeCountY = Stride + 53;

    private const float Scale = HeightMap.HorizontalScale;

    private const float DirtRadiusScale = 1.2f;

    [Fact]
    public void ExposureIsFullAtCentreAndZeroBeyondTheEdge()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var dirtRadius = stamp.Radius * DirtRadiusScale;

        var result = layer.Apply(stamp);

        Assert.True(result.ChangedVertices > 0);
        var centreTexelX = (int)MathF.Floor((stamp.Center.X / Scale) * TerrainDeltaTile.ExposureTexelsPerCell);
        var centreTexelY = (int)MathF.Floor((stamp.Center.Y / Scale) * TerrainDeltaTile.ExposureTexelsPerCell);
        Assert.Equal(255, layer.GetExposure(centreTexelX, centreTexelY));

        // Beyond the ejecta ring plus its interpolation tail no texel can hold ejecta exposure.
        var reach = (2.5f * stamp.Radius) + (2f * Scale);
        var reachTexels = (int)MathF.Ceiling((reach / Scale) * TerrainDeltaTile.ExposureTexelsPerCell);
        var minX = Math.Max(0, centreTexelX - reachTexels);
        var minY = Math.Max(0, centreTexelY - reachTexels);
        var maxX = Math.Min(layer.ExposureWidth - 1, centreTexelX + reachTexels);
        var maxY = Math.Min(layer.ExposureHeight - 1, centreTexelY + reachTexels);
        var fullCount = 0;
        var zeroCount = 0;

        for (var ty = minY; ty <= maxY; ty++)
        {
            for (var tx = minX; tx <= maxX; tx++)
            {
                var distance = TexelDistance(tx, ty, stamp);

                if (distance < 0.7f * dirtRadius)
                {
                    Assert.Equal(255, layer.GetExposure(tx, ty));
                    fullCount++;
                }
                else if (distance >= reach)
                {
                    Assert.Equal(0, layer.GetExposure(tx, ty));
                    zeroCount++;
                }
            }
        }

        Assert.True(fullCount > 0);
        Assert.True(zeroCount > 0);

        for (var direction = 0; direction < 8; direction++)
        {
            var angle = direction * MathF.PI / 4f;
            var worldX = stamp.Center.X + (1.5f * stamp.Radius * MathF.Cos(angle));
            var worldY = stamp.Center.Y + (1.5f * stamp.Radius * MathF.Sin(angle));
            var texelX = (int)MathF.Floor((worldX / Scale) * TerrainDeltaTile.ExposureTexelsPerCell);
            var texelY = (int)MathF.Floor((worldY / Scale) * TerrainDeltaTile.ExposureTexelsPerCell);

            Assert.True(layer.GetExposure(texelX, texelY) > 0, $"No exposure in direction {direction} at texel ({texelX},{texelY}).");
        }
    }

    [Fact]
    public void ExposureComposesByMaxIndependentOfOrder()
    {
        // Ejecta thickness depends on impact order, so order independence is asserted without ejecta.
        var first = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var second = Stamp(64, 53, radiusCells: 5f, depth: 2f);
        var noEjecta = TerrainExcavationRules.Default with { EjectaFactor = 0f };

        var forward = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, noEjecta);
        var changedFirst = forward.Apply(first);
        var changedSecond = forward.Apply(second);
        var reverse = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, noEjecta);
        reverse.Apply(second);
        reverse.Apply(first);
        var onlyFirst = ApplyToFreshLayer(noEjecta, first);
        var onlySecond = ApplyToFreshLayer(noEjecta, second);
        var left = Math.Min(changedFirst.ExposureTexelBounds.Left, changedSecond.ExposureTexelBounds.Left) - 4;
        var top = Math.Min(changedFirst.ExposureTexelBounds.Top, changedSecond.ExposureTexelBounds.Top) - 4;
        var right = Math.Max(changedFirst.ExposureTexelBounds.Right, changedSecond.ExposureTexelBounds.Right) + 3;
        var bottom = Math.Max(changedFirst.ExposureTexelBounds.Bottom, changedSecond.ExposureTexelBounds.Bottom) + 3;

        for (var ty = Math.Max(0, top); ty <= Math.Min(forward.ExposureHeight - 1, bottom); ty++)
        {
            for (var tx = Math.Max(0, left); tx <= Math.Min(forward.ExposureWidth - 1, right); tx++)
            {
                var expected = Math.Max(onlyFirst.GetExposure(tx, ty), onlySecond.GetExposure(tx, ty));
                Assert.Equal(expected, forward.GetExposure(tx, ty));
                Assert.Equal(expected, reverse.GetExposure(tx, ty));
            }
        }
    }

    [Fact]
    public void ZeroDepthStampChangesNoVerticesOrTexels()
    {
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var first = layer.Apply(stamp);
        var versionAfterFirst = layer.Version;
        var before = Snapshot(layer, first.ExposureTexelBounds);

        // A zero-depth stamp changes nothing, even with ejecta inside the disc.
        var second = layer.Apply(Stamp(60, 50, radiusCells: 6f, depth: 0f));

        Assert.True(first.ChangedVertices > 0);
        Assert.Equal(0, second.ChangedVertices);
        Assert.Equal(0, second.ExposureTexelBounds.Width);
        Assert.Equal(versionAfterFirst, layer.Version);
        Assert.Equal(before, Snapshot(layer, first.ExposureTexelBounds));
    }

    [Fact]
    public void OnlyIntersectingTilesAllocateAnExposureMask()
    {
        var firstStamp = Stamp(40, 40, radiusCells: 2f, depth: 0.5f);
        var secondStamp = Stamp(120, 50, radiusCells: 3f, depth: 1f);
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);

        layer.Apply(firstStamp);

        Assert.Equal(new[] { new TerrainDeltaTileKey(2, 2) }, layer.Tiles.Keys.ToArray());
        Assert.NotNull(layer.Tiles[new TerrainDeltaTileKey(2, 2)].Exposure);
        Assert.Equal(TerrainDeltaTile.ExposureTexelCount, layer.Tiles[new TerrainDeltaTileKey(2, 2)].Exposure.Length);
        Assert.Equal(0, layer.GetExposure(100, 100));

        layer.Apply(secondStamp);

        foreach (var tile in layer.Tiles.Values)
        {
            Assert.NotNull(tile.Exposure);
        }

        var onlyFirst = ApplyToFreshLayer(firstStamp);
        var onlySecond = ApplyToFreshLayer(secondStamp);
        Assert.Equal(
            onlyFirst.Tiles.Keys.Union(onlySecond.Tiles.Keys).OrderBy(key => key.Tx).ThenBy(key => key.Ty),
            layer.Tiles.Keys.OrderBy(key => key.Tx).ThenBy(key => key.Ty));
    }

    [Fact]
    public void ExposureTexelBoundsCoversEveryChangedTexel()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);

        var result = layer.Apply(stamp);

        Assert.True(result.ChangedVertices > 0);
        var bounds = result.ExposureTexelBounds;

        for (var ty = 0; ty < layer.ExposureHeight; ty++)
        {
            for (var tx = 0; tx < layer.ExposureWidth; tx++)
            {
                if (layer.GetExposure(tx, ty) > 0)
                {
                    Assert.InRange(tx, bounds.Left, bounds.Right - 1);
                    Assert.InRange(ty, bounds.Top, bounds.Bottom - 1);
                }
            }
        }
    }

    [Fact]
    public void ExposureIsStableForTheSameStamp()
    {
        var stamp = Stamp(60, 50, radiusCells: 6f, depth: 1.5f);
        var first = ApplyToFreshLayer(stamp);
        var second = ApplyToFreshLayer(stamp);

        for (var ty = 160; ty <= 240; ty++)
        {
            for (var tx = 200; tx <= 280; tx++)
            {
                Assert.Equal(first.GetExposure(tx, ty), second.GetExposure(tx, ty));
            }
        }
    }

    [Fact]
    public void CopyExposureMatchesGetExposureAndZeroesUntouchedTiles()
    {
        var layer = ApplyToFreshLayer(Stamp(60, 50, radiusCells: 6f, depth: 1.5f));
        var texelBounds = new Rectangle(190, 190, 70, 20);
        var destination = new byte[texelBounds.Width * texelBounds.Height];

        layer.CopyExposure(texelBounds, destination);

        for (var row = 0; row < texelBounds.Height; row++)
        {
            for (var column = 0; column < texelBounds.Width; column++)
            {
                Assert.Equal(
                    layer.GetExposure(texelBounds.X + column, texelBounds.Y + row),
                    destination[(row * texelBounds.Width) + column]);
            }
        }
    }

    [Fact]
    public void CopyExposureAcceptsARectangleEndingOnTheGridEdge()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var stamp = Stamp(LatticeCountX - 3, LatticeCountY - 3, radiusCells: 4f, depth: 1f);

        var result = layer.Apply(stamp);

        Assert.True(result.ChangedVertices > 0);
        Assert.Equal(layer.ExposureWidth, result.ExposureTexelBounds.Right);
        Assert.Equal(layer.ExposureHeight, result.ExposureTexelBounds.Bottom);
        var full = new byte[layer.ExposureWidth * layer.ExposureHeight];
        layer.CopyExposure(new Rectangle(0, 0, layer.ExposureWidth, layer.ExposureHeight), full);

        for (var ty = result.ExposureTexelBounds.Top; ty < result.ExposureTexelBounds.Bottom; ty++)
        {
            for (var tx = result.ExposureTexelBounds.Left; tx < result.ExposureTexelBounds.Right; tx++)
            {
                Assert.Equal(layer.GetExposure(tx, ty), full[(ty * layer.ExposureWidth) + tx]);
            }
        }

        var centreTexelX = (int)MathF.Floor((stamp.Center.X / Scale) * TerrainDeltaTile.ExposureTexelsPerCell);
        var centreTexelY = (int)MathF.Floor((stamp.Center.Y / Scale) * TerrainDeltaTile.ExposureTexelsPerCell);
        Assert.True(layer.GetExposure(layer.ExposureWidth - 1, centreTexelY) > 0);
        Assert.True(layer.GetExposure(centreTexelX, layer.ExposureHeight - 1) > 0);
    }

    [Fact]
    public void ApplyRejectsExposureArgumentsOutOfRange()
    {
        var layer = ApplyToFreshLayer(Stamp(60, 50, radiusCells: 6f, depth: 1.5f));

        Assert.Throws<ArgumentOutOfRangeException>(() => layer.GetExposure(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => layer.GetExposure(layer.ExposureWidth, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => layer.CopyExposure(new Rectangle(0, 0, 4, 4), new byte[15]));
    }

    [Fact]
    public void StampThatChangesNoHeightWritesNoExposure()
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0);
        var first = layer.Apply(Stamp(60, 50, radiusCells: 6f, depth: 1.5f));
        var before = Snapshot(layer, first.ExposureTexelBounds);

        var second = layer.Apply(Stamp(60, 50, radiusCells: 3f, depth: 0f));

        Assert.True(first.ChangedVertices > 0);
        Assert.Equal(0, second.ChangedVertices);
        Assert.Equal(0, second.ExposureTexelBounds.Width);
        Assert.Equal(before, Snapshot(layer, first.ExposureTexelBounds));
    }

    private static float TexelDistance(int texelX, int texelY, TerrainDeformationStamp stamp)
    {
        var worldX = ((texelX + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell) * Scale;
        var worldY = ((texelY + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell) * Scale;
        var dx = worldX - stamp.Center.X;
        var dy = worldY - stamp.Center.Y;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    private static TerrainDeformationLayer ApplyToFreshLayer(params TerrainDeformationStamp[] stamps) => ApplyToFreshLayer(TerrainExcavationRules.Default, stamps);

    private static TerrainDeformationLayer ApplyToFreshLayer(TerrainExcavationRules rules, params TerrainDeformationStamp[] stamps)
    {
        var layer = new TerrainDeformationLayer(LoadedStore(), LatticeCountX, LatticeCountY, Scale, 0, rules);

        foreach (var stamp in stamps)
        {
            layer.Apply(stamp);
        }

        return layer;
    }

    private static byte[] Snapshot(TerrainDeformationLayer layer, Rectangle bounds)
    {
        var left = Math.Max(0, bounds.Left - 4);
        var top = Math.Max(0, bounds.Top - 4);
        var width = Math.Min(layer.ExposureWidth, bounds.Right + 4) - left;
        var height = Math.Min(layer.ExposureHeight, bounds.Bottom + 4) - top;
        var destination = new byte[width * height];
        layer.CopyExposure(new Rectangle(left, top, width, height), destination);
        return destination;
    }

    private static TerrainDeformationStamp Stamp(float latticeX, float latticeY, float radiusCells, float depth) =>
        new(new Vector2(latticeX * Scale, latticeY * Scale), radiusCells * Scale, depth);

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
