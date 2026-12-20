using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>
/// WP1191 baseline: a payload and converted package whose features all lie inside the map
/// rectangle keep their pre-change bytes, so later edge-cut changes can prove that uncut
/// content is untouched.
/// </summary>
public sealed class GeneratedMapPackageEdgeCutTests
{
    private const string MapName = "edge-cut-map";
    private const string PinnedPayloadJsonDigest = "1444fadc9ef8e118fd6c6ea48cf3b7a6377406f5be09a88f74888b2ef4c59e9e";

    private static readonly string[] PinnedPackageDigests =
    [
        "buildings/buildings.json 8739af2ae0c71479523b20d8c6cbf1aac3e209ab5903dd70bead3d539656be6e",
        "buildings/chunk-0-0.bin 3eddd1bee0cec1083c13d700c14de312a811bf1a116c145e277717a8d72ce7aa",
        "buildings/structure.pbs 15c85af34e549994be74ae7de8bef5fa080d514cc1aa419e88e691decec5392e",
        "layers/baseline-masks_0_0.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/baseline-masks_0_1.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/baseline-masks_1_0.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/baseline-masks_1_1.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/heights_0_0.bin 3329a7ffa57c8a14d8af6d37e7cf62889cc4d8ceb4fb3be13b61a4b0836189bc",
        "layers/heights_0_1.bin 89f687c23f3d5a00e81bd103c30c26ecd495e54a92ff1eae46c2a174587c9713",
        "layers/heights_1_0.bin b488e99962166bf6b559c9d4c045d8efa3dd76edd4721ad74d4474c8421be8ec",
        "layers/heights_1_1.bin 9bbc66ffbbc71e6e2d2597d464bfcba827914dcf68dd730d5217765dd19c23fd",
        "layers/masks_0_0.bin 1a51d524260e5635430fd1bbf4e915717907ab378542751f6139354ea1d3308f",
        "layers/masks_0_1.bin 1a51d524260e5635430fd1bbf4e915717907ab378542751f6139354ea1d3308f",
        "layers/masks_1_0.bin ae470a8f9689b713b50b89a6d0cce73f48e346e250d51f1aa2eb960ecae749fe",
        "layers/masks_1_1.bin ae470a8f9689b713b50b89a6d0cce73f48e346e250d51f1aa2eb960ecae749fe",
        "layers/materials_0_0.bin 2186649ebec476503409b61db76ccf940745af82ee0682f1a39f6b54e6e7421b",
        "layers/materials_0_1.bin 2186649ebec476503409b61db76ccf940745af82ee0682f1a39f6b54e6e7421b",
        "layers/materials_1_0.bin a8f5751a071b6c55fc237456dbf244273b41017147da7ad438a272271e028169",
        "layers/materials_1_1.bin a8f5751a071b6c55fc237456dbf244273b41017147da7ad438a272271e028169",
        "manifest.json af75991f748e533c71c53e883816b92841a6e951a4f8c852655a5978a5aad403",
        "retained/BlendTileData.bin a4cbf03b315c12681ae122a92aca84c55cfdd4ec55dc860569c6c3c992cba3df",
        "retained/GlobalLighting.bin 6b9029419d9f029ddaa86f9381c33551e781b8862cb352eae1d8603d18f50b96",
        "retained/WaypointsList.bin bd758ffecc24f7f14c730ce84954e1f78ccdaec07ba7758ff7309df92377b302",
        "vectors/vector-features.json 7a6804c0cf28c5905d802ea22269e7c4465bee9ca4be055f18bdd1a9594b0b5a",
    ];

    private static readonly string[] PinnedDiagnostics =
    [
        "GEO-PKG-013: Generated 3 buildings from 4 source parts (3 source heights, 0 usage-median fallbacks, 0 global-median fallbacks; roofs: 2 gabled, 1 flat; triangles: 1602; mesh chunks: 1).",
        "GEO-PKG-019: Emitted 1 bridge pair(s) (2 placed objects) from the bridge rules.",
        "GEO-PKG-024: Left 1 bridge pair(s) (2 placed objects) at their original landing heights for the runtime approach plan.",
        "GEO-PKG-020: Skipped 6 bridge-matched feature(s) without straight two-point line geometry: bat-gabled/bat-gabled#0 (GeoPolygon geometry), bat-flat/bat-flat#0 (GeoPolygon geometry), multi-0/multi-0#0 (GeoPolygon geometry), multi-0/multi-0#1 (GeoPolygon geometry), tree-0/tree-0#0 (GeoPointGeometry geometry), wp-alpha/wp-alpha#0 (GeoPointGeometry geometry).",
        "GEO-PKG-015: Quantized 55020 of 68644 terrain samples to the resident height grid (step 0.0390625 game height units); max error 0.015625 game height units, bound 0.01953125.",
    ];

