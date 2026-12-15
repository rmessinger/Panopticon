using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NetTopologySuite.Geometries;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>
/// WP1165: pre-computed building structure on the default conversion path. Sections must partition each part's triangles,
/// elements must form an acyclic support graph rooted at the foundation, and mesh subdivision must keep per-material area and bounds.
/// </summary>
public sealed class GeneratedBuildingStructureTests
{
    private const string MapName = "structure-map";
    private const double RelativeTolerance = 1e-6;

    // Wide enough to span four structure cells per axis and tall enough for four storeys at the 3 m nominal height.
    private static readonly (double X, double Y)[] WideRectangle = [(100d, 100d), (180d, 100d), (180d, 160d), (100d, 160d)];

    private static readonly (double X, double Y)[] SkewedQuadrilateral = [(100d, 100d), (260d, 100d), (220d, 160d), (60d, 160d)];

    [Fact]
    public void DefaultConversion_EmitsStoreysCellsAndRoofSections()
    {
        var layers = ConvertBuilding(WideRectangle, BuildingAttributes(hauteur: 12d), buildingStructures: true, out var building);
        var structure = Assert.IsType<BuildingStructure>(building.Structure);

        // Nominal storey height in game units follows the payload transform: 3 m scaled by game units per metre.
        var nominal = 3d * building.HeightGameUnits / building.HeightMeters;
        var expectedStoreys = Math.Max(1, (int)Math.Round((building.EaveZ - building.BaseZ) / nominal));
        Assert.Equal(expectedStoreys, structure.StoreyCount);
        Assert.True(structure.StoreyCount >= 2, "The fixture must span at least two storeys.");
        Assert.Equal((building.EaveZ - building.BaseZ) / structure.StoreyCount, structure.StoreyHeight, 9);
        Assert.Equal(BuildingStructure.LatticeCellsPerCellAxis * 10d, structure.CellSize);
        Assert.Equal(12, structure.Sections.Count(section => section.Kind == BuildingSectionKind.Roof));
        Assert.Equal(12 * structure.StoreyCount, structure.Sections.Count(section => section.Kind == BuildingSectionKind.Storey));
        Assert.Equal(structure.Sections.Count, 12 * (structure.StoreyCount + 1));
        Assert.Equal(structure.Sections.Count, structure.Sections.Select(section => section.Id).Distinct().Count());
        Assert.All(structure.Sections.Where(section => section.Kind == BuildingSectionKind.Roof), section => Assert.Equal(structure.StoreyCount, section.Storey));
        Assert.All(structure.Sections.Where(section => section.Kind == BuildingSectionKind.Storey), section => Assert.InRange(section.Storey, 0, structure.StoreyCount - 1));
        AssertSectionIdsName(building, structure);
        Assert.NotEmpty(layers.MeshChunks);
    }

    [Theory]
    [InlineData("wide")]
    [InlineData("skewed")]
    public void Sections_PartitionEachPartsTrianglesExactly(string shape)
    {
        var footprint = shape == "wide" ? WideRectangle : SkewedQuadrilateral;
        ConvertBuilding(footprint, BuildingAttributes(hauteur: 12d), buildingStructures: true, out var building);
        var structure = Assert.IsType<BuildingStructure>(building.Structure);

        foreach (var part in building.Parts)
        {
            var partKeys = TriangleKeys(part.MeshRanges!);
            var sectionKeys = new HashSet<long>();
            var total = 0;

            foreach (var section in structure.Sections.Where(section => section.Id.StartsWith(part.PartStableId + "/", StringComparison.Ordinal)))
            {
                var keys = TriangleKeys(section.MeshRanges);
                total += keys.Count;
                sectionKeys.UnionWith(keys);
            }

            Assert.Equal(partKeys.Count, total);
            Assert.True(partKeys.SetEquals(sectionKeys), $"Sections of part {part.PartStableId} do not cover its triangles exactly once.");
        }
    }

