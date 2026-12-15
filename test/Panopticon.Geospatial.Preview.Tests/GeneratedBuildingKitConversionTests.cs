using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Preview;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class GeneratedBuildingKitConversionTests
{
    private const double MetersPerGameUnit = 1d;

    private const double VerticalExaggeration = 1d;

    [Fact]
    public void Convert_WithBuildingKit_WritesKitSegmentsTexturesNoticeAndLimitation()
    {
        using var materials = GeneratedBuildingKitMaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        var package = Path.Combine(scratch.Root, "package");
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var result = ConvertKit(reader, materials.Root, package, buildingKit: true);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var buildings = result.Model!.Buildings!;
        Assert.Equal(8, buildings.Textures!.Files.Count);
        Assert.Equal(11, buildings.Textures.Bindings.Count);
        Assert.Equal(
            "Carried 8 texture files, 4 base-colour maps, 3 kit cells, and 11 material bindings.",
            Assert.Single(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.BuildingTexturesApplied).Message);

        var segments = buildings.MeshChunks.SelectMany(chunk => chunk.Segments).ToArray();
        Assert.Contains(segments, segment => segment.MaterialVariant == GeneratedBuildingMaterialVariants.KitDoorVariant);
        Assert.Contains(segments, segment => segment.MaterialVariant == GeneratedBuildingMaterialVariants.KitWindowVariant);
        Assert.Contains(segments, segment => segment.MaterialVariant == GeneratedBuildingMaterialVariants.KitChimneyVariant);
        Assert.All(segments, AssertSegmentConsistent);

        var gabledBuildings = 0;
        foreach (var building in buildings.Buildings)
        {
            var (minX, maxX) = KitRangeOf(building.FeatureId);
            var ring = FootprintRing(building.FeatureId);
            Assert.Equal(2, VariantTrianglesIn(segments, GeneratedBuildingMaterialVariants.KitDoorVariant, minX, maxX));
            var door = GeneratedBuildingKit.PlaceDoor(ring, MetersPerGameUnit, VerticalExaggeration, building.EaveZ, (_, _) => building.SupportMinZ);
            Assert.Null(door.SkipReason);
            var windows = GeneratedBuildingKit.PlaceWindows(ring, building.HeightMeters, MetersPerGameUnit, VerticalExaggeration, building.SupportMaxZ, door);
            Assert.Equal(windows.Quads.Count * 2, VariantTrianglesIn(segments, GeneratedBuildingMaterialVariants.KitWindowVariant, minX, maxX));
            if (building.RoofRule == "Gabled")
            {
                gabledBuildings++;
                Assert.Equal(10, VariantTrianglesIn(segments, GeneratedBuildingMaterialVariants.KitChimneyVariant, minX, maxX));
            }
        }

        Assert.Equal(gabledBuildings * 10, VariantTriangles(segments, GeneratedBuildingMaterialVariants.KitChimneyVariant));

        var kitNotice = Assert.Single(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.BuildingKitApplied);
        Assert.Contains("Placed", kitNotice.Message);
        Assert.Contains("windows door-span 2", kitNotice.Message);
        Assert.Contains(result.Limitations, limitation => limitation.Contains("no collision and no gameplay effect", StringComparison.Ordinal));

        foreach (var mesh in Directory.GetFiles(Path.Combine(package, "buildings"), "chunk-*.bin"))
        {
            var bytes = File.ReadAllBytes(mesh);
            Assert.Equal(0x314D4250u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
            Assert.Equal((uint)MapPackageBuildingCodec.MeshFormatVersion, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        }

        var kitOff = ConvertKit(reader, materials.Root, Path.Combine(scratch.Root, "package-kit-off"), buildingKit: false);
        Assert.True(kitOff.Success, string.Join("; ", kitOff.Diagnostics));
        var kitOffSegments = kitOff.Model!.Buildings!.MeshChunks.SelectMany(chunk => chunk.Segments);
        Assert.DoesNotContain(kitOffSegments, segment => segment.MaterialVariant >= GeneratedBuildingMaterialVariants.KitDoorVariant);
    }

    [Fact]
    public void Convert_WithBuildingKit_GroundsTheDoorOnTheTerrainLattice()
    {
        using var materials = GeneratedBuildingKitMaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        var package = Path.Combine(scratch.Root, "package");
        GeneratedMapPackageResult result;
        using (var reader = PreviewPayloadFixture.OpenPayload(scratch.Root))
        {
            result = ConvertKit(reader, materials.Root, package, buildingKit: true);
        }

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var buildings = result.Model!.Buildings!;
        var segments = buildings.MeshChunks.SelectMany(chunk => chunk.Segments).ToArray();

        foreach (var building in buildings.Buildings)
        {
            var (minX, maxX) = KitRangeOf(building.FeatureId);
            GeneratedBuildingKitPoint centre = default;
            var door = GeneratedBuildingKit.PlaceDoor(
                FootprintRing(building.FeatureId),
                MetersPerGameUnit,
                VerticalExaggeration,
                building.EaveZ,
                (x, y) =>
                {
                    centre = new GeneratedBuildingKitPoint(x, y);
                    return building.SupportMinZ;
                });
            Assert.Null(door.SkipReason);
            var ground = ExpectedGround(centre.X, centre.Y);
            var zs = Triangles(segments)
                .Where(triangle => triangle.Variant == GeneratedBuildingMaterialVariants.KitDoorVariant && WithinBounds(triangle, minX, maxX))
                .SelectMany(triangle => new[] { triangle.A.Z, triangle.B.Z, triangle.C.Z })
                .Distinct()
                .ToArray();
            Assert.Equal(2, zs.Length);
            Assert.Equal(ground, zs.Min());
            Assert.Equal(ground + (GeneratedBuildingKit.DoorHeightMeters * VerticalExaggeration / MetersPerGameUnit), zs.Max());
            Assert.InRange(ground, building.SupportMinZ, building.SupportMaxZ);
        }
    }

    [Fact]
    public void Convert_WithBuildingKit_SkipsChimneysOnFlatRoofs()
    {
        using var materials = GeneratedBuildingKitMaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Region("el-shape", LShape(), "residential")]);
        var package = Path.Combine(scratch.Root, "package");
        GeneratedMapPackageResult result;
        using (var reader = PreviewPayloadFixture.OpenPayload(scratch.Root))
        {
            result = ConvertKit(reader, materials.Root, package, buildingKit: true);
        }

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var buildings = result.Model!.Buildings!;
        var building = Assert.Single(buildings.Buildings);
        Assert.Equal("Flat", building.RoofRule);
        Assert.DoesNotContain(
            buildings.MeshChunks.SelectMany(chunk => chunk.Segments),
            segment => segment.MaterialVariant == GeneratedBuildingMaterialVariants.KitChimneyVariant);
        var notice = Assert.Single(result.Notices, candidate => candidate.Code == GeneratedMapPackageDiagnosticCodes.BuildingKitApplied);
        Assert.Contains("roof-not-gabled", notice.Message);
    }

    [Fact]
    public void Convert_WithoutBuildingKit_IsByteIdenticalToBefore()
    {
        using var materials = GeneratedBuildingKitMaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        var packageA = Path.Combine(scratch.Root, "package-a");
        var packageB = Path.Combine(scratch.Root, "package-b");
        var packageC = Path.Combine(scratch.Root, "package-c");
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        Assert.True(ConvertKit(reader, materials.Root, packageA, buildingKit: false).Success);
        Assert.True(ConvertKit(reader, materials.Root, packageB, buildingKit: false).Success);
        Assert.True(ConvertKit(reader, materials.Root, packageC, buildingKit: true).Success);

        var digestsA = PackageFileDigests(packageA);
        Assert.Equal(digestsA, PackageFileDigests(packageB));
        var digestsC = PackageFileDigests(packageC);
        var changed = digestsC.Keys
            .Where(path => !digestsA.TryGetValue(path, out var digest) || digest != digestsC[path])
            .ToArray();
        Assert.Contains("manifest.json", changed);
        Assert.Contains(changed, path => path.StartsWith("buildings/chunk-", StringComparison.Ordinal) && path.EndsWith(".bin", StringComparison.Ordinal));
        Assert.Contains(digestsC.Keys, path => path.StartsWith("buildings/textures/", StringComparison.Ordinal) && !digestsA.ContainsKey(path));
        Assert.All(
            changed,
            path => Assert.True(
                path is "manifest.json" or "buildings/buildings.json" or "buildings/structure.pbs"
                || (path.StartsWith("buildings/chunk-", StringComparison.Ordinal) && path.EndsWith(".bin", StringComparison.Ordinal))
                || path.StartsWith("buildings/textures/", StringComparison.Ordinal),
                path));
    }

    [Fact]
    public void Convert_WithBuildingKit_WithoutTextures_FailsWithoutWriting()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        var package = Path.Combine(scratch.Root, "package");
        GeneratedMapPackageResult result;
        using (var reader = PreviewPayloadFixture.OpenPayload(scratch.Root))
        {
            result = GeneratedMapPackageConverter.Convert(reader, "kit", package, PreviewPayloadFixture.DefaultTextureMap(), buildingKit: true);
        }

        Assert.False(result.Success);
        var notice = Assert.Single(result.Notices, candidate => candidate.Code == GeneratedMapPackageDiagnosticCodes.BuildingKitInvalid);
        Assert.Contains("--building-textures", notice.Message);
        Assert.False(Directory.Exists(package));
    }

    [Fact]
    public void Convert_WithBuildingKit_BrokenKitMaterials_FailWithoutWriting()
    {
        using var materials = GeneratedBuildingKitMaterialFixture.Create();
        materials.WriteCatalog(includeKit: false);
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        var package = Path.Combine(scratch.Root, "package");
        GeneratedMapPackageResult result;
        using (var reader = PreviewPayloadFixture.OpenPayload(scratch.Root))
        {
            result = ConvertKit(reader, materials.Root, package, buildingKit: true);
        }

        Assert.False(result.Success);
        var notice = Assert.Single(result.Notices, candidate => candidate.Code == GeneratedMapPackageDiagnosticCodes.BuildingKitInvalid);
        Assert.Contains("kit section", notice.Message);
        Assert.False(Directory.Exists(package));
    }

    [Fact]
    public void Convert_WithBuildingKit_IsDeterministic()
    {
        using var materials = GeneratedBuildingKitMaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        var first = Path.Combine(scratch.Root, "package-first");
        var second = Path.Combine(scratch.Root, "package-second");
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        Assert.True(ConvertKit(reader, materials.Root, first, buildingKit: true).Success);
        Assert.True(ConvertKit(reader, materials.Root, second, buildingKit: true).Success);

        Assert.Equal(PackageFileDigests(first), PackageFileDigests(second));
    }

    [Fact]
    public void Convert_WithBuildingKit_ReloadsThroughThePackageReader()
    {
        using var materials = GeneratedBuildingKitMaterialFixture.Create();
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: BuildingFeatures());
        var package = Path.Combine(scratch.Root, "package");
        GeneratedMapPackageResult result;
        using (var reader = PreviewPayloadFixture.OpenPayload(scratch.Root))
        {
            result = ConvertKit(reader, materials.Root, package, buildingKit: true);
        }

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var written = result.Model!.Buildings!;
        var reloadedModel = new PackageReader(package).Read();
        var reloaded = reloadedModel.Buildings!;
        Assert.Equal(
            written.MeshChunks.SelectMany(chunk => chunk.Segments).Select(segment => (segment.MaterialVariant, segment.Vertices.Count)),
            reloaded.MeshChunks.SelectMany(chunk => chunk.Segments).Select(segment => (segment.MaterialVariant, segment.Vertices.Count)));
        Assert.Equal(written.Textures!.Files.Select(file => (file.Name, file.Width, file.Height)), reloaded.Textures!.Files.Select(file => (file.Name, file.Width, file.Height)));
        Assert.Equal(8, reloaded.Textures.Files.Count);

        var resaved = Path.Combine(scratch.Root, "resaved");
        Assert.True(LegacyMapPackageImporter.Import(reloadedModel, resaved).Success);
        Assert.Equal(PackageFileDigests(Path.Combine(package, "buildings")), PackageFileDigests(Path.Combine(resaved, "buildings")));
    }

    private static GeneratedMapPackageResult ConvertKit(GeneratedMapPayloadReader reader, string materialsRoot, string packageRoot, bool buildingKit) =>
        GeneratedMapPackageConverter.Convert(
            reader,
            "kit",
            packageRoot,
            PreviewPayloadFixture.DefaultTextureMap(),
            buildingTexturesDirectory: materialsRoot,
            buildingKit: buildingKit);

    private static void AssertSegmentConsistent(BuildingMeshSegment segment)
    {
        Assert.NotEmpty(segment.Vertices);
        Assert.Equal(0, segment.Indices.Count % 3);
        Assert.All(segment.Indices, index => Assert.InRange((int)index, 0, segment.Vertices.Count - 1));
        Assert.Equal(segment.Vertices.Min(vertex => vertex.X), segment.MinX);
        Assert.Equal(segment.Vertices.Min(vertex => vertex.Y), segment.MinY);
        Assert.Equal(segment.Vertices.Min(vertex => vertex.Z), segment.MinZ);
        Assert.Equal(segment.Vertices.Max(vertex => vertex.X), segment.MaxX);
        Assert.Equal(segment.Vertices.Max(vertex => vertex.Y), segment.MaxY);
        Assert.Equal(segment.Vertices.Max(vertex => vertex.Z), segment.MaxZ);
    }

    private static int VariantTriangles(BuildingMeshSegment[] segments, int variant) =>
        Triangles(segments).Count(triangle => triangle.Variant == variant);

    private static int VariantTrianglesIn(BuildingMeshSegment[] segments, int variant, double minX, double maxX) =>
        Triangles(segments).Count(triangle => triangle.Variant == variant && WithinBounds(triangle, minX, maxX));

    private static bool WithinBounds(KitTriangle triangle, double minX, double maxX) =>
        InRange(triangle.A.X, minX, maxX) && InRange(triangle.B.X, minX, maxX) && InRange(triangle.C.X, minX, maxX);

    private static bool InRange(double value, double min, double max) => value >= min && value <= max;

    private static KitTriangle[] Triangles(BuildingMeshSegment[] segments) =>
        segments
            .SelectMany(segment => Enumerable.Range(0, segment.Indices.Count / 3).Select(index => new KitTriangle(
                segment.MaterialVariant,
                segment.Vertices[(int)segment.Indices[index * 3]],
                segment.Vertices[(int)segment.Indices[(index * 3) + 1]],
                segment.Vertices[(int)segment.Indices[(index * 3) + 2]])))
            .ToArray();

    private static double ExpectedGround(double x, double y)
    {
        const double spacing = 10d;
        var fx = x / spacing;
        var fy = y / spacing;
        var gx = (int)Math.Floor(fx);
        var gy = (int)Math.Floor(fy);
        var tx = fx - gx;
        var ty = fy - gy;
        double Height(int latticeX, int latticeY) => PreviewPayloadFixture.ResidentGridHeight(PreviewPayloadFixture.GlobalHeight(latticeX, latticeY));
        var low = Height(gx, gy) + ((Height(gx + 1, gy) - Height(gx, gy)) * tx);
        var high = Height(gx, gy + 1) + ((Height(gx + 1, gy + 1) - Height(gx, gy + 1)) * tx);
        return low + ((high - low) * ty);
    }

    private static IReadOnlyDictionary<string, string> PackageFileDigests(string packageRoot) =>
        Directory
            .EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories)
            .Select(file => (Path: Path.GetRelativePath(packageRoot, file), Digest: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()))
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .ToDictionary(entry => entry.Path, entry => entry.Digest, StringComparer.Ordinal);

    private static List<GeneratedFeature> BuildingFeatures() =>
    [
        Region("gable", Square(100d, 100d, 160d, 160d), "residential"),
        Region("flat", Square(300d, 100d, 360d, 160d), "industrial"),
    ];

    private static GeoPolygon LShape()
    {
        var points = new[] { (100d, 100d), (200d, 100d), (200d, 140d), (160d, 140d), (160d, 200d), (100d, 200d), (100d, 100d) }
            .Select(point => new GeoPosition(new Vector2d(point.Item1, point.Item2))).ToList();
        return new GeoPolygon(new GeoRing(points));
    }

    private static GeoPolygon Square(double x, double y, double right, double top)
    {
        var points = new[] { (x, y), (right, y), (right, top), (x, top), (x, y) }
            .Select(point => new GeoPosition(new Vector2d(point.Item1, point.Item2))).ToList();
        return new GeoPolygon(new GeoRing(points));
    }

    private static GeneratedFeature Region(string id, GeoPolygon polygon, string usage) =>
        new(GeneratedFeatureKind.Annotation, polygon, "vectors", id, id + "#0", 0,
            new Dictionary<string, string> { ["cleabs"] = "123456", ["hauteur"] = "12", ["usage_1"] = usage });

    private static GeneratedBuildingKitPoint[] FootprintRing(string featureId) =>
        featureId switch
        {
            "gable" => SquareRing(100d, 100d, 160d, 160d),
            "flat" => SquareRing(300d, 100d, 360d, 160d),
            _ => throw new ArgumentOutOfRangeException(nameof(featureId), featureId, "Unknown feature."),
        };

    private static GeneratedBuildingKitPoint[] SquareRing(double x, double y, double right, double top) =>
        [new(x, y), new(right, y), new(right, top), new(x, top), new(x, y)];

    private static (double MinX, double MaxX) BoundsOf(string featureId) =>
        featureId switch
        {
            "gable" => (100d, 160d),
            "flat" => (300d, 360d),
            _ => throw new ArgumentOutOfRangeException(nameof(featureId), featureId, "Unknown feature."),
        };

    // Kit quads are inset DetailInsetGameUnits (0.1) outside the wall plane, so attribution widens the footprint range.
    private static (double MinX, double MaxX) KitRangeOf(string featureId)
    {
        var (minX, maxX) = BoundsOf(featureId);
        return (minX - 1d, maxX + 1d);
    }

    private readonly record struct KitTriangle(int Variant, BuildingVertex A, BuildingVertex B, BuildingVertex C);
}
