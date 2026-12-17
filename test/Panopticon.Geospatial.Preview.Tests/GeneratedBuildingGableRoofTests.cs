using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NetTopologySuite.Geometries;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>
/// WP1082 regression: gabled roofs must form a closed mesh with outward-facing triangles over convex footprints,
/// flat roofs must stay closed, and rectangular gabled packages must keep their pre-fix bytes.
/// The gabled cases on non-rectangular footprints fail until the gable-end fix lands.
/// </summary>
public sealed class GeneratedBuildingGableRoofTests
{
    private const string MapName = "gable-roof-map";
    private const double Tolerance = 1e-9;
    private const double PlanTolerance = 1e-6;
    private const int MaxExamples = 10;
    private const string PinnedBuildingsJsonDigest = "buildings.json c8de274304a294a67f474fcecaa57bcb5d4e04b0ccc24697310ca9b640c088af";
    private const string PinnedMeshChunkDigest = "chunk-0-0.bin 2fa4187827ef17f094e53b1002bd2397b8ea197745991e516c5f2197e22c9429";

    [Fact]
    public void SkewedQuadrilateralGableRoofHasNoSeeThroughHoles()
    {
        var layers = ConvertFootprint("skewed-quad", out var building);
        Assert.Equal("Gabled", building.RoofRule);
        var footprint = Footprint("skewed-quad");
        var triangles = MeshTriangles(layers, building);

        AssertClosedMesh(triangles, building, footprint.Length);

        var centroid = AreaCentroid(footprint);
        var maxZ = triangles.SelectMany(Corners).Max(vertex => vertex.Z);
        var gableEnds = triangles.Where(triangle => IsGableEnd(triangle, building)).ToArray();
        Assert.Equal(2, gableEnds.Length);

        foreach (var gable in gableEnds)
        {
            var normal = UnitNormal(gable);
            var centre = TriangleCentre(gable);
            Assert.True(Math.Abs(normal.Z) <= Tolerance, $"Gable end has a vertical normal component: {Describe(gable)}");
            Assert.Equal(1d, Math.Sqrt((normal.X * normal.X) + (normal.Y * normal.Y)), 9);
            Assert.True(
                (normal.X * (centre.X - centroid.X)) + (normal.Y * (centre.Y - centroid.Y)) > 0d,
                $"Gable end faces the footprint interior: {Describe(gable)}");

            var apex = Corners(gable).Single(vertex => vertex.Z > building.EaveZ + Tolerance);
            Assert.True(Math.Abs(apex.Z - maxZ) <= Tolerance, $"Gable apex z {apex.Z} differs from the maximum mesh z {maxZ}: {Describe(gable)}");
        }

        var roofViolations = triangles
            .Where(triangle => Corners(triangle).Any(vertex => vertex.Z > building.EaveZ + Tolerance) && !IsGableEnd(triangle, building))
            .Where(triangle => triangle.MaterialVariant != building.MaterialVariant + RoofVariantOffset || UnitNormal(triangle).Z <= 0d)
            .Select(Describe)
            .ToArray();
        Assert.True(roofViolations.Length == 0, $"Roof triangles that are not upward roof-variant faces: {Examples(roofViolations)}");
    }

    [Theory]
    [InlineData("rectangle")]
    [InlineData("skewed-quad")]
    [InlineData("trapezoid")]
    [InlineData("pentagon")]
    [InlineData("hexagon-ridge-vertices")]
    [InlineData("clockwise-skewed-quad")]
    public void GabledFootprintProducesClosedOutwardMesh(string footprintName)
    {
        var layers = ConvertFootprint(footprintName, out var building);
        Assert.Equal("Gabled", building.RoofRule);
        var footprint = Footprint(footprintName);
        var triangles = MeshTriangles(layers, building);

        AssertClosedMesh(triangles, building, footprint.Length);
        AssertOutward(triangles, building, AreaCentroid(footprint));
        AssertInsideFootprint(triangles, footprint);

        var expectedGableEnds = footprintName == "hexagon-ridge-vertices" ? 4 : 2;
        Assert.Equal(expectedGableEnds, triangles.Count(triangle => IsGableEnd(triangle, building)));
    }

    [Fact]
    public void FlatFootprintStaysClosed()
    {
        var layers = ConvertFootprint("l-shape", out var building);
        Assert.Equal("Flat", building.RoofRule);

        AssertClosedMesh(MeshTriangles(layers, building), building, Footprint("l-shape").Length);
    }