    [Fact]
    public void Sections_MaskCellsMatchLatticeCoverageOfTheFootprint()
    {
        ConvertBuilding(WideRectangle, BuildingAttributes(hauteur: 12d), buildingStructures: true, out var building);
        var structure = Assert.IsType<BuildingStructure>(building.Structure);
        var footprint = new Polygon(new LinearRing(WideRectangle.Append(WideRectangle[0]).Select(point => new Coordinate(point.X, point.Y)).ToArray()));

        foreach (var section in structure.Sections)
        {
            var expected = new List<BuildingLatticeCell>();

            for (var offsetY = 0; offsetY < BuildingStructure.LatticeCellsPerCellAxis; offsetY++)
            {
                for (var offsetX = 0; offsetX < BuildingStructure.LatticeCellsPerCellAxis; offsetX++)
                {
                    var x = (section.CellX * BuildingStructure.LatticeCellsPerCellAxis) + offsetX;
                    var y = (section.CellY * BuildingStructure.LatticeCellsPerCellAxis) + offsetY;
                    var square = new Polygon(new LinearRing(
                    [
                        new Coordinate(x * 10d, y * 10d),
                        new Coordinate((x + 1) * 10d, y * 10d),
                        new Coordinate((x + 1) * 10d, (y + 1) * 10d),
                        new Coordinate(x * 10d, (y + 1) * 10d),
                        new Coordinate(x * 10d, y * 10d),
                    ]));

                    if (footprint.Intersects(square))
                    {
                        expected.Add(new BuildingLatticeCell(x, y));
                    }
                }
            }

            Assert.Equal(expected, section.MaskCells);
        }
    }

    [Fact]
    public void Elements_FormAcyclicSupportGraphReachableFromFoundation()
    {
        ConvertBuilding(WideRectangle, BuildingAttributes(hauteur: 12d), buildingStructures: true, out var building);
        var structure = Assert.IsType<BuildingStructure>(building.Structure);
        var byId = structure.Elements.ToDictionary(element => element.Id);

        var foundation = Assert.Single(structure.Elements, element => element.Kind == BuildingElementKind.Foundation);
        Assert.Equal(0, foundation.Id);
        Assert.Null(foundation.SectionId);
        Assert.Empty(foundation.SupportedBy);

        foreach (var element in structure.Elements.Where(element => element.Kind != BuildingElementKind.Foundation))
        {
            Assert.NotNull(element.SectionId);
            Assert.Contains(structure.Sections, section => section.Id == element.SectionId);
            Assert.DoesNotContain(element.Id, element.SupportedBy);
            Assert.All(element.SupportedBy, supporter => Assert.True(byId.ContainsKey(supporter)));
        }

        var reached = new HashSet<int> { foundation.Id };
        var pending = new Queue<int>();
        pending.Enqueue(foundation.Id);
        while (pending.Count > 0)
        {
            var id = pending.Dequeue();

            foreach (var element in structure.Elements.Where(element => element.SupportedBy.Contains(id) && reached.Add(element.Id)))
            {
                pending.Enqueue(element.Id);
            }
        }

        Assert.Equal(structure.Elements.Count, reached.Count);

        foreach (var section in structure.Sections)
        {
            Assert.Contains(structure.Elements, element => element.SectionId == section.Id);
        }
    }

    [Theory]
    [InlineData("wide", 12d)]
    [InlineData("skewed", 12d)]
    [InlineData("skewed", 30d)]
    public void Mesh_SubdivisionPreservesAreaAndBoundsPerMaterial(string shape, double hauteurMeters)
    {
        var footprint = shape == "wide" ? WideRectangle : SkewedQuadrilateral;
        var attributes = BuildingAttributes(hauteur: hauteurMeters);
        var unpartitioned = ConvertBuilding(footprint, attributes, buildingStructures: false, out var plainBuilding);
        var partitioned = ConvertBuilding(footprint, attributes, buildingStructures: true, out var structuredBuilding);

        Assert.Null(plainBuilding.Structure);
        Assert.NotNull(structuredBuilding.Structure);
        var before = AreaAndBoundsByVariant(unpartitioned);
        var after = AreaAndBoundsByVariant(partitioned);

        Assert.Equal(before.Keys.OrderBy(key => key), after.Keys.OrderBy(key => key));

        foreach (var variant in before.Keys)
        {
            var expected = before[variant];
            var actual = after[variant];
            AssertClose(expected.Area, actual.Area, $"variant {variant} area");
            AssertClose(expected.MinX, actual.MinX, $"variant {variant} min X");
            AssertClose(expected.MinY, actual.MinY, $"variant {variant} min Y");
            AssertClose(expected.MinZ, actual.MinZ, $"variant {variant} min Z");
            AssertClose(expected.MaxX, actual.MaxX, $"variant {variant} max X");
            AssertClose(expected.MaxY, actual.MaxY, $"variant {variant} max Y");
            AssertClose(expected.MaxZ, actual.MaxZ, $"variant {variant} max Z");
        }

        Assert.True(TriangleCount(partitioned) > TriangleCount(unpartitioned), "Partitioning must subdivide the mesh.");
    }

