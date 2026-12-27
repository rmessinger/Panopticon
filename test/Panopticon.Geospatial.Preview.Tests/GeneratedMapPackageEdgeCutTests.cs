using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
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

    [Fact]
    public void BuildingCrossingTheEdge_IsOmittedWithNotice()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var attributes = BuildingAttributes(hauteur: 12d, usage: "residential");
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-cut", "bat-cut#0", GameSquare(0d, 100d, 60d, 160d), attributes, edgeCut: true),
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-kept", "bat-kept#0", GameSquare(300d, 100d, 360d, 160d), attributes),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var building = Assert.Single(result.Model!.Buildings!.Buildings);
        Assert.Equal("bat-kept", building.FeatureId);

        var omission = Assert.Single(NoticesWithCode(result, BuildingEdgeCutOmittedCode));
        Assert.Equal(new[] { "bat-cut/bat-cut#0" }, omission.SourceStableIds);
        Assert.Equal(
            "Omitted building 'vectors/bat-cut': 1 of 1 part(s) cross the map edge; structures cut by the map edge are not drawn.",
            omission.Message);

        var summary = Assert.Single(DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BuildingGenerated));
        Assert.StartsWith("GEO-PKG-013: Generated 1 buildings from 1 source parts (", summary, StringComparison.Ordinal);
        Assert.EndsWith("; omitted: 1 edge-cut building(s) from 1 source parts).", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void OmittedBuilding_RestoresBaselineMasksAndBlendTilePassability()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-cut", "bat-cut#0", GameSquare(0d, 100d, 60d, 160d), BuildingAttributes(), edgeCut: true),
        };
        static byte BaselineMask(long x, long y) => x == 3 && y == 13
            ? (byte)TerrainMaskFlags.Unbuildable
            : (byte)TerrainMaskFlags.None;
        static byte PayloadMask(long x, long y)
        {
            var insideCutBuilding = x is >= 0 and <= 6 && y is >= 10 and <= 16;
            var finalBits = insideCutBuilding ? (byte)3 : BaselineMask(x, y);
            return (byte)(finalBits | (BaselineMask(x, y) << 2));
        }

        PreviewPayloadFixture.CreatePayload(
            scratch.Root,
            features: features,
            maskAt: PayloadMask);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var payloadMask = reader.ReadMask(0, 0, new GeoDiagnosticBag())!;
        var rawZeroBaselineIndex = 12 * ChunkLayout.PointsPerChunkAxis + 2;
        var rawRetainedBaselineIndex = 13 * ChunkLayout.PointsPerChunkAxis + 3;
        Assert.Equal((byte)3, (byte)(payloadMask.Flags.Span[rawZeroBaselineIndex] & 3));
        Assert.Equal((byte)0, (byte)(payloadMask.Flags.Span[rawZeroBaselineIndex] >> 2));
        Assert.Equal((byte)3, (byte)(payloadMask.Flags.Span[rawRetainedBaselineIndex] & 3));
        Assert.Equal((byte)TerrainMaskFlags.Unbuildable, (byte)(payloadMask.Flags.Span[rawRetainedBaselineIndex] >> 2));
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var chunk = Assert.Single(result.Model!.Layout.Chunks, item => item.Key.Cx == 0 && item.Key.Cy == 0);
        var zeroBaselineIndex = 12 * ChunkLayout.PointsPerChunkAxis + 2;
        var retainedBaselineIndex = 13 * ChunkLayout.PointsPerChunkAxis + 3;
        Assert.Equal((byte)TerrainMaskFlags.None, chunk.Masks!.Flags[zeroBaselineIndex]);
        Assert.Equal((byte)TerrainMaskFlags.None, chunk.BaselineMasks!.Flags[zeroBaselineIndex]);
        Assert.Equal((byte)TerrainMaskFlags.Unbuildable, chunk.BaselineMasks.Flags[retainedBaselineIndex]);
        Assert.Equal((byte)TerrainMaskFlags.Unbuildable, chunk.Masks.Flags[retainedBaselineIndex]);

        var blend = result.Model.BlendTileData!;
        Assert.False(blend.Impassability[2, 12]);
        Assert.False(blend.Impassability[3, 13]);
    }

    [Fact]
    public void OmittedBuilding_OverlappingDrawnBuildingRemainsBlocked()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var footprint = GameSquare(120d, 120d, 180d, 180d);
        var attributes = BuildingAttributes();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features:
        [
            BuildingRegion(GeneratedFeatureKind.Annotation, "cut-overlap", "cut-overlap#0", footprint, attributes, edgeCut: true),
            BuildingRegion(GeneratedFeatureKind.Annotation, "drawn-overlap", "drawn-overlap#0", footprint, attributes),
        ],
        maskAt: (x, y) => x is >= 12 and <= 18 && y is >= 12 and <= 18 ? (byte)3 : (byte)0);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Single(result.Model!.Buildings!.Buildings);
        var chunk = Assert.Single(result.Model.Layout.Chunks, item => item.Key.Cx == 0 && item.Key.Cy == 0);
        var index = 15 * ChunkLayout.PointsPerChunkAxis + 15;
        Assert.Equal((byte)3, chunk.Masks!.Flags[index]);
    }

    [Fact]
    public void OmittedBuilding_CrossingChunkSeamRestoresEveryChunkCopy()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        static byte Baseline(long x, long y) => x == 128 && y == 13
            ? (byte)TerrainMaskFlags.Unbuildable
            : (byte)TerrainMaskFlags.None;
        static byte Mask(long x, long y)
        {
            var baseline = Baseline(x, y);
            var inFootprint = x is >= 124 and <= 132 && y is >= 10 and <= 16;
            return (byte)((inFootprint ? 3 : baseline) | (baseline << 2));
        }

        PreviewPayloadFixture.CreatePayload(
            scratch.Root,
            features: [BuildingRegion(GeneratedFeatureKind.Annotation, "seam-cut", "seam-cut#0", GameSquare(1240d, 100d, 1320d, 160d), BuildingAttributes(), edgeCut: true)],
            maskAt: Mask);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        foreach (var chunkX in new[] { 0, 1 })
        {
            var chunk = Assert.Single(result.Model!.Layout.Chunks, item => item.Key.Cx == chunkX && item.Key.Cy == 0);
            var localX = chunkX == 0 ? ChunkLayout.PointsPerChunkAxis - 1 : 0;
            var index = 13 * ChunkLayout.PointsPerChunkAxis + localX;
            Assert.Equal((byte)TerrainMaskFlags.Unbuildable, chunk.Masks!.Flags[index]);
            Assert.Equal((byte)TerrainMaskFlags.Unbuildable, chunk.BaselineMasks!.Flags[index]);
        }
    }

    [Fact]
    public void MultiPartBuildingWithOneCutPart_IsOmittedWhole()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var attributes = BuildingAttributes(hauteur: 12d, usage: "residential");
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "multi-0", "multi-0#0", GameSquare(100d, 100d, 160d, 160d), attributes),
            BuildingRegion(GeneratedFeatureKind.Annotation, "multi-0", "multi-0#1", GameSquare(0d, 300d, 60d, 360d), attributes, edgeCut: true),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Null(result.Model!.Buildings);

        var omission = Assert.Single(NoticesWithCode(result, BuildingEdgeCutOmittedCode));
        Assert.Equal(new[] { "multi-0/multi-0#0", "multi-0/multi-0#1" }, omission.SourceStableIds);
        Assert.Equal(
            "Omitted building 'vectors/multi-0': 1 of 2 part(s) cross the map edge; structures cut by the map edge are not drawn.",
            omission.Message);

        var summary = Assert.Single(DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BuildingGenerated));
        Assert.StartsWith("GEO-PKG-013: Generated 0 buildings from 0 source parts (", summary, StringComparison.Ordinal);
        Assert.EndsWith("; omitted: 1 edge-cut building(s) from 2 source parts).", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void OmittedMultipartBuilding_RestoresEveryPartToItsBaseline()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        static byte Baseline(long x, long y) => (x, y) switch
        {
            (13, 13) => (byte)TerrainMaskFlags.Unbuildable,
            (3, 33) => (byte)TerrainMaskFlags.Impassable,
            _ => (byte)TerrainMaskFlags.None,
        };
        static byte Mask(long x, long y)
        {
            var inFirstPart = x is >= 10 and <= 16 && y is >= 10 and <= 16;
            var inCutPart = x is >= 0 and <= 6 && y is >= 30 and <= 36;
            var baseline = Baseline(x, y);
            return (byte)((inFirstPart || inCutPart ? 3 : baseline) | (baseline << 2));
        }

        var attributes = BuildingAttributes();
        PreviewPayloadFixture.CreatePayload(scratch.Root,
            features:
            [
                BuildingRegion(GeneratedFeatureKind.Annotation, "multipart-cut", "multipart-cut#0", GameSquare(100d, 100d, 160d, 160d), attributes),
                BuildingRegion(GeneratedFeatureKind.Annotation, "multipart-cut", "multipart-cut#1", GameSquare(0d, 300d, 60d, 360d), attributes, edgeCut: true),
            ],
            maskAt: Mask);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Null(result.Model!.Buildings);
        var chunk = Assert.Single(result.Model.Layout.Chunks, item => item.Key.Cx == 0 && item.Key.Cy == 0);
        Assert.Equal((byte)TerrainMaskFlags.Unbuildable, chunk.Masks!.Flags[(13 * ChunkLayout.PointsPerChunkAxis) + 13]);
        Assert.Equal((byte)TerrainMaskFlags.Impassable, chunk.Masks.Flags[(33 * ChunkLayout.PointsPerChunkAxis) + 3]);
        Assert.Equal(chunk.BaselineMasks!.Flags[(13 * ChunkLayout.PointsPerChunkAxis) + 13], chunk.Masks.Flags[(13 * ChunkLayout.PointsPerChunkAxis) + 13]);
        Assert.Equal(chunk.BaselineMasks.Flags[(33 * ChunkLayout.PointsPerChunkAxis) + 3], chunk.Masks.Flags[(33 * ChunkLayout.PointsPerChunkAxis) + 3]);
    }

    [Fact]
    public void RetainedClippedBuilding_OverlappingOmittedClaimRemainsBlocked()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var footprint = GameSquare(0d, 100d, 60d, 160d);
        var attributes = BuildingAttributes();
        PreviewPayloadFixture.CreatePayload(scratch.Root,
            features:
            [
                BuildingRegion(GeneratedFeatureKind.Annotation, "retained-mask", "retained-mask#0", footprint, attributes, edgeCut: true, retainClipped: true),
                BuildingRegion(GeneratedFeatureKind.Annotation, "omitted-mask", "omitted-mask#0", footprint, attributes, edgeCut: true),
            ],
            maskAt: (x, y) => x is >= 0 and <= 6 && y is >= 10 and <= 16 ? (byte)3 : (byte)0);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Equal("retained-mask", Assert.Single(result.Model!.Buildings!.Buildings).FeatureId);
        var chunk = Assert.Single(result.Model.Layout.Chunks, item => item.Key.Cx == 0 && item.Key.Cy == 0);
        Assert.Equal((byte)3, chunk.Masks!.Flags[(13 * ChunkLayout.PointsPerChunkAxis) + 3]);
    }

    [Fact]
    public void BuildingTouchingTheEdge_IsKept()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-touch", "bat-touch#0", GameSquare(0d, 100d, 60d, 160d), BuildingAttributes(hauteur: 12d, usage: "residential")),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Single(result.Model!.Buildings!.Buildings);
        Assert.Empty(NoticesWithCode(result, BuildingEdgeCutOmittedCode));
        var summary = Assert.Single(DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BuildingGenerated));
        Assert.DoesNotContain("omitted", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void BridgeLineCrossingTheEdge_IsOmittedWithNotice()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature>
        {
            BridgeSpan("bridge-cut", 0d, 640d, 700d, 640d, edgeCut: true),
            BridgeSpan("bridge-kept", 1200d, 500d, 1800d, 700d, edgeCut: false),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");
        var rules = new[] { new BridgeRule("vectors") };

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap(), bridgeRules: rules);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var omission = Assert.Single(NoticesWithCode(result, BridgeEdgeCutOmittedCode));
        Assert.Equal(new[] { "bridge-cut/bridge-cut#0" }, omission.SourceStableIds);
        Assert.Equal(
            "Omitted bridge 'bridge-cut/bridge-cut#0': its source line crosses the map edge; structures cut by the map edge are not drawn.",
            omission.Message);
        Assert.Equal(
            new[] { "GEO-PKG-019: Emitted 1 bridge pair(s) (2 placed objects) from the bridge rules; omitted 1 edge-cut bridge line(s)." },
            DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BridgePairsEmitted));
        Assert.Empty(DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BridgeFeaturesSkipped));

        var objects = new PackageReader(target).Read().Objects!.Objects;
        Assert.Equal(2, objects.Count);
        Assert.Equal("Bridge_1_Start", objects[0].StableId);
        Assert.Equal("Bridge_1_End", objects[1].StableId);
        Assert.Equal(1200d, objects[0].X.Value);
        Assert.Equal(500d, objects[0].Y.Value);
        Assert.Equal(1800d, objects[1].X.Value);
        Assert.Equal(700d, objects[1].Y.Value);
    }

    [Fact]
    public void CutBridgeLine_AloneLeavesLandingTerrainUntouched()
    {
        // One payload per conversion, following the builder tests: a payload directory is opened once.
        using var plainScratch = new PreviewPayloadFixture.ScratchRoot();
        using var bridgedScratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(plainScratch.Root, features: [BridgeSpan("bridge-cut", 0d, 640d, 700d, 640d, edgeCut: true)]);
        PreviewPayloadFixture.CreatePayload(bridgedScratch.Root, features: [BridgeSpan("bridge-cut", 0d, 640d, 700d, 640d, edgeCut: true)]);
        var plainTarget = Path.Combine(plainScratch.Root, "package");
        var bridgedTarget = Path.Combine(bridgedScratch.Root, "package");

        using (var plainReader = PreviewPayloadFixture.OpenPayload(plainScratch.Root))
        {
            var plain = GeneratedMapPackageConverter.Convert(plainReader, MapName, plainTarget, PreviewPayloadFixture.DefaultTextureMap());
            Assert.True(plain.Success, string.Join("; ", plain.Diagnostics));
        }

        using (var bridgedReader = PreviewPayloadFixture.OpenPayload(bridgedScratch.Root))
        {
            var bridged = GeneratedMapPackageConverter.Convert(
                bridgedReader,
                MapName,
                bridgedTarget,
                PreviewPayloadFixture.DefaultTextureMap(),
                bridgeRules: new[] { new BridgeRule("vectors") });

            Assert.True(bridged.Success, string.Join("; ", bridged.Diagnostics));
            Assert.Single(NoticesWithCode(bridged, BridgeEdgeCutOmittedCode));
            Assert.Equal(
                new[] { "GEO-PKG-019: Emitted 0 bridge pair(s) (0 placed objects) from the bridge rules; omitted 1 edge-cut bridge line(s)." },
                DiagnosticsWithCode(bridged, GeneratedMapPackageDiagnosticCodes.BridgePairsEmitted));
            Assert.Empty(DiagnosticsWithCode(bridged, GeneratedMapPackageDiagnosticCodes.BridgeLandingGrading));
        }

        // Grading never ran for the omitted line, so the landing heights match the rule-free package.
        var plainHeights = HeightDigests(plainTarget);
        Assert.NotEmpty(plainHeights);
        Assert.Equal(plainHeights, HeightDigests(bridgedTarget));

        foreach (var target in new[] { plainTarget, bridgedTarget })
        {
            var model = new PackageReader(target).Read();
            Assert.True(model.Objects is null || model.Objects.Objects.Count == 0, target);
        }
    }

    [Fact]
    public void OmittedBuildings_DoNotContributeToHeightFallbackMedians()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-cut", "bat-cut#0", GameSquare(0d, 100d, 60d, 160d), BuildingAttributes(hauteur: 30d, usage: "solo"), edgeCut: true),
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-global", "bat-global#0", GameSquare(300d, 100d, 360d, 160d), BuildingAttributes(hauteur: null, usage: "solo")),
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-attr", "bat-attr#0", GameSquare(500d, 100d, 560d, 160d), BuildingAttributes(hauteur: 10d, usage: "other")),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var buildings = result.Model!.Buildings!.Buildings.ToDictionary(building => building.FeatureId, StringComparer.Ordinal);
        Assert.Equal(2, buildings.Count);
        Assert.False(buildings.ContainsKey("bat-cut"));

        // The omitted building's 30 m height must not seed the "solo" usage bucket, so
        // bat-global falls back to the global median of the remaining heights alone.
        Assert.Equal("GlobalMedian", buildings["bat-global"].HeightSource);
        Assert.Equal(10d, buildings["bat-global"].HeightMeters);
        Assert.Equal("SourceAttribute", buildings["bat-attr"].HeightSource);
        Assert.Equal(10d, buildings["bat-attr"].HeightMeters);
    }

    [Fact]
    public void RetainedClippedBuilding_IsDrawnClippedWithNoticeAndReloadsFromThePackage()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var attributes = BuildingAttributes(hauteur: 12d, usage: "residential");
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-clip", "bat-clip#0", GameSquare(0d, 100d, 60d, 160d), attributes, edgeCut: true, retainClipped: true),
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-kept", "bat-kept#0", GameSquare(300d, 100d, 360d, 160d), attributes),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Equal(new[] { "bat-clip", "bat-kept" }, result.Model!.Buildings!.Buildings.Select(building => building.FeatureId).Order());
        Assert.Empty(NoticesWithCode(result, BuildingEdgeCutOmittedCode));

        var retained = Assert.Single(NoticesWithCode(result, BuildingRetainedClippedCode));
        Assert.Equal(new[] { "bat-clip/bat-clip#0" }, retained.SourceStableIds);
        Assert.Equal(
            "Retained clipped building 'vectors/bat-clip': 1 of 1 part(s) cross the map edge; the import edge-extension decision retains this building clipped, so it is drawn.",
            retained.Message);

        var summary = Assert.Single(DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BuildingGenerated));
        Assert.StartsWith("GEO-PKG-013: Generated 2 buildings from 2 source parts (", summary, StringComparison.Ordinal);
        Assert.EndsWith("; retained clipped: 1 building(s)).", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("omitted:", summary, StringComparison.Ordinal);

        var clipped = result.Model!.Buildings!.Buildings.Single(building => building.FeatureId == "bat-clip");
        Assert.Equal((0d, 60d), OuterXBounds(Assert.Single(clipped.Parts).Footprint));

        var reloaded = new PackageReader(target).Read().Buildings!.Buildings;
        Assert.Equal(new[] { "bat-clip", "bat-kept" }, reloaded.Select(building => building.FeatureId).Order());
        var reloadedClipped = reloaded.Single(building => building.FeatureId == "bat-clip");
        Assert.Equal("bat-clip/bat-clip#0", Assert.Single(reloadedClipped.Parts).PartStableId);
        Assert.Equal((0d, 60d), OuterXBounds(Assert.Single(reloadedClipped.Parts).Footprint));
    }

    [Fact]
    public void RetainedClippedBuilding_ContributesToHeightMedians()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-clip", "bat-clip#0", GameSquare(0d, 100d, 60d, 160d), BuildingAttributes(hauteur: 30d, usage: "solo"), edgeCut: true, retainClipped: true),
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-global", "bat-global#0", GameSquare(300d, 100d, 360d, 160d), BuildingAttributes(hauteur: null, usage: "solo")),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var buildings = result.Model!.Buildings!.Buildings.ToDictionary(building => building.FeatureId, StringComparer.Ordinal);
        Assert.Equal("UsageMedian", buildings["bat-global"].HeightSource);
        Assert.Equal(30d, buildings["bat-global"].HeightMeters);

        var reloaded = new PackageReader(target).Read().Buildings!.Buildings.ToDictionary(building => building.FeatureId, StringComparer.Ordinal);
        Assert.Equal("UsageMedian", reloaded["bat-global"].HeightSource);
        Assert.Equal(30d, reloaded["bat-global"].HeightMeters);
    }

    [Fact]
    public void MixedRetainedAndOrdinaryCutBuildings_KeepOnlyTheRetainedOne()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-keep", "bat-keep#0", GameSquare(0d, 100d, 60d, 160d), BuildingAttributes(hauteur: 20d, usage: "solo"), edgeCut: true, retainClipped: true),
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-cut", "bat-cut#0", GameSquare(0d, 300d, 60d, 360d), BuildingAttributes(hauteur: 99d, usage: "solo"), edgeCut: true),
            BuildingRegion(GeneratedFeatureKind.Annotation, "bat-global", "bat-global#0", GameSquare(300d, 100d, 360d, 160d), BuildingAttributes(hauteur: null, usage: "solo")),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var buildings = result.Model!.Buildings!.Buildings.ToDictionary(building => building.FeatureId, StringComparer.Ordinal);
        Assert.Equal(new[] { "bat-global", "bat-keep" }, buildings.Keys.Order());
        Assert.Equal("UsageMedian", buildings["bat-global"].HeightSource);
        Assert.Equal(20d, buildings["bat-global"].HeightMeters);

        var omission = Assert.Single(NoticesWithCode(result, BuildingEdgeCutOmittedCode));
        Assert.Equal(new[] { "bat-cut/bat-cut#0" }, omission.SourceStableIds);
        var retained = Assert.Single(NoticesWithCode(result, BuildingRetainedClippedCode));
        Assert.Equal(new[] { "bat-keep/bat-keep#0" }, retained.SourceStableIds);

        var summary = Assert.Single(DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BuildingGenerated));
        Assert.StartsWith("GEO-PKG-013: Generated 2 buildings from 2 source parts (", summary, StringComparison.Ordinal);
        Assert.EndsWith("; omitted: 1 edge-cut building(s) from 1 source parts; retained clipped: 1 building(s)).", summary, StringComparison.Ordinal);

        var reloaded = new PackageReader(target).Read().Buildings!.Buildings.Select(building => building.FeatureId).Order();
        Assert.Equal(new[] { "bat-global", "bat-keep" }, reloaded);
    }

    [Fact]
    public void MultiPartBuildingWithRetainedCutPart_StaysWhole()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var attributes = BuildingAttributes(hauteur: 12d, usage: "residential");
        var features = new List<GeneratedFeature>
        {
            BuildingRegion(GeneratedFeatureKind.Annotation, "multi-0", "multi-0#0", GameSquare(100d, 100d, 160d, 160d), attributes),
            BuildingRegion(GeneratedFeatureKind.Annotation, "multi-0", "multi-0#1", GameSquare(0d, 300d, 60d, 360d), attributes, edgeCut: true, retainClipped: true),
        };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var building = Assert.Single(result.Model!.Buildings!.Buildings);
        Assert.Equal(2, building.Parts.Count);
        Assert.Empty(NoticesWithCode(result, BuildingEdgeCutOmittedCode));

        var retained = Assert.Single(NoticesWithCode(result, BuildingRetainedClippedCode));
        Assert.Equal(new[] { "multi-0/multi-0#0", "multi-0/multi-0#1" }, retained.SourceStableIds);
        Assert.Equal(
            "Retained clipped building 'vectors/multi-0': 1 of 2 part(s) cross the map edge; the import edge-extension decision retains this building clipped, so it is drawn.",
            retained.Message);

        var summary = Assert.Single(DiagnosticsWithCode(result, GeneratedMapPackageDiagnosticCodes.BuildingGenerated));
        Assert.StartsWith("GEO-PKG-013: Generated 1 buildings from 2 source parts (", summary, StringComparison.Ordinal);
        Assert.EndsWith("; retained clipped: 1 building(s)).", summary, StringComparison.Ordinal);

        var reloaded = Assert.Single(new PackageReader(target).Read().Buildings!.Buildings);
        Assert.Equal("multi-0", reloaded.FeatureId);
        Assert.Equal(2, reloaded.Parts.Count);
    }

    private const string BuildingEdgeCutOmittedCode = "GEO-PKG-046";

    private const string BuildingRetainedClippedCode = "GEO-PKG-048";

    private const string BridgeEdgeCutOmittedCode = "GEO-PKG-047";

    private static (double Min, double Max) OuterXBounds(VectorGeometry footprint)
    {
        var polygon = Assert.IsType<VectorPolygonGeometry>(footprint);
        var xs = polygon.OuterRing.Positions.Select(position => position.X).ToArray();
        return (xs.Min(), xs.Max());
    }

    private static GeneratedFeature BridgeSpan(string featureId, double x0, double y0, double x1, double y1, bool edgeCut)
    {
        return new GeneratedFeature(
            GeneratedFeatureKind.Annotation,
            BridgeLine(x0, y0, x1, y1),
            "vectors",
            featureId,
            featureId + "#0",
            -1,
            edgeCut: edgeCut);
    }

    private static IReadOnlyList<GeneratedMapPackageNotice> NoticesWithCode(GeneratedMapPackageResult result, string code)
    {
        return result.Notices.Where(notice => notice.Code == code).ToArray();
    }

    private static IReadOnlyList<string> DiagnosticsWithCode(GeneratedMapPackageResult result, string code)
    {
        return result.Diagnostics.Where(diagnostic => diagnostic.StartsWith(code + ":", StringComparison.Ordinal)).ToArray();
    }

    private static IReadOnlyList<string> HeightDigests(string packageRoot)
    {
        return PackageFileDigests(packageRoot)
            .Where(entry => entry.StartsWith("layers/heights_", StringComparison.Ordinal))
            .ToArray();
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
        int ruleIndex = 0,
        bool edgeCut = false,
        bool retainClipped = false) => kind switch
        {
            GeneratedFeatureKind.Passability => new GeneratedFeature(kind, polygon, "vectors", featureId, partId, ruleIndex, attributes, passable: false, edgeCut: edgeCut, retainClipped: retainClipped),
            GeneratedFeatureKind.Buildability => new GeneratedFeature(kind, polygon, "vectors", featureId, partId, ruleIndex, attributes, buildable: false, edgeCut: edgeCut, retainClipped: retainClipped),
            _ => new GeneratedFeature(kind, polygon, "vectors", featureId, partId, ruleIndex, attributes, edgeCut: edgeCut, retainClipped: retainClipped),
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