    [Fact]
    public void UncutPayloadAndPackage_MatchThePinnedPreChangeBytes()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var multiAttributes = BuildingAttributes(hauteur: 12d, usage: "residential");
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(
                GeneratedFeatureKind.Annotation,
                "bat-gabled",
                "bat-gabled#0",
                GameSquare(100d, 100d, 160d, 160d),
                BuildingAttributes(hauteur: 12d, usage: "residential")),
            BuildingRegion(
                GeneratedFeatureKind.Annotation,
                "bat-flat",
                "bat-flat#0",
                GameLShape(300d, 100d),
                BuildingAttributes(hauteur: 8d, usage: "industrial")),
            BuildingRegion(GeneratedFeatureKind.Annotation, "multi-0", "multi-0#0", GameSquare(200d, 100d, 260d, 160d), multiAttributes),
            BuildingRegion(GeneratedFeatureKind.Annotation, "multi-0", "multi-0#1", GameSquare(400d, 100d, 460d, 160d), multiAttributes),
            PreviewPayloadFixture.Annotation("bridge-a", BridgeLine(200d, 640d, 900d, 640d)),
            PreviewPayloadFixture.ObjectCandidate("tree-0", 512d, 768d, 1050d, "TreeOak", 90d),
            PreviewPayloadFixture.Waypoint("wp-alpha", 640d, 1280d, 1100d, "alpha"),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");
        var payloadJsonPath = Path.Combine(scratch.Root, "payload.json");

        var result = GeneratedMapPackageConverter.Convert(
            reader,
            MapName,
            target,
            PreviewPayloadFixture.DefaultTextureMap(),
            bridgeRules: new[] { new BridgeRule("vectors") });

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var payloadJson = File.ReadAllText(payloadJsonPath);
        var payloadDigest = Sha256Hex(payloadJsonPath);
        var packageDigests = PackageFileDigests(target);
        var diagnostics = result.Diagnostics.ToArray();

        Assert.Multiple(
            () => Assert.True(PinnedPayloadJsonDigest == payloadDigest, $"payload.json sha256 differs. Actual: {payloadDigest}"),
            () => AssertLinesEqual(PinnedPackageDigests, packageDigests, "Package digests"),
            () => AssertLinesEqual(PinnedDiagnostics, diagnostics, "Diagnostics"),
            () => Assert.DoesNotContain("edgeCut", payloadJson, StringComparison.Ordinal));
    }

    private static string Sha256Hex(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>
    /// Compares lines exactly. The failure message carries every actual line in full because xunit
    /// truncates long collection and string values, which would hide the bytes a pinning run needs.
    /// </summary>
    private static void AssertLinesEqual(IReadOnlyList<string> expected, IReadOnlyList<string> actual, string name)
    {
        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            $"{name} differ. Actual ({actual.Count}):{Environment.NewLine}{string.Join(Environment.NewLine, actual)}");
    }

    private static GeoPolygon GameSquare(double x0, double y0, double x1, double y1) =>
        new(Ring((x0, y0), (x1, y0), (x1, y1), (x0, y1), (x0, y0)));

    private static GeoPolygon GameLShape(double offsetX, double offsetY) =>
        new(Ring(
            (offsetX, offsetY),
            (offsetX + 100d, offsetY),
            (offsetX + 100d, offsetY + 40d),
            (offsetX + 60d, offsetY + 40d),
            (offsetX + 60d, offsetY + 100d),
            (offsetX, offsetY + 100d),
            (offsetX, offsetY)));

    private static GeoLineString BridgeLine(params double[] coordinates)
    {
        var positions = new List<GeoPosition>();

        for (var index = 0; index + 1 < coordinates.Length; index += 2)
        {
            positions.Add(new GeoPosition(new Vector2d(coordinates[index], coordinates[index + 1])));
        }

        return new GeoLineString(positions);
    }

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

    /// <summary>One "relative path sha256" line per file under the package root, ordered by path for stable comparison.</summary>
    private static IReadOnlyList<string> PackageFileDigests(string packageRoot)
    {
        return Directory
            .EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories)
            .Select(file => (Path: Path.GetRelativePath(packageRoot, file), Digest: Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()))
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .Select(entry => $"{entry.Path} {entry.Digest}")
            .ToArray();
    }
}