    [Fact]
    public void RectangularGabledPackageMatchesPreFixDigest()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var attributes = BuildingAttributes(hauteur: 12d, usage: "residential");
        var features = new[]
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "rect-square", "rect-square#0", GameSquare(100d, 100d, 160d, 160d), attributes),
            BuildingRegion(GeneratedFeatureKind.Annotation, "rect-wide", "rect-wide#0", GameSquare(300d, 100d, 380d, 160d), attributes),
            BuildingRegion(
                GeneratedFeatureKind.Annotation,
                "rect-midpoint",
                "rect-midpoint#0",
                new GeoPolygon(Ring((500d, 100d), (530d, 100d), (560d, 100d), (560d, 160d), (500d, 160d))),
                attributes),
        }.ToList();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap(), buildingStructures: false);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var layers = result.Model!.Buildings!;
        Assert.Equal(3, layers.Buildings.Count);
        Assert.All(layers.Buildings, building => Assert.Equal("Gabled", building.RoofRule));
        Assert.Equal(44, layers.MeshChunks.SelectMany(chunk => chunk.Segments).Sum(segment => segment.Indices.Count / 3));

        var digests = PackageFileDigests(Path.Combine(target, "buildings"));
        Assert.Equal(new[] { PinnedBuildingsJsonDigest, PinnedMeshChunkDigest }, digests);
    }

    private static BuildingLayerSet ConvertFootprint(string footprintName, out GeneratedBuilding building)
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new[]
        {
            BuildingRegion(
                GeneratedFeatureKind.Annotation,
                "gable-0",
                "gable#0",
                new GeoPolygon(Ring(Footprint(footprintName))),
                BuildingAttributes(hauteur: 12d, usage: "residential")),
        }.ToList();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap(), buildingStructures: false);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var layers = result.Model!.Buildings!;
        building = Assert.Single(layers.Buildings);

        return layers;
    }

    private static void AssertClosedMesh(IReadOnlyList<SurfaceTriangle> triangles, GeneratedBuilding building, int expectedBaseEdges)
    {
        var degenerate = new List<string>();
        var normalMismatch = new List<string>();
        var edgeCounts = new Dictionary<(PointKey From, PointKey To), int>();

        foreach (var triangle in triangles)
        {
            var cross = Cross(triangle);
            var length = Math.Sqrt(Dot(cross, cross));

            if (length <= Tolerance)
            {
                degenerate.Add(Describe(triangle));
                continue;
            }

            var normal = (X: cross.X / length, Y: cross.Y / length, Z: cross.Z / length);

            foreach (var vertex in Corners(triangle))
            {
                if (Math.Abs(vertex.NormalX - normal.X) > Tolerance
                    || Math.Abs(vertex.NormalY - normal.Y) > Tolerance
                    || Math.Abs(vertex.NormalZ - normal.Z) > Tolerance)
                {
                    normalMismatch.Add($"{Describe(triangle)} stored normal ({vertex.NormalX}, {vertex.NormalY}, {vertex.NormalZ})");
                }
            }

            var keys = Corners(triangle).Select(Key).ToArray();

            for (var index = 0; index < keys.Length; index++)
            {
                var edge = (From: keys[index], To: keys[(index + 1) % keys.Length]);
                edgeCounts[edge] = edgeCounts.GetValueOrDefault(edge) + 1;
            }
        }

        Assert.True(degenerate.Count == 0, $"Degenerate triangles: {Examples(degenerate)}");
        Assert.True(normalMismatch.Count == 0, $"Vertex normals differ from the triangle normal: {Examples(normalMismatch)}");

        var baseZ = Round(building.BaseZ);
        var openEdges = new List<string>();
        var duplicateEdges = new List<string>();
        var baseEdgeCount = 0;

        foreach (var (edge, count) in edgeCounts)
        {
            if (count > 1)
            {
                duplicateEdges.Add($"{Format(edge.From)}->{Format(edge.To)} occurs {count} times");
            }

            if (edgeCounts.ContainsKey((edge.To, edge.From)))
            {
                continue;
            }

            if (edge.From.Z == baseZ && edge.To.Z == baseZ)
            {
                baseEdgeCount++;
                continue;
            }

            openEdges.Add($"{Format(edge.From)}->{Format(edge.To)} has no reverse");
        }

        Assert.True(openEdges.Count == 0, $"Unshared edges above the base ring (see-through holes): {Examples(openEdges)}");
        Assert.True(duplicateEdges.Count == 0, $"Directed edges occurring more than once (overlapping faces): {Examples(duplicateEdges)}");
        Assert.True(
            baseEdgeCount == expectedBaseEdges,
            $"Unshared base-ring edges: {baseEdgeCount}; expected {expectedBaseEdges}.");
    }

    private static void AssertOutward(IReadOnlyList<SurfaceTriangle> triangles, GeneratedBuilding building, (double X, double Y) centroid)
    {
        var interior = (X: centroid.X, Y: centroid.Y, Z: (building.BaseZ + building.EaveZ) / 2d);
        var inward = new List<string>();

        foreach (var triangle in triangles)
        {
            var normal = UnitNormal(triangle);
            var centre = TriangleCentre(triangle);
            var dot = (normal.X * (centre.X - interior.X)) + (normal.Y * (centre.Y - interior.Y)) + (normal.Z * (centre.Z - interior.Z));

            if (dot <= 0d)
            {
                inward.Add(Describe(triangle));
            }
        }

        Assert.True(inward.Count == 0, $"Triangles whose normal points toward the footprint interior: {Examples(inward)}");
    }

    private static void AssertInsideFootprint(IReadOnlyList<SurfaceTriangle> triangles, (double X, double Y)[] footprint)
    {
        var factory = GeometryFactory.Default;
        var shell = factory.CreateLinearRing(footprint.Append(footprint[0]).Select(position => new Coordinate(position.X, position.Y)).ToArray());
        var polygon = factory.CreatePolygon(shell);
        var outside = new List<string>();

        foreach (var vertex in triangles.SelectMany(Corners))
        {
            var point = factory.CreatePoint(new Coordinate(vertex.X, vertex.Y));

            if (!polygon.Contains(point) && polygon.Boundary.Distance(point) > PlanTolerance)
            {
                outside.Add($"({vertex.X}, {vertex.Y})");
            }
        }

        Assert.True(outside.Count == 0, $"Vertices outside the source footprint: {Examples(outside)}");
    }

    private static SurfaceTriangle[] MeshTriangles(BuildingLayerSet layers, GeneratedBuilding building)
    {
        var variants = new[] { building.MaterialVariant, building.MaterialVariant + RoofVariantOffset };

        return layers.MeshChunks
            .SelectMany(chunk => chunk.Segments)
            .Where(segment => variants.Contains(segment.MaterialVariant))
            .SelectMany(segment => Enumerable.Range(0, segment.Indices.Count / 3).Select(triangle => new SurfaceTriangle(
                segment.MaterialVariant,
                segment.Vertices[(int)segment.Indices[(triangle * 3)]],
                segment.Vertices[(int)segment.Indices[(triangle * 3) + 1]],
                segment.Vertices[(int)segment.Indices[(triangle * 3) + 2]])))
            .ToArray();
    }

    private static bool IsGableEnd(SurfaceTriangle triangle, GeneratedBuilding building)
    {
        if (triangle.MaterialVariant != building.MaterialVariant)
        {
            return false;
        }

        var corners = Corners(triangle);
        var above = corners.Count(vertex => vertex.Z > building.EaveZ + Tolerance);
        var atEave = corners.Count(vertex => Math.Abs(vertex.Z - building.EaveZ) <= Tolerance);

        return above == 1 && atEave == 2;
    }

    private static (double X, double Y) AreaCentroid((double X, double Y)[] positions)
    {
        var doubleArea = 0d;
        var x = 0d;
        var y = 0d;

        for (var index = 0; index < positions.Length; index++)
        {
            var current = positions[index];
            var next = positions[(index + 1) % positions.Length];
            var cross = (current.X * next.Y) - (next.X * current.Y);
            doubleArea += cross;
            x += (current.X + next.X) * cross;
            y += (current.Y + next.Y) * cross;
        }

        return (x / (3d * doubleArea), y / (3d * doubleArea));
    }

    private static (double X, double Y, double Z) Cross(SurfaceTriangle triangle)
    {
        var a = triangle.A;
        var ux = triangle.B.X - a.X;
        var uy = triangle.B.Y - a.Y;
        var uz = triangle.B.Z - a.Z;
        var vx = triangle.C.X - a.X;
        var vy = triangle.C.Y - a.Y;
        var vz = triangle.C.Z - a.Z;

        return ((uy * vz) - (uz * vy), (uz * vx) - (ux * vz), (ux * vy) - (uy * vx));
    }

    private static double Dot((double X, double Y, double Z) a, (double X, double Y, double Z) b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static (double X, double Y, double Z) UnitNormal(SurfaceTriangle triangle)
    {
        var cross = Cross(triangle);
        var length = Math.Sqrt(Dot(cross, cross));

        return (cross.X / length, cross.Y / length, cross.Z / length);
    }

    private static (double X, double Y, double Z) TriangleCentre(SurfaceTriangle triangle) =>
        ((triangle.A.X + triangle.B.X + triangle.C.X) / 3d, (triangle.A.Y + triangle.B.Y + triangle.C.Y) / 3d, (triangle.A.Z + triangle.B.Z + triangle.C.Z) / 3d);

    private static BuildingVertex[] Corners(SurfaceTriangle triangle) => [triangle.A, triangle.B, triangle.C];

    private static PointKey Key(BuildingVertex vertex) => new(Round(vertex.X), Round(vertex.Y), Round(vertex.Z));

    // Adding zero turns -0.0 into 0.0 so that equal positions share one key.
    private static double Round(double value) => Math.Round(value, 9) + 0d;

    private static string Format(PointKey key) => string.Create(CultureInfo.InvariantCulture, $"({key.X}, {key.Y}, {key.Z})");

    private static string Describe(SurfaceTriangle triangle) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"[variant {triangle.MaterialVariant}: {Format(Key(triangle.A))} {Format(Key(triangle.B))} {Format(Key(triangle.C))}]");

    private static string Examples(IReadOnlyCollection<string> items) =>
        $"{items.Count} found; first {Math.Min(items.Count, MaxExamples)}: {string.Join(" | ", items.OrderBy(item => item, StringComparer.Ordinal).Take(MaxExamples))}";

    /// <summary>Positions of the footprints used by this file, in ring order; none has collinear vertices.</summary>
    private static (double X, double Y)[] Footprint(string name) => name switch
    {
        "rectangle" => [(100d, 100d), (160d, 100d), (160d, 160d), (100d, 160d)],
        "skewed-quad" => [(100d, 100d), (260d, 100d), (220d, 160d), (60d, 160d)],
        "trapezoid" => [(100d, 100d), (260d, 100d), (230d, 160d), (130d, 160d)],
        "pentagon" => [(100d, 100d), (260d, 100d), (260d, 150d), (180d, 200d), (100d, 150d)],
        "hexagon-ridge-vertices" => [(100d, 100d), (260d, 100d), (290d, 130d), (260d, 160d), (100d, 160d), (70d, 130d)],
        "clockwise-skewed-quad" => [(60d, 160d), (220d, 160d), (260d, 100d), (100d, 100d)],
        "l-shape" => [(100d, 100d), (200d, 100d), (200d, 140d), (160d, 140d), (160d, 200d), (100d, 200d)],
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown footprint."),
    };

    private static GeoPolygon GameSquare(double x0, double y0, double x1, double y1) =>
        new(Ring((x0, y0), (x1, y0), (x1, y1), (x0, y1), (x0, y0)));

    private static GeoRing Ring(params (double X, double Y)[] positions)
    {
        var ring = positions.Select(position => new GeoPosition(new Vector2d(position.X, position.Y))).ToList();
        ring.Add(ring[0]);

        return new GeoRing(ring);
    }

    private static IReadOnlyDictionary<string, string> BuildingAttributes(double? hauteur = 12d, string? usage = "residential", string cleabs = "123456")
    {
        var attributes = new Dictionary<string, string> { ["cleabs"] = cleabs };

        if (hauteur is { } height)
        {
            attributes["hauteur"] = height.ToString(CultureInfo.InvariantCulture);
        }

        if (usage is not null)
        {
            attributes["usage_1"] = usage;
        }

        return attributes;
    }

    private static GeneratedFeature BuildingRegion(
        GeneratedFeatureKind kind,
        string featureId,
        string partId,
        GeoPolygon polygon,
        IReadOnlyDictionary<string, string> attributes,
        int ruleIndex = 0) => kind switch
        {
            GeneratedFeatureKind.Passability => new GeneratedFeature(kind, polygon, "vectors", featureId, partId, ruleIndex, attributes, passable: false),
            GeneratedFeatureKind.Buildability => new GeneratedFeature(kind, polygon, "vectors", featureId, partId, ruleIndex, attributes, buildable: false),
            _ => new GeneratedFeature(kind, polygon, "vectors", featureId, partId, ruleIndex, attributes),
        };

    /// <summary>One "relative path sha256" line per file under the directory, ordered by path for stable comparison.</summary>
    private static IReadOnlyList<string> PackageFileDigests(string packageRoot)
    {
        return Directory
            .EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories)
            .Select(file => (Path: Path.GetRelativePath(packageRoot, file), Digest: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()))
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .Select(entry => $"{entry.Path} {entry.Digest}")
            .ToArray();
    }

    private const int RoofVariantOffset = 4;

    private readonly record struct PointKey(double X, double Y, double Z);

    private readonly record struct SurfaceTriangle(int MaterialVariant, BuildingVertex A, BuildingVertex B, BuildingVertex C);
}
