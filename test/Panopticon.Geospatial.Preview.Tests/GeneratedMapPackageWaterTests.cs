using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Utilities;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class GeneratedMapPackageWaterTests
{
    [Fact]
    public void SelectedWaterEmitsNativeTriggerWithExplicitLevel()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water()]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader, "selected-water", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var trigger = Assert.Single(result.Model!.PolygonTriggers!.Triggers);
        Assert.Equal((ushort)4, result.Model.PolygonTriggers.Version);
        Assert.True(trigger.IsWater);
        Assert.False(trigger.IsRiver);
        Assert.All(trigger.Points, point => Assert.Equal(12f, point.Z));
        Assert.Contains(result.Notices, notice => notice.Message.Contains("operator-evidence", StringComparison.Ordinal));
    }

    [Fact]
    public void EachSelectedReachRetainsItsOwnExplicitLevelAndStableTrigger()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var first = Water(12, partId: "water-source/reach-a#0");
        var second = Water(-4, new GeoPolygon(Ring((30, 30), (40, 30), (40, 40), (30, 40), (30, 30))), "water-source/reach-b#0");
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [first, second]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-reaches", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var triggers = result.Model!.PolygonTriggers!.Triggers;
        Assert.Equal((ushort)4, result.Model.PolygonTriggers.Version);
        Assert.Equal(2, triggers.Count);
        Assert.All(triggers, trigger =>
        {
            Assert.True(trigger.IsWater);
            Assert.False(trigger.IsRiver);
            Assert.Equal(0u, trigger.RiverStart);
        });
        Assert.Equal(new[] { -4f, 12f }, triggers.Select(trigger => trigger.Points[0].Z).Order().ToArray());
        Assert.Equal(2, triggers.Select(trigger => trigger.TriggerId).Distinct().Count());
        Assert.Contains(result.Notices, notice => notice.Message.Contains("water-source/reach-a#0", StringComparison.Ordinal));
        Assert.Contains(result.Notices, notice => notice.Message.Contains("water-source/reach-b#0", StringComparison.Ordinal));
    }

    [Fact]
    public void ConcaveWaterOutlineTriangulatesToItsExpectedArea()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var concave = Water(geometry: new GeoPolygon(Ring((10, 10), (90, 10), (90, 30), (30, 30), (30, 90), (10, 90), (10, 10))));
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [concave]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-concave", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var trigger = Assert.Single(result.Model!.PolygonTriggers!.Triggers);
        Assert.Equal(2800d, TriangulatedArea(trigger.Points.Select(point => new Vector2(point.X, point.Y)).ToArray()));
    }

    [Fact]
    public void NoOptInLeavesPolygonTriggersAbsent()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader,
            "water-control",
            Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Null(result.Model!.PolygonTriggers);
    }

    [Fact]
    public void NativeHoleOutlineTriangulatesToWaterAreaWithoutFillingIslandAfterReload()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var water = Water(geometry: new GeoPolygon(
            Ring((10, 10), (90, 10), (90, 90), (10, 90), (10, 10)),
            [Ring((40, 40), (60, 40), (60, 60), (40, 60), (40, 40))]));
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [water]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var packagePath = Path.Combine(scratch.Root, "package");
        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-hole", packagePath, PreviewPayloadFixture.DefaultTextureMap(),
            selectedWaterSourceIds: ["water-source"]);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var reloaded = new PackageReader(packagePath).Read();
        var resident = MapPackageConverter.ToMapFile(reloaded);
        var trigger = Assert.Single(resident.PolygonTriggers.Triggers);
        var outline = trigger.Points.Select(point => new Vector2(point.X, point.Y)).ToArray();
        Triangulator.Triangulate(outline, WindingOrder.CounterClockwise, out var vertices, out var indices);
        var totalArea = 0d;
        for (var index = 0; index < indices.Length; index += 3)
        {
            var a = vertices[indices[index]];
            var b = vertices[indices[index + 1]];
            var c = vertices[indices[index + 2]];
            totalArea += Math.Abs(((double)(b.X - a.X) * (c.Y - a.Y)) - ((double)(b.Y - a.Y) * (c.X - a.X))) / 2d;
            var centroid = (a + b + c) / 3f;
            Assert.False(centroid.X > 39 && centroid.X < 61 && centroid.Y > 39 && centroid.Y < 61);
        }

        Assert.Equal(6000d, totalArea);
    }

    [Fact]
    public void SelectedWaterClipsAtPlayableBoundaryAndKeepsNegativeSignedHeight()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var boundary = 2 * ChunkLayout.ChunkSpanGameUnits;
        PreviewPayloadFixture.CreatePayload(scratch.Root, features:
        [
            Water(-12.4, new GeoPolygon(Ring((boundary - 6, 10), (boundary + 6, 10), (boundary + 6, 20), (boundary - 6, 20), (boundary - 6, 10)))),
        ]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-negative", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var trigger = Assert.Single(result.Model!.PolygonTriggers!.Triggers);
        Assert.All(trigger.Points, point => Assert.Equal(-12f, point.Z));
        Assert.Equal(boundary, trigger.Points.Max(point => point.X));
        var notice = Assert.Single(result.Notices, item => item.Code == GeneratedMapPackageDiagnosticCodes.WaterFeatureGenerated);
        Assert.Contains("requested -12.4 m EGM96", notice.Message, StringComparison.Ordinal);
        Assert.Contains("stored -12 game units (-12 m)", notice.Message, StringComparison.Ordinal);
        Assert.Contains("quantization error 0.40000000000000036 m", notice.Message, StringComparison.Ordinal);
        Assert.Contains("operator-evidence", notice.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeCoordinatesUseSignedRoundHalfToEvenBeforeSerialization()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var fractional = Water(geometry: new GeoPolygon(Ring((10.5, 10.5), (20.5, 10.5), (20.5, 20.5), (10.5, 20.5), (10.5, 10.5))));
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [fractional]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-quantized", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var points = Assert.Single(result.Model!.PolygonTriggers!.Triggers).Points;
        Assert.All(points, point =>
        {
            Assert.Equal(MathF.Round(point.X, MidpointRounding.ToEven), point.X);
            Assert.Equal(MathF.Round(point.Y, MidpointRounding.ToEven), point.Y);
            Assert.Equal(MathF.Round(point.Z, MidpointRounding.ToEven), point.Z);
        });
        Assert.Contains(points, point => point.X == 10 && point.Y == 10);
    }

    [Fact]
    public void IdenticalDuplicatePartEmissionCollapsesToOneTrigger()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var water = Water();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [water]);
        using var sourceReader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        using var reader = new FeatureOverrideReader(sourceReader, [water, water]);
        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-dedup", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Single(result.Model!.PolygonTriggers!.Triggers);
    }

    [Fact]
    public void SameSelectedWaterProducesByteIdenticalPackages()
    {
        var first = ConvertAndDigest();
        var second = ConvertAndDigest();
        Assert.Equal(first, second);

        static string[] ConvertAndDigest()
        {
            using var scratch = new PreviewPayloadFixture.ScratchRoot();
            PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water()]);
            using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
            var target = Path.Combine(scratch.Root, "package");
            var result = GeneratedMapPackageConverter.Convert(
                reader, "water-deterministic", target, PreviewPayloadFixture.DefaultTextureMap(),
                selectedWaterSourceIds: ["water-source"]);
            Assert.True(result.Success, string.Join("; ", result.Diagnostics));
            return Directory.GetFiles(target, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(path => Path.GetRelativePath(target, path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
                .ToArray();
        }
    }

    [Fact]
    public void SelectedWaterRejectsMissingMetadataWrongDatumInvalidTopologyAndConflictingDuplicates()
    {
        AssertFailure(Water(includeMetadata: false));
        AssertFailure(Water(datum: "NAVD88"));
        AssertFailure(Water(geometry: new GeoPolygon(Ring((10, 10), (20, 20), (10, 20), (20, 10), (10, 10)))));
        AssertFailure(Water(partId: "same-part"), Water(-2, partId: "same-part"));

        static void AssertFailure(params GeneratedFeature[] features)
        {
            var scratch = new PreviewPayloadFixture.ScratchRoot();
            try
            {
                PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water()]);
                using (var sourceReader = PreviewPayloadFixture.OpenPayload(scratch.Root))
                using (var reader = new FeatureOverrideReader(sourceReader, features))
                {
                    var result = GeneratedMapPackageConverter.Convert(
                        reader, "water-invalid", Path.Combine(scratch.Root, "package"),
                        PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);
                    Assert.False(result.Success);
                    Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid);
                }
            }
            finally
            {
                Directory.CreateDirectory(scratch.Root);
                scratch.Dispose();
            }
        }
    }

    [Fact]
    public void SelectedSourceWithoutWaterFeaturesFailsWithTypedDiagnostic()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water()]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-missing-source", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["not-selected"]);

        Assert.False(result.Success);
        Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterSourceMissing);
    }

    private static GeneratedFeature Water(
        double level = 12,
        GeoPolygon? geometry = null,
        string partId = "water-source/reach-1#0",
        string datum = "EGM96",
        bool includeMetadata = true) => new(
        GeneratedFeatureKind.Water,
        geometry ?? new GeoPolygon(new GeoRing([
            Position(10, 10), Position(20, 10), Position(20, 20),
            Position(10, 20), Position(10, 10),
        ])),
        "water-source", partId, partId, -1,
        includeMetadata
            ? new Dictionary<string, string>
            {
                ["waterLevelMeters"] = level.ToString(CultureInfo.InvariantCulture),
                ["waterLevelDatum"] = datum,
                ["waterLevelUncertaintyMeters"] = "0.2",
                ["waterLevelMethod"] = "survey",
                ["waterLevelEvidence"] = "operator-evidence",
            }

            : new Dictionary<string, string>());

    private static GeoPosition Position(double x, double y) => new(new Vector2d(x, y));

    private static double TriangulatedArea(Vector2[] outline)
    {
        Triangulator.Triangulate(outline, WindingOrder.CounterClockwise, out var vertices, out var indices);
        var totalArea = 0d;
        for (var index = 0; index < indices.Length; index += 3)
        {
            var a = vertices[indices[index]];
            var b = vertices[indices[index + 1]];
            var c = vertices[indices[index + 2]];
            totalArea += Math.Abs(((double)(b.X - a.X) * (c.Y - a.Y)) - ((double)(b.Y - a.Y) * (c.X - a.X))) / 2d;
        }

        return totalArea;
    }

    private static GeoRing Ring(params (double X, double Y)[] positions) =>
        new(positions.Select(point => Position(point.X, point.Y)));

    private sealed class FeatureOverrideReader : IGeneratedMapPayloadReader
    {
        private readonly IGeneratedMapPayloadReader _inner;

        public FeatureOverrideReader(IGeneratedMapPayloadReader inner, IReadOnlyList<GeneratedFeature> features)
        {
            _inner = inner;
            var metadata = inner.Metadata;
            Metadata = new GeneratedMapPayloadMetadata(
                metadata.Grid, metadata.Palette, features, metadata.ManifestSha256Hex, metadata.Provenance, metadata.Chunks);
        }

        public GeneratedMapPayloadMetadata Metadata { get; }

        public GeneratedMapPayloadReport Report => _inner.Report;

        public Panopticon.Geospatial.Generation.TerrainChunk? ReadTerrain(int chunkX, int chunkY, Panopticon.Geospatial.GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadTerrain(chunkX, chunkY, diagnostics, cancellationToken);

        public Panopticon.Geospatial.Generation.MaterialChunk? ReadMaterial(int chunkX, int chunkY, Panopticon.Geospatial.GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadMaterial(chunkX, chunkY, diagnostics, cancellationToken);

        public Panopticon.Geospatial.Generation.TerrainMaskChunk? ReadMask(int chunkX, int chunkY, Panopticon.Geospatial.GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadMask(chunkX, chunkY, diagnostics, cancellationToken);

        public Panopticon.Geospatial.Generation.ImageryChunk? ReadImagery(int chunkX, int chunkY, Panopticon.Geospatial.GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.ReadImagery(chunkX, chunkY, diagnostics, cancellationToken);

        public bool TrySampleHeight(double gameX, double gameY, out double gameZ, Panopticon.Geospatial.GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.TrySampleHeight(gameX, gameY, out gameZ, diagnostics, cancellationToken);

        public bool TrySampleImagery(double gameX, double gameY, out RgbaValue value, Panopticon.Geospatial.GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            _inner.TrySampleImagery(gameX, gameY, out value, diagnostics, cancellationToken);

        public void Dispose()
        {
        }
    }
}
