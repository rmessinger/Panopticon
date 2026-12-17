#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class GeneratedBuildingTextureCoordinateTests
{
    private const double Tolerance = 1e-9;
    private const string MapName = "texture-coordinate-map";

    [Fact]
    public void Walls_CarryArcLengthUAndHeightV()
    {
        var (layers, metres) = ConvertLayers();
        foreach (var building in layers.Buildings)
        {
            foreach (var segment in Segments(layers, building).Where(segment => segment.MaterialVariant < 4))
            {
                foreach (var quad in segment.Vertices.Chunk(6).Where(vertices => vertices.Length == 6 && vertices.All(vertex => vertex.Z <= building.EaveZ)))
                {
                    var baseVertices = quad.Where(vertex => vertex.Z == building.BaseZ).DistinctBy(vertex => (vertex.X, vertex.Y)).OrderBy(vertex => vertex.U).ToArray();
                    Assert.Equal(2, baseVertices.Length);
                    var edgeLength = Math.Sqrt(Math.Pow(baseVertices[1].X - baseVertices[0].X, 2) + Math.Pow(baseVertices[1].Y - baseVertices[0].Y, 2));
                    var tile = GeneratedBuildingMaterialVariants.TextureTileMeters(segment.MaterialVariant);
                    Assert.Equal(edgeLength * metres / tile, Math.Abs(baseVertices[1].U - baseVertices[0].U), 9);
                }

                foreach (var vertex in segment.Vertices.Chunk(3)
                             .Where(triangle => triangle.All(vertex => vertex.Z <= building.EaveZ))
                             .SelectMany(triangle => triangle))
                {
                    var tile = GeneratedBuildingMaterialVariants.TextureTileMeters(segment.MaterialVariant);
                    Assert.True(Math.Abs((vertex.Z == building.BaseZ ? 0d : (building.EaveZ - building.BaseZ) * metres / tile) - vertex.V) < 1e-8,
                        $"Wall vertex z={vertex.Z}, base={building.BaseZ}, eave={building.EaveZ}, v={vertex.V}.");
                }
            }
        }

        var firstBuilding = layers.Buildings[0];
        var firstWall = Segments(layers, firstBuilding).First(segment => segment.MaterialVariant < 4);
        var firstBasePair = firstWall.Vertices.Take(6).Where(vertex => vertex.Z == firstBuilding.BaseZ).DistinctBy(vertex => (vertex.X, vertex.Y)).OrderBy(vertex => vertex.U).ToArray();
        var expectedEdgeGameUnits = Math.Sqrt(Math.Pow(firstBasePair[1].X - firstBasePair[0].X, 2) + Math.Pow(firstBasePair[1].Y - firstBasePair[0].Y, 2));
        var firstWallTile = GeneratedBuildingMaterialVariants.TextureTileMeters(firstWall.MaterialVariant);
        Assert.True(Math.Abs(expectedEdgeGameUnits * metres / firstWallTile - Math.Abs(firstBasePair[1].U - firstBasePair[0].U)) <= Tolerance,
            "The first wall quad's U span follows its analytically measured footprint edge.");
        Assert.Equal(100d * metres / firstWallTile, Math.Abs(firstBasePair[1].U - firstBasePair[0].U), 9);
        Assert.Equal(0d, firstBasePair[0].V, 9);
    }

    [Fact]
    public void FlatRoofs_CarryGroundPlaneTextureCoordinates()
    {
        var (layers, metres) = ConvertLayers();
        var building = Assert.Single(layers.Buildings, item => item.RoofRule == "Flat");
        foreach (var vertex in Segments(layers, building).Where(segment => segment.MaterialVariant >= 4).SelectMany(segment => segment.Vertices))
        {
            var tile = GeneratedBuildingMaterialVariants.TextureTileMeters(
                Segments(layers, building).First(segment => segment.MaterialVariant >= 4).MaterialVariant);
            Assert.Equal(vertex.X * metres / tile, vertex.U, 9);
            Assert.Equal(vertex.Y * metres / tile, vertex.V, 9);
        }
    }

    [Fact]
    public void GableSlopes_CarryGroundPlaneTextureCoordinates()
    {
        var (layers, metres) = ConvertLayers();
        var building = layers.Buildings.First(item => item.RoofRule == "Gabled");
        var vertices = Segments(layers, building).Where(segment => segment.MaterialVariant >= 4).SelectMany(segment => segment.Vertices).ToArray();
        Assert.NotEmpty(vertices);
        foreach (var vertex in vertices)
        {
            var tile = GeneratedBuildingMaterialVariants.TextureTileMeters(
                Segments(layers, building).First(segment => segment.MaterialVariant >= 4).MaterialVariant);
            Assert.Equal(vertex.X * metres / tile, vertex.U, 9);
            Assert.Equal(vertex.Y * metres / tile, vertex.V, 9);
        }
    }

    [Fact]
    public void GableEnds_CarryWallTextureCoordinates()
    {
        var (layers, metres) = ConvertLayers();
        var building = layers.Buildings.First(item => item.RoofRule == "Gabled");
        var ends = Segments(layers, building).Where(segment => segment.MaterialVariant < 4)
            .SelectMany(segment => segment.Vertices.Chunk(3))
            .Where(triangle => triangle.Any(vertex => vertex.Z > building.EaveZ))
            .ToArray();
        Assert.NotEmpty(ends);
        foreach (var triangle in ends)
        {
            var apex = Assert.Single(triangle, vertex => vertex.Z > building.EaveZ);
            var bases = triangle.Where(vertex => vertex.Z == building.EaveZ).ToArray();
            Assert.Equal(2, bases.Length);
            Assert.All(bases, vertex => Assert.Equal(0d, vertex.V, 9));
            var wallSegment = Segments(layers, building).First(segment => segment.MaterialVariant < 4);
            var tile = GeneratedBuildingMaterialVariants.TextureTileMeters(wallSegment.MaterialVariant);
            Assert.Equal((apex.Z - building.EaveZ) * metres / tile, apex.V, 9);
            var start = bases.OrderBy(vertex => vertex.U).First();
            var end = bases.OrderBy(vertex => vertex.U).Last();
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            var dirX = dx / length;
            var dirY = dy / length;
            var expectedU = ((apex.X - start.X) * dirX + (apex.Y - start.Y) * dirY) * metres / tile;
            Assert.Equal(expectedU, apex.U, 9);
        }
    }

    [Fact]
    public void GabledRoofs_UseDifferentScalesForSlateAndClayVariants()
    {
        var (layers, metres) = ConvertLayers();
        var gabled = layers.Buildings.Where(building => building.RoofRule == "Gabled").ToArray();
        var slate = Assert.Single(gabled, building => building.MaterialVariant is 0 or 2);
        var clay = Assert.Single(gabled, building => building.MaterialVariant is 1 or 3);
        var slateSegment = Segments(layers, slate).First(segment => segment.MaterialVariant >= 4);
        var claySegment = Segments(layers, clay).First(segment => segment.MaterialVariant >= 4);
        var slateTile = GeneratedBuildingMaterialVariants.TextureTileMeters(slateSegment.MaterialVariant);
        var clayTile = GeneratedBuildingMaterialVariants.TextureTileMeters(claySegment.MaterialVariant);
        Assert.NotEqual(slateTile, clayTile);
        var slateVertex = slateSegment.Vertices.First(vertex => vertex.X != 0 || vertex.Y != 0);
        var clayVertex = claySegment.Vertices.First(vertex => vertex.X != 0 || vertex.Y != 0);
        Assert.Equal(slateVertex.X * metres / slateTile, slateVertex.U, 9);
        Assert.Equal(clayVertex.X * metres / clayTile, clayVertex.U, 9);
    }

    [Fact]
    public void LegacyEncoding_DropsTextureCoordinates()
    {
        var (layers, _) = ConvertLayers();
        var chunk = layers.MeshChunks[0];
        var legacy = MapPackageBuildingCodec.EncodeMesh(chunk);
        Assert.Equal(legacy, MapPackageBuildingCodec.EncodeMesh(chunk, false));
        var zeroUv = new BuildingMeshChunk(chunk.ChunkX, chunk.ChunkY, chunk.Segments.Select(segment =>
            new BuildingMeshSegment(segment.MaterialVariant, segment.Vertices.Select(vertex =>
                new BuildingVertex(vertex.X, vertex.Y, vertex.Z, vertex.NormalX, vertex.NormalY, vertex.NormalZ, 0d, 0d)).ToArray(),
                segment.Indices, segment.MinX, segment.MinY, segment.MinZ, segment.MaxX, segment.MaxY, segment.MaxZ)).ToArray());
        Assert.Equal(legacy, MapPackageBuildingCodec.EncodeMesh(zeroUv));
        Assert.Equal((uint)MapPackageBuildingCodec.LegacyMeshFormatVersion, BinaryPrimitives.ReadUInt32LittleEndian(legacy.AsSpan(4)));
        Assert.Equal(12 + 36 * chunk.Segments.Count + 24 * chunk.Segments.Sum(segment => segment.Vertices.Count) + 4 * chunk.Segments.Sum(segment => segment.Indices.Count), legacy.Length);
    }

    private static (BuildingLayerSet Layers, double Metres) ConvertLayers()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new[]
        {
            Region("gable", Square(100, 100, 160, 160), Attributes("residential")),
            Region("g1", Square(180, 100, 240, 160), Attributes("residential")),
            Region("flat", LShape(300, 100), Attributes("industrial")),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features.ToList());
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var result = GeneratedMapPackageConverter.Convert(reader, MapName, Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap(), buildingStructures: false);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return (result.Model!.Buildings!, result.Model.Layout.GeospatialTransform!.MetersPerGameUnit);
    }

    private static IEnumerable<BuildingMeshSegment> Segments(BuildingLayerSet layer, GeneratedBuilding building) =>
        layer.MeshChunks.SelectMany(chunk => chunk.Segments).Where(segment => segment.MaterialVariant % 4 == building.MaterialVariant);

    private static GeneratedFeature Region(string id, GeoPolygon polygon, IReadOnlyDictionary<string, string> attributes) =>
        new(GeneratedFeatureKind.Annotation, polygon, "vectors", id, id + "#0", 0, attributes);

    private static IReadOnlyDictionary<string, string> Attributes(string usage) =>
        new Dictionary<string, string> { ["cleabs"] = "123456", ["hauteur"] = "12", ["usage_1"] = usage };

    private static GeoPolygon Square(double x, double y, double right, double top) =>
        new(Ring((x, y), (right, y), (right, top), (x, top), (x, y)));

    private static GeoPolygon LShape(double x, double y) =>
        new(Ring((x, y), (x + 100, y), (x + 100, y + 40), (x + 60, y + 40), (x + 60, y + 100), (x, y + 100), (x, y)));

    private static GeoRing Ring(params (double X, double Y)[] points)
    {
        var positions = points.Select(point => new GeoPosition(new Vector2d(point.X, point.Y))).ToList();
        positions.Add(positions[0]);
        return new GeoRing(positions);
    }
}
