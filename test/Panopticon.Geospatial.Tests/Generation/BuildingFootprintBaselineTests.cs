#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Projection;
using Panopticon.Geospatial.Tests.Features;
using Xunit;

namespace Panopticon.Geospatial.Tests.Generation;

public class BuildingFootprintBaselineTests
{
    private const double OriginEasting = 100000d;

    private const double OriginNorthing = 6000000d;

    private const int CoresPerAxis = 128;

    private static readonly WgsTransverseMercatorTransformer Transformer = new();

    private static readonly TerrainMaskFlags Both = TerrainMaskFlags.Impassable | TerrainMaskFlags.Unbuildable;

    [Fact]
    public void FootprintSampleCells_MatchTheSampleMaskOfTheSameFeatureOnAnObliqueShape()
    {
        var grid = FeatureMappingTestSupport.CreateGrid();
        var footprint = Footprint("house", [(101d, 100d), (163d, 104d), (141d, 171d), (103d, 146d)]);
        var features = MapRegions(grid, [footprint], FootprintRules());
        var polygon = (GeoPolygon)features.Single(feature => feature.Kind == GeneratedFeatureKind.Passability).Geometry;

        var expected = GlobalCells(GenerateAll(grid, features), TerrainMaskFlags.Impassable);
        var attributed = TerrainMaskGenerator.FootprintSampleCells(polygon, grid.ChunksX * CoresPerAxis + 1, grid.ChunksY * CoresPerAxis + 1);

        Assert.NotEmpty(expected);
        Assert.Equal(expected.OrderBy(c => c.X).ThenBy(c => c.Y), attributed.OrderBy(c => c.X).ThenBy(c => c.Y));
    }

    [Fact]
    public void WithBaseline_CarriesFootprintOnlyCellsWithoutBaselineAndSharedCellsWithBaseline()
    {
        // The house covers samples 10..13 and the lake covers samples 20..22 on the 0,0 chunk.
        var grid = FeatureMappingTestSupport.CreateGrid();
        var house = MapRegions(grid, [Footprint("house", [(100d, 100d), (130d, 100d), (130d, 130d), (100d, 130d)])], FootprintRules());
        var lake = MapRegions(grid, [Square("lake", 200d, 200d, 220d, 220d)], [new FeatureMappingRule("vectors", ManifestFeatureTarget.Water, ManifestFeatureGeometry.Polygon)]);
        var footprintsAndWater = new List<GeneratedFeature>([.. house, .. lake]);
        var final = GenerateAll(grid, footprintsAndWater).Single(c => c.ChunkX == 0 && c.ChunkY == 0);
        var baseline = GenerateAll(grid, lake).Single(c => c.ChunkX == 0 && c.ChunkY == 0);

        var combined = TerrainMaskGenerator.WithBaseline(final, baseline);

        // Footprint-only cell: final bits set, baseline bits clear.
        Assert.Equal(Both, combined.GetFlags(11, 11));

        // Water-only cell: the final bits are set by the water, and the baseline bits repeat them in 2 and 3.
        Assert.Equal((TerrainMaskFlags)0x0F, combined.GetFlags(21, 21));
    }

    [Fact]
    public void WithBaseline_OfFootprintOnlyLeavesBaselineBitsClear()
    {
        var grid = FeatureMappingTestSupport.CreateGrid();
        var house = MapRegions(grid, [Footprint("house", [(100d, 100d), (130d, 100d), (130d, 130d), (100d, 130d)])], FootprintRules());
        var final = GenerateAll(grid, house).Single(c => c.ChunkX == 0 && c.ChunkY == 0);
        var baseline = GenerateAll(grid, []).Single(c => c.ChunkX == 0 && c.ChunkY == 0);

        var combined = TerrainMaskGenerator.WithBaseline(final, baseline);

        Assert.Equal(Both, combined.GetFlags(11, 11));
        Assert.Equal(TerrainMaskFlags.None, combined.GetFlags(0, 0));
    }

