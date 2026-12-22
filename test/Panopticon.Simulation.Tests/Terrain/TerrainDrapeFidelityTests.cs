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

public sealed class TerrainDrapeFidelityTests
{
    private const int LatticeWidth = 529;
    private const int LatticeHeight = 513;
    private const float ToleranceMeters = 0.01f;
    private const float ProjectedScale = 1000f;
    // At 400 m the 2 px threshold leaves nodes with ~0.2 to 0.5 m of height range coarse, so the unscaled
    // selection deviates; the 64x drape scale refines the footprint to LOD0.
    private const float EyeHeightMeters = 400f;

    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private static readonly Rectangle FootprintPoints = new(200, 180, 90, 90);

    private static readonly RectangleF FootprintLattice = new(200f, 180f, 90f, 90f);

    [Fact]
    public void DrapedNodesMatchLatticeWithinToleranceWhenCoverageIsRegistered()
    {
        var map = CreateRollingHeightMap();
        var provider = new CachedHeightRangeProvider(map);
        provider.SetDrapeCoverage(CdlodDrapeCoverage.Create(map.Width, map.Height, new[] { FootprintLattice }));

        var selection = Select(map, provider);
        var deviation = MaxDeviationInFootprint(map, selection, FootprintPoints);

        Assert.True(deviation <= ToleranceMeters, $"Draped node deviates {deviation} m from the lattice (tolerance {ToleranceMeters} m).");
    }

    [Fact]
    public void SameFootprintWithoutCoverageExceedsTolerance()
    {
        var map = CreateRollingHeightMap();
        var provider = new CachedHeightRangeProvider(map);

        var selection = Select(map, provider);
        var deviation = MaxDeviationInFootprint(map, selection, FootprintPoints);

        Assert.True(deviation > ToleranceMeters, $"Expected the unscaled selection to exceed {ToleranceMeters} m, measured {deviation} m.");
    }

    [Fact]
    public void EmptyCoverageSelectsSameCutAsNoCoverage()
    {
        var map = CreateRollingHeightMap();
        var withoutCoverage = Select(map, new CachedHeightRangeProvider(map));

        var emptyProvider = new CachedHeightRangeProvider(map);
        emptyProvider.SetDrapeCoverage(CdlodDrapeCoverage.Create(map.Width, map.Height, Array.Empty<RectangleF>()));
        var withEmptyCoverage = Select(map, emptyProvider);

        Assert.Equal(withoutCoverage.Nodes, withEmptyCoverage.Nodes);
    }

    [Fact]
    public void FlatNodeStaysCoarseWhenDrapeScaleIsApplied()
    {
        const int width = 4109;
        var camera = Camera(new Vector3(20540f * S, 20540f * S, 500f * S), new Vector3(20540f * S, 20540f * S, 0f), Wide(), 1f);

        var plain = new CdlodQuadtree(width, width, new FlatProvider(1f), 4096, 2f).Select(camera);
        var scaled = new CdlodQuadtree(width, width, new FlatProvider(CdlodDrapeCoverage.DrapeErrorScale), 4096, 2f).Select(camera);

        var node = Assert.Single(scaled.Nodes).Node;
        Assert.Equal(9, node.Level);
        Assert.Equal(plain.Nodes, scaled.Nodes);
    }

    private static CdlodSelection Select(HeightMap map, CachedHeightRangeProvider provider)
    {
        var quadtree = new CdlodQuadtree(map.Width, map.Height, provider, 4096, 2f);
        return quadtree.Select(CameraOver(FootprintLattice));
    }

    private static CdlodCamera CameraOver(RectangleF footprint)
    {
        var centerX = (footprint.X + (footprint.Width / 2f)) * HeightMap.HorizontalScale;
        var centerY = (footprint.Y + (footprint.Height / 2f)) * HeightMap.HorizontalScale;
        var position = new Vector3(centerX, centerY, EyeHeightMeters);
        return Camera(position, new Vector3(centerX, centerY, 0f), Wide(), ProjectedScale);
    }