    [Fact]
    public void Mesh_SegmentsShareIdenticalVertices()
    {
        var layers = ConvertBuilding(WideRectangle, BuildingAttributes(hauteur: 12d), buildingStructures: true, out _);

        foreach (var segment in layers.MeshChunks.SelectMany(chunk => chunk.Segments))
        {
            Assert.Equal(segment.Vertices.Count, segment.Vertices.Distinct().Count());
            Assert.True(segment.Vertices.Count < segment.Indices.Count, "Shared vertices must reduce the vertex count below three per triangle.");
        }
    }

    [Theory]
    [InlineData("residential", null, 12d, "Masonry", "FallbackMasonry")]
    [InlineData("residential", null, 18d, "ReinforcedConcrete", "HeightReinforcedConcrete")]
    [InlineData("Religieux", null, 12d, "HeavyMasonry", "UsageReligiousHeavyMasonry")]
    [InlineData("Industriel", null, 8d, "SteelFrame", "UsageIndustrialSteelFrame")]
    [InlineData("Agricole", null, 8d, "SteelFrame", "UsageIndustrialSteelFrame")]
    [InlineData("Annexe", null, 30d, "Timber", "UsageAnnexTimber")]
    [InlineData("Commercial et services", "Serre", 8d, "Masonry", "FallbackMasonry")]
    [InlineData("Commercial et services", "Industriel, agricole ou commercial", 8d, "Masonry", "FallbackMasonry")]
    [InlineData("R\u00E9sidentiel", "Serre", 8d, "SteelFrame", "NatureSteelFrame")]
    [InlineData("R\u00E9sidentiel", "Ch\u00E2teau", 8d, "HeavyMasonry", "NatureHeavyMasonry")]
    [InlineData("Annexe", "Eglise", 6d, "HeavyMasonry", "NatureHeavyMasonry")]
    public void Structure_MaterialClassFollowsFirstMatchingRule(string usage, string? nature, double? hauteur, string expectedClass, string expectedRule)
    {
        var attributes = BuildingAttributes(hauteur: hauteur, usage: usage, nature: nature);
        ConvertBuilding(WideRectangle, attributes, buildingStructures: true, out var building);
        var structure = Assert.IsType<BuildingStructure>(building.Structure);

        Assert.Equal(Enum.Parse<BuildingMaterialClass>(expectedClass), structure.MaterialClass);
        Assert.Equal(expectedRule, structure.MaterialRule);
    }