    [Fact]
    public void IsFootprint_RequiresPolygonMaskKindAndCleabsIdentity()
    {
        var polygon = new GeoPolygon(Ring(new Vector2d(0, 0), new Vector2d(10, 0), new Vector2d(10, 10)));
        var withIdentity = new Dictionary<string, string> { [BuildingFootprintPolicy.CleabsAttribute] = "BATIMENT1" };

        Assert.True(BuildingFootprintPolicy.IsFootprint(Feature(GeneratedFeatureKind.Passability, polygon, withIdentity)));
        Assert.True(BuildingFootprintPolicy.IsFootprint(Feature(GeneratedFeatureKind.Buildability, polygon, withIdentity)));
        Assert.False(BuildingFootprintPolicy.IsFootprint(Feature(GeneratedFeatureKind.Passability, polygon, new Dictionary<string, string>())));
        Assert.False(BuildingFootprintPolicy.IsFootprint(Feature(GeneratedFeatureKind.Water, polygon, withIdentity)));
    }

    private static GeneratedFeature Feature(GeneratedFeatureKind kind, GeoPolygon polygon, IReadOnlyDictionary<string, string> attributes)
    {
        return new GeneratedFeature(kind, polygon, "src", "feature", "part", 0, attributes, passable: kind == GeneratedFeatureKind.Passability ? false : null, buildable: kind == GeneratedFeatureKind.Buildability ? false : null);
    }

    private static HashSet<(int X, int Y)> GlobalCells(IReadOnlyList<TerrainMaskChunk> chunks, TerrainMaskFlags bit)
    {
        var cells = new HashSet<(int X, int Y)>();
        foreach (var chunk in chunks)
        {
            for (var y = 0; y < CoresPerAxis + 1; y++)
            {
                for (var x = 0; x < CoresPerAxis + 1; x++)
                {
                    if (chunk.GetFlags(x, y).HasFlag(bit))
                    {
                        cells.Add((chunk.ChunkX * CoresPerAxis + x, chunk.ChunkY * CoresPerAxis + y));
                    }
                }
            }
        }

        return cells;
    }

    private static FeatureMappingRule[] FootprintRules()
    {
        return
        [
            new("vectors", ManifestFeatureTarget.Passability, ManifestFeatureGeometry.Polygon, Passable: false),
            new("vectors", ManifestFeatureTarget.Buildability, ManifestFeatureGeometry.Polygon, Buildable: false),
        ];
    }

    private static GeospatialFeature Footprint(string featureId, (double X, double Y)[] corners)
    {
        var ring = corners.Select(c => new Vector2d(OriginEasting + c.X, OriginNorthing + c.Y)).ToArray();
        return new GeospatialFeature("vectors", featureId, new GeoPolygon(Ring(ring)), FeatureMappingTestSupport.Tm4);
    }

    private static GeospatialFeature Square(string featureId, double minX, double minY, double maxX, double maxY)
    {
        return Footprint(featureId, [(minX, minY), (maxX, minY), (maxX, maxY), (minX, maxY)]);
    }

    private static GeoRing Ring(params Vector2d[] corners)
    {
        var positions = corners.Select(p => new GeoPosition(p)).ToList();
        positions.Add(positions[0]);
        return new GeoRing(positions);
    }

    private static IReadOnlyList<GeneratedFeature> MapRegions(
        LocalMapGrid grid,
        IReadOnlyList<GeospatialFeature> sources,
        IReadOnlyList<FeatureMappingRule> rules)
    {
        var diagnostics = new GeoDiagnosticBag();
        var local = FeatureClipper.Clip(sources, grid, Transformer, diagnostics);
        var mapped = FeatureMapper.Map(local, rules, FeatureMappingTestSupport.ConstantSampler(0d), diagnostics);

        Assert.False(diagnostics.HasErrors);

        return mapped;
    }

    private static IReadOnlyList<TerrainMaskChunk> GenerateAll(LocalMapGrid grid, IReadOnlyList<GeneratedFeature>? features)
    {
        var diagnostics = new GeoDiagnosticBag();
        var chunks = new List<TerrainMaskChunk>();

        for (var cy = 0; cy < grid.ChunksY; cy++)
        {
            for (var cx = 0; cx < grid.ChunksX; cx++)
            {
                var chunk = TerrainMaskGenerator.Generate(grid, FeatureMappingTestSupport.FlatChunk(cx, cy), features, diagnostics: diagnostics);
                Assert.NotNull(chunk);
                chunks.Add(chunk!);
            }
        }

        Assert.False(diagnostics.HasErrors);

        return chunks;
    }
}