    private static HeightMap CreateRollingHeightMap()
    {
        var elevations = new ushort[LatticeWidth + 1, LatticeHeight + 1];
        for (var y = 0; y <= LatticeHeight; y++)
        {
            for (var x = 0; x <= LatticeWidth; x++)
            {
                // 16-bit elevations: 12 units ~ 0.14 m. Wavelengths span ~9 to ~57 lattice cells.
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

    private static float MaxDeviationInFootprint(HeightMap map, CdlodSelection selection, Rectangle footprint)
    {
        var bands = selection.Nodes.ToDictionary(
            selected => selected.Node,
            selected => TerrainPatchStreamer.QuantizeMorphBand(selected.MorphFactor));

        var max = 0f;
        foreach (var selected in selection.Nodes)
        {
            var extent = selected.Node.ClippedExtent(map.Width, map.Height);
            if (!PointRangesIntersect(extent, footprint))
            {
                continue;
            }

            var geometry = BuildGeometry(map, selected, bands);
            for (var y = extent.Y; y < extent.Bottom; y++)
            {
                for (var x = extent.X; x < extent.Right; x++)
                {
                    var surface = SurfaceHeight(selected.Node, geometry.Positions, x, y);
                    max = MathF.Max(max, MathF.Abs(surface - map.GetHeight(x, y)));
                }
            }
        }

        return max;
    }

    // Mirrors Terrain.CreateStreamedPatch: quantized morph bands for the node and its coarse neighbours.
    private static TerrainPatchGeometryResult BuildGeometry(
        HeightMap map,
        CdlodSelectedNode selected,
        IReadOnlyDictionary<CdlodNode, int> bands)
    {
        return TerrainPatchGeometry.Build(
            map,
            selected.Node,
            TerrainPatchStreamer.QuantizeMorph(bands[selected.Node]),
            selected.CoarserEdges,
            edge => bands.TryGetValue(TerrainPatchGeometry.GetCoarseNeighbour(selected.Node, edge), out var band)
                ? TerrainPatchStreamer.QuantizeMorph(band)
                : (float?)null,
            map);
    }

    // Evaluates the patch surface at a lattice point by interpolating the grid triangles with the
    // diagonal used by TerrainPatchGeometry.Build: (i0,i1,i2) and (i2,i1,i3).
    private static float SurfaceHeight(CdlodNode node, Vector3[] positions, int x, int y)
    {
        const int grid = TerrainPatchGeometry.GridSize;
        const int intervals = TerrainPatchGeometry.Intervals;
        var step = 1 << node.Level;
        var originX = (long)node.X * ((long)intervals << node.Level);
        var originY = (long)node.Y * ((long)intervals << node.Level);

        var u = (x - originX) / (float)step;
        var v = (y - originY) / (float)step;
        var ix = Math.Min((int)MathF.Floor(u), intervals - 1);
        var iy = Math.Min((int)MathF.Floor(v), intervals - 1);
        var fu = u - ix;
        var fv = v - iy;

        var z00 = positions[(iy * grid) + ix].Z;
        var z10 = positions[(iy * grid) + ix + 1].Z;
        var z01 = positions[((iy + 1) * grid) + ix].Z;
        var z11 = positions[((iy + 1) * grid) + ix + 1].Z;

        if (fu + fv <= 1f)
        {
            return z00 + (fu * (z10 - z00)) + (fv * (z01 - z00));
        }

        return z11 + ((1f - fu) * (z01 - z11)) + ((1f - fv) * (z10 - z11));
    }

    private static bool PointRangesIntersect(Rectangle extent, Rectangle footprint)
    {
        return extent.X < footprint.Right
            && footprint.X < extent.Right
            && extent.Y < footprint.Bottom
            && footprint.Y < extent.Bottom;
    }

    private static CdlodCamera Camera(Vector3 position, Vector3 target, Matrix4x4 projection, float projectedScale)
    {
        var view = Matrix4x4.CreateLookAt(position, target, Vector3.UnitY);
        return new CdlodCamera(position, new BoundingFrustum(view * projection), projectedScale);
    }

    private static Matrix4x4 Wide()
    {
        return Matrix4x4.CreateOrthographic(60000f * S, 60000f * S, 1f * S, 1000000f * S);
    }

    private sealed class FlatProvider(float errorScale) : ICdlodErrorProvider
    {
        public (float Min, float Max) GetHeightRange(CdlodNode node) => (0f, 0f);

        public float GetErrorScale(CdlodNode node) => errorScale;
    }
}
