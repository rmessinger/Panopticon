#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Data.Map;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Panopticon.Terrain.Cdlod;
using Xunit;

namespace Panopticon.Simulation.Tests.Terrain;

public sealed class CdlodDrapeCoverageTests
{
    private const int Width = 529;
    private const int Height = 513;

    [Fact]
    public void EmptyCoverageIntersectsNothing()
    {
        var coverage = CdlodDrapeCoverage.Create(Width, Height, Array.Empty<RectangleF>());

        Assert.True(coverage.IsEmpty);
        Assert.False(coverage.Intersects(new Rectangle(0, 0, 17, 17)));
        Assert.False(CdlodDrapeCoverage.Empty.Intersects(new Rectangle(0, 0, Width, Height)));
    }

    [Fact]
    public void FootprintInsideOneCellMarksOnlyThatCellWithPadding()
    {
        // Points 39..42 after one-lattice-cell padding all fall in cell 2 (points 32..47).
        var coverage = CdlodDrapeCoverage.Create(Width, Height, new[] { new RectangleF(40f, 40f, 1f, 1f) });

        Assert.False(coverage.IsEmpty);
        Assert.True(coverage.Intersects(new Rectangle(32, 32, 17, 17)));
        Assert.False(coverage.Intersects(new Rectangle(0, 0, 17, 17)));
        Assert.False(coverage.Intersects(new Rectangle(48, 48, 17, 17)));
        Assert.False(coverage.Intersects(new Rectangle(48, 0, 17, 17)));
        Assert.False(coverage.Intersects(new Rectangle(0, 48, 17, 17)));
    }

    [Fact]
    public void PaddingReachesNeighbouringCellAcrossBoundary()
    {
        // Points 14..18 after padding span cells 0 and 1.
        var coverage = CdlodDrapeCoverage.Create(Width, Height, new[] { new RectangleF(15.5f, 100f, 1f, 1f) });

        Assert.True(coverage.Intersects(new Rectangle(0, 96, 17, 17)));
        Assert.True(coverage.Intersects(new Rectangle(16, 96, 17, 17)));
        Assert.False(coverage.Intersects(new Rectangle(32, 96, 17, 17)));
    }

    [Fact]
    public void FootprintOutsideLatticeIsIgnored()
    {
        var coverage = CdlodDrapeCoverage.Create(
            Width,
            Height,
            new[] { new RectangleF(-500f, -500f, 10f, 10f), new RectangleF(10000f, 10000f, 5f, 5f) });

        Assert.True(coverage.IsEmpty);
        Assert.False(coverage.Intersects(new Rectangle(0, 0, Width, Height)));
    }

    [Fact]
    public void NodeExtentStraddlingLatticeEdgeIntersectsEdgeCells()
    {
        // Footprint on the last lattice column/row, which lies in the final (partial) cell column/row.
        var coverage = CdlodDrapeCoverage.Create(Width, Height, new[] { new RectangleF(Width - 2f, Height - 2f, 1f, 1f) });

        Assert.Equal(new Rectangle(512, 512, 17, 1), new CdlodNode(32, 32, 0).ClippedExtent(Width, Height));
        Assert.True(coverage.Intersects(new CdlodNode(32, 32, 0).ClippedExtent(Width, Height)));
        Assert.False(coverage.Intersects(new CdlodNode(0, 0, 0).ClippedExtent(Width, Height)));
    }

    [Fact]
    public void PrefixSumAnswerMatchesBruteForceOnRandomRectangles()
    {
        var random = new Random(1253);
        var footprints = new List<RectangleF>();
        for (var i = 0; i < 40; i++)
        {
            var x = (float)random.NextDouble() * Width;
            var y = (float)random.NextDouble() * Height;
            var w = (float)random.NextDouble() * 60f;
            var h = (float)random.NextDouble() * 60f;
            footprints.Add(new RectangleF(x, y, w, h));
        }

        var coverage = CdlodDrapeCoverage.Create(Width, Height, footprints);

        for (var i = 0; i < 300; i++)
        {
            var level = random.Next(0, 6);
            var span = 16 << level;
            var nx = random.Next(0, (Width - 1) / span + 1);
            var ny = random.Next(0, (Height - 1) / span + 1);
            var extent = new CdlodNode(nx, ny, level).ClippedExtent(Width, Height);

            Assert.Equal(BruteForceIntersects(footprints, extent, Width, Height), coverage.Intersects(extent));
        }
    }

    [Fact]
    public void ProviderReturnsDrapeScaleInsideCoverageAndOneOutside()
    {
        var map = CreateFlatHeightMap(Width, Height);
        var provider = new CachedHeightRangeProvider(map);
        provider.SetDrapeCoverage(CdlodDrapeCoverage.Create(Width, Height, new[] { new RectangleF(200f, 200f, 20f, 20f) }));

        var inside = new CdlodNode(12, 12, 0);
        var outside = new CdlodNode(0, 0, 0);

        Assert.Equal(CdlodDrapeCoverage.DrapeErrorScale, provider.GetErrorScale(inside));
        Assert.Equal(1f, provider.GetErrorScale(outside));
        Assert.Equal(64f, CdlodDrapeCoverage.DrapeErrorScale);
    }

    [Fact]
    public void ProviderWithoutCoverageReturnsUnitScale()
    {
        var provider = new CachedHeightRangeProvider(CreateFlatHeightMap(Width, Height));

        Assert.Equal(1f, provider.GetErrorScale(new CdlodNode(12, 12, 0)));
    }

    private static bool BruteForceIntersects(IReadOnlyList<RectangleF> footprints, Rectangle extent, int width, int height)
    {
        foreach (var footprint in footprints)
        {
            // Padded point range, clipped to the lattice, matching the coverage definition.
            var left = Math.Max(0, (int)Math.Floor(footprint.Left) - 1);
            var right = Math.Min(width - 1, (int)Math.Ceiling(footprint.Right) + 1);
            var top = Math.Max(0, (int)Math.Floor(footprint.Top) - 1);
            var bottom = Math.Min(height - 1, (int)Math.Ceiling(footprint.Bottom) + 1);
            if (left > right || top > bottom)
            {
                continue;
            }

            // Cell-level test: the node's points and the padded footprint share a 16-point cell.
            var nodeCellsX = (extent.X / 16, (extent.Right - 1) / 16);
            var nodeCellsY = (extent.Y / 16, (extent.Bottom - 1) / 16);
            var fpCellsX = (left / 16, right / 16);
            var fpCellsY = (top / 16, bottom / 16);

            if (nodeCellsX.Item1 <= fpCellsX.Item2 && fpCellsX.Item1 <= nodeCellsX.Item2
                && nodeCellsY.Item1 <= fpCellsY.Item2 && fpCellsY.Item1 <= nodeCellsY.Item2)
            {
                return true;
            }
        }

        return false;
    }

    private static HeightMap CreateFlatHeightMap(int width, int height)
    {
        var elevations = new ushort[width + 1, height + 1];
        return new HeightMap(HeightMapData.Create16Bit(0, elevations));
    }
}