    private static Dictionary<int, VariantSummary> AreaAndBoundsByVariant(BuildingLayerSet layers)
    {
        var summaries = new Dictionary<int, VariantSummary>();

        foreach (var segment in layers.MeshChunks.SelectMany(chunk => chunk.Segments))
        {
            var summary = summaries.TryGetValue(segment.MaterialVariant, out var existing)
                ? existing
                : new VariantSummary(0d, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);

            for (var index = 0; index < segment.Indices.Count; index += 3)
            {
                var a = segment.Vertices[(int)segment.Indices[index]];
                var b = segment.Vertices[(int)segment.Indices[index + 1]];
                var c = segment.Vertices[(int)segment.Indices[index + 2]];
                var crossX = ((b.Y - a.Y) * (c.Z - a.Z)) - ((b.Z - a.Z) * (c.Y - a.Y));
                var crossY = ((b.Z - a.Z) * (c.X - a.X)) - ((b.X - a.X) * (c.Z - a.Z));
                var crossZ = ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
                summary = summary with
                {
                    Area = summary.Area + (0.5d * Math.Sqrt((crossX * crossX) + (crossY * crossY) + (crossZ * crossZ))),
                    MinX = Math.Min(summary.MinX, Math.Min(a.X, Math.Min(b.X, c.X))),
                    MinY = Math.Min(summary.MinY, Math.Min(a.Y, Math.Min(b.Y, c.Y))),
                    MinZ = Math.Min(summary.MinZ, Math.Min(a.Z, Math.Min(b.Z, c.Z))),
                    MaxX = Math.Max(summary.MaxX, Math.Max(a.X, Math.Max(b.X, c.X))),
                    MaxY = Math.Max(summary.MaxY, Math.Max(a.Y, Math.Max(b.Y, c.Y))),
                    MaxZ = Math.Max(summary.MaxZ, Math.Max(a.Z, Math.Max(b.Z, c.Z))),
                };
            }

            summaries[segment.MaterialVariant] = summary;
        }

        return summaries;
    }

    private static void AssertClose(double expected, double actual, string label)
    {
        var tolerance = Math.Max(1e-9, Math.Abs(expected) * RelativeTolerance);
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{label}: expected {expected}, actual {actual}.");
    }

    private static int TriangleCount(BuildingLayerSet layers) =>
        layers.MeshChunks.Sum(chunk => chunk.Segments.Sum(segment => segment.Indices.Count / 3));

    private static HashSet<long> TriangleKeys(IReadOnlyList<BuildingMeshRange> ranges)
    {
        var keys = new HashSet<long>();

        foreach (var range in ranges)
        {
            for (var triangle = range.FirstIndex / 3; triangle < (range.FirstIndex + range.IndexCount) / 3; triangle++)
            {
                Assert.True(keys.Add(((long)range.SegmentIndex << 32) | (uint)triangle), "Ranges overlap.");
            }
        }

        return keys;
    }

    private static void AssertSectionIdsName(GeneratedBuilding building, BuildingStructure structure)
    {
        foreach (var section in structure.Sections)
        {
            Assert.Contains(building.Parts, part => section.Id == $"{part.PartStableId}/{section.CellX},{section.CellY}/{section.Storey}");
        }
    }

    private static BuildingLayerSet ConvertBuilding(
        (double X, double Y)[] footprint,
        IReadOnlyDictionary<string, string> attributes,
        bool buildingStructures,
        out GeneratedBuilding building)
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new[]
        {
            BuildingRegion(
                GeneratedFeatureKind.Annotation,
                "structure-0",
                "structure#0",
                new GeoPolygon(Ring(footprint)),
                attributes),
        }.ToList();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap(), buildingStructures: buildingStructures);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var layers = result.Model!.Buildings!;
        building = Assert.Single(layers.Buildings);
        return layers;
    }

    private static GeoRing Ring(params (double X, double Y)[] positions)
    {
        var ring = positions.Select(position => new GeoPosition(new Vector2d(position.X, position.Y))).ToList();
        ring.Add(ring[0]);
        return new GeoRing(ring);
    }

    private static IReadOnlyDictionary<string, string> BuildingAttributes(double? hauteur = 12d, string? usage = "residential", string? nature = null)
    {
        var attributes = new Dictionary<string, string> { ["cleabs"] = "123456" };

        if (hauteur is { } height)
        {
            attributes["hauteur"] = height.ToString(CultureInfo.InvariantCulture);
        }

        if (usage is not null)
        {
            attributes["usage_1"] = usage;
        }

        if (nature is not null)
        {
            attributes["nature"] = nature;
        }

        return attributes;
    }

    private static GeneratedFeature BuildingRegion(
        GeneratedFeatureKind kind,
        string featureId,
        string partId,
        GeoPolygon polygon,
        IReadOnlyDictionary<string, string> attributes) =>
        new(kind, polygon, "vectors", featureId, partId, 0, attributes);

    private sealed record VariantSummary(double Area, double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ);
}
