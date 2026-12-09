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
using Panopticon.Content.Importing.Units.Materialization;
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
    // Metric cutover scale: fixture distances are authored in legacy game units; runtime values are meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const float FlatHeight = 1000f;

    private const int LatticeMax = 2 * ChunkLayout.IntervalsPerChunk;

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

        // The -4 m reach needs a 12 game unit bed below its plane, so the origin moves down by
        // 15 game units and both stored z values move up by 15: the -4 m plane stores 11, the 12 m plane 27.
        Assert.Equal(new[] { 11f, 27f }, triggers.Select(trigger => trigger.Points[0].Z).Order().ToArray());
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
            Assert.False(centroid.X > 39 * S && centroid.X < 61 * S && centroid.Y > 39 * S && centroid.Y < 61 * S);
        }

        var expectedArea = UnitConversionPolicy.ScaleArea(6000d);
        Assert.True(Math.Abs(totalArea - expectedArea) <= expectedArea * 1e-6, $"triangulated area {totalArea}, expected {expectedArea}.");
    }

    // A negative level needs a bed below zero, so the origin moves down until the bed fits.
    // The clipping assertion moved here from the former negative-level test, which could not
    // succeed with the origin fixed.
    [Fact]
    public void SelectedWaterClipsAtPlayableBoundaryAndReferencesNegativeLevelAboveShiftedOrigin()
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

        // Bed -12 - 8 = -20, so the origin moves to -20 m and the stored plane is -12 + 20 = 8.
        Assert.All(trigger.Points, point => Assert.Equal(8f, point.Z));
        Assert.Equal(-20d, result.Model.Layout.GeospatialTransform.VerticalOrigin!.Value.Value);
        Assert.Equal(boundary, trigger.Points.Max(point => point.X));
        var notice = Assert.Single(result.Notices, item => item.Code == GeneratedMapPackageDiagnosticCodes.WaterFeatureGenerated);
        Assert.Contains("requested -12.4 m EGM96", notice.Message, StringComparison.Ordinal);
        Assert.Contains("stored 8 game units (-12 m)", notice.Message, StringComparison.Ordinal);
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

    // 1. Flat terrain under a square polygon that straddles the chunk seam at lattice 128: every
    // lattice point of every chunk copy (core and apron) equals the carve plan, outside points are unchanged.
    [Fact]
    public void FlatWaterCarvesEveryCoveredSampleInEveryChunkCopy()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        const double left = 1245d;
        const double right = 1315d;
        var water = Water(12, geometry: Square(left, left, right, right));
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [water], heightOverride: static (_, _) => FlatHeight);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader, "flat-carve", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var model = result.Model!;
        Assert.Equal(12f, Assert.Single(model.PolygonTriggers!.Triggers).Points[0].Z);

        AssertChunkCopiesMatch(model, (x, y) => ExpectedCarve(x, y, left, left, right, right, FlatHeight, 12d, 8d));

        // Chunk (0,0) and chunk (1,0) both store lattice x=127, 128 and 129 on the seam row y=128.
        foreach (var x in new[] { 127, 128, 129 })
        {
            var expected = ExpectedCarve(x, 128, left, left, right, right, FlatHeight, 12d, 8d);
            Assert.True(expected < FlatHeight);
            Assert.Equal(expected, StoredAt(model, 0, 0, x, 128));
            Assert.Equal(expected, StoredAt(model, 1, 0, x, 128));
        }
    }

    // 2. A hole keeps the original heights inside it; the ground ringing the hole is carved.
    [Fact]
    public void HoleInsideWaterKeepsOriginalHeights()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var water = Water(12, geometry: new GeoPolygon(
            Ring((45, 45), (155, 45), (155, 155), (45, 155), (45, 45)),
            [Ring((92, 92), (108, 92), (108, 108), (92, 108), (92, 92))]));
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [water], heightOverride: static (_, _) => FlatHeight);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader, "water-hole-carve", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var model = result.Model!;
        Assert.Equal(FlatHeight, StoredAt(model, 0, 0, 10, 10));
        Assert.Equal(FlatHeight, StoredAt(model, 1, 0, 10, 10));
        Assert.True(StoredAt(model, 0, 0, 9, 10) < FlatHeight);
    }

    // 3. Depth rule: a shallow channel needs a justification; a 6 game unit channel does not.
    [Fact]
    public void ShallowWaterDepthNeedsJustificationAndDeepWaterDoesNot()
    {
        using (var scratch = new PreviewPayloadFixture.ScratchRoot())
        {
            PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water(depthMeters: 2d)]);
            using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
            var result = GeneratedMapPackageConverter.Convert(
                reader, "shallow-unjustified", Path.Combine(scratch.Root, "package"),
                PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

            Assert.False(result.Success);
            Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterDepthTooShallow);
        }

        using (var scratch = new PreviewPayloadFixture.ScratchRoot())
        {
            PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water(depthMeters: 2d, justification: "surveyed-channel")], heightOverride: static (_, _) => FlatHeight);
            using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
            var result = GeneratedMapPackageConverter.Convert(
                reader, "shallow-justified", Path.Combine(scratch.Root, "package"),
                PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

            Assert.True(result.Success, string.Join("; ", result.Diagnostics));
            Assert.Contains(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterTerrainCarved
                && notice.Message.Contains("channel depth 2 game units (nominal)", StringComparison.Ordinal));
            Assert.True(StoredAt(result.Model!, 0, 0, 1, 1) < FlatHeight);
        }

        using (var scratch = new PreviewPayloadFixture.ScratchRoot())
        {
            PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water(depthMeters: 6d)]);
            using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
            var result = GeneratedMapPackageConverter.Convert(
                reader, "deep-unjustified", Path.Combine(scratch.Root, "package"),
                PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

            Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        }
    }

    // 4. Two bodies at different levels keep their own z and each carves below its own plane; a
    // terrain bump outside both polygons is untouched.
    [Fact]
    public void TwoWaterBodiesCarveBelowTheirOwnPlanesAndBumpOutsideIsUnchanged()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var lower = Water(12, geometry: Square(45, 45, 95, 95), partId: "water-source/lower#0");
        var upper = Water(20, geometry: Square(145, 145, 195, 195), partId: "water-source/upper#0");
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [lower, upper], heightOverride: static (x, y) => x == 30 && y == 30 ? 1050f : FlatHeight);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader, "two-bodies", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var model = result.Model!;
        Assert.Equal(new[] { 12f, 20f }, model.PolygonTriggers!.Triggers.Select(trigger => trigger.Points[0].Z).Order().ToArray());

        var lowerCentre = StoredAt(model, 0, 0, 7, 7);
        var upperCentre = StoredAt(model, 0, 0, 17, 17);
        Assert.Equal((float)WaterTerrainCarver.TargetHeight(FlatHeight, 25d, 12d, 4d, WaterTerrainCarver.TaperLengthGameUnits), lowerCentre);
        Assert.Equal((float)WaterTerrainCarver.TargetHeight(FlatHeight, 25d, 20d, 12d, WaterTerrainCarver.TaperLengthGameUnits), upperCentre);
        Assert.True(lowerCentre < 12f);
        Assert.True(upperCentre < 20f);
        Assert.Equal(1050f, StoredAt(model, 0, 0, 30, 30));
    }

    // 5. Opt-out identity: without the opt-in the water feature changes neither the stored heights
    // nor the layout origin, and the package bytes are deterministic.
    [Fact]
    public void WithoutOptInWaterFeatureLeavesHeightsAndOriginUntouched()
    {
        using var withWater = new PreviewPayloadFixture.ScratchRoot();
        using var withoutWater = new PreviewPayloadFixture.ScratchRoot();
        var water = Water(12, geometry: Square(45, 45, 155, 155), depthMeters: 6d);
        PreviewPayloadFixture.CreatePayload(withWater.Root, features: [water], heightOverride: static (_, _) => FlatHeight);
        PreviewPayloadFixture.CreatePayload(withoutWater.Root, features: PreviewPayloadFixture.DefaultFeatures(), heightOverride: static (_, _) => FlatHeight);

        using var waterReader = PreviewPayloadFixture.OpenPayload(withWater.Root);
        using var plainReader = PreviewPayloadFixture.OpenPayload(withoutWater.Root);
        var waterResult = GeneratedMapPackageConverter.Convert(waterReader, "opt-out", Path.Combine(withWater.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());
        var plainResult = GeneratedMapPackageConverter.Convert(plainReader, "opt-out", Path.Combine(withoutWater.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(waterResult.Success, string.Join("; ", waterResult.Diagnostics));
        Assert.True(plainResult.Success, string.Join("; ", plainResult.Diagnostics));
        Assert.Equal(0d, plainResult.Model!.Layout.GeospatialTransform.VerticalOrigin!.Value.Value);
        Assert.Equal(0d, waterResult.Model!.Layout.GeospatialTransform.VerticalOrigin!.Value.Value);
        Assert.Null(waterResult.Model.PolygonTriggers);
        Assert.DoesNotContain(waterResult.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterOriginShifted
            || notice.Code == GeneratedMapPackageDiagnosticCodes.WaterTerrainCarved);
        Assert.Equal(
            plainResult.Model.Layout.Chunks.SelectMany(chunk => chunk.Heights.Samples).ToArray(),
            waterResult.Model.Layout.Chunks.SelectMany(chunk => chunk.Heights.Samples).ToArray());
        // The water polygon still reaches the vector layer and provenance without the opt-in (as the base
        // converter does), so the manifest differs from the water-free package; the opt-out path itself is
        // deterministic, which is what this asserts.
        var repeat = GeneratedMapPackageConverter.Convert(waterReader, "opt-out", Path.Combine(withWater.Root, "package-repeat"), PreviewPayloadFixture.DefaultTextureMap());
        Assert.True(repeat.Success, string.Join("; ", repeat.Diagnostics));
        Assert.Equal(PackageDigest(Path.Combine(withWater.Root, "package")), PackageDigest(Path.Combine(withWater.Root, "package-repeat")));
    }

    // An exact half unit against the payload origin: 2.5 rounds half to even to 2 at origin 0. Re-deriving
    // z against the shifted origin (-15) would round 17.5 to 18; the stored z must be payloadZ + 15 = 17.
    [Fact]
    public void HalfUnitLevelStoresPayloadZPlusShiftAndKeepsThePlaneHeight()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water(2.5d, depthMeters: 13d)]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader, "half-unit", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var model = result.Model!;
        var origin = model.Layout.GeospatialTransform.VerticalOrigin!.Value.Value;
        Assert.Equal(-15d, origin);
        var trigger = Assert.Single(model.PolygonTriggers!.Triggers);
        Assert.All(trigger.Points, point => Assert.Equal(17f, point.Z));

        // Payload origin 0 m plus payload z 2 game units (2.5 rounds to 2) at 1 m per game unit.
        const double payloadPlaneMeters = 2d;
        var storedPlaneMeters = origin + (trigger.Points[0].Z * 1d / 1d);
        Assert.True(Math.Abs(storedPlaneMeters - payloadPlaneMeters) < 1e-9, $"stored {storedPlaneMeters} m, payload {payloadPlaneMeters} m");
    }

    // Player starts are terrain-relative: Z stays 0 with and without the origin shift; the layout origin moves.
    [Fact]
    public void SkirmishStartsStayTerrainRelativeAcrossOriginShift()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water(12, depthMeters: 18d)]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        GeneratedMapSkirmishSlot[] slots =
        [
            new("FactionAmerica", 100d, 100d),
            new("FactionGLA", 300d, 300d),
        ];

        var plain = GeneratedMapPackageConverter.Convert(
            reader, "skirmish-plain", Path.Combine(scratch.Root, "plain"),
            PreviewPayloadFixture.DefaultTextureMap(), skirmishSlots: slots);
        var shifted = GeneratedMapPackageConverter.Convert(
            reader, "skirmish-shifted", Path.Combine(scratch.Root, "shifted"),
            PreviewPayloadFixture.DefaultTextureMap(), skirmishSlots: slots, selectedWaterSourceIds: ["water-source"]);

        Assert.True(plain.Success, string.Join("; ", plain.Diagnostics));
        Assert.True(shifted.Success, string.Join("; ", shifted.Diagnostics));
        Assert.Equal(0d, plain.Model!.Layout.GeospatialTransform.VerticalOrigin!.Value.Value);
        Assert.Equal(-10d, shifted.Model!.Layout.GeospatialTransform.VerticalOrigin!.Value.Value);

        foreach (var model in new[] { plain.Model!, shifted.Model! })
        {
            var starts = model.Objects!.Objects.Where(placed => placed.StableId.StartsWith("Player_", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, starts.Length);
            Assert.All(starts, start => Assert.Equal(0d, start.Z.Value));
        }
    }

    // One notice names the old origin, the new origin and the shift when the bed is negative; none when it fits.
    [Fact]
    public void OriginShiftEmitsExactlyOneNoticeNamingOldOriginNewOriginAndShift()
    {
        using (var scratch = new PreviewPayloadFixture.ScratchRoot())
        {
            PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water(12, depthMeters: 18d)]);
            using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
            var result = GeneratedMapPackageConverter.Convert(
                reader, "shift-notice", Path.Combine(scratch.Root, "package"),
                PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

            Assert.True(result.Success, string.Join("; ", result.Diagnostics));
            var notice = Assert.Single(result.Notices, item => item.Code == GeneratedMapPackageDiagnosticCodes.WaterOriginShifted);
            Assert.Contains("from 0 m to -10 m", notice.Message, StringComparison.Ordinal);
            Assert.Contains("shifted by 10 game units", notice.Message, StringComparison.Ordinal);
        }

        using (var scratch = new PreviewPayloadFixture.ScratchRoot())
        {
            PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water()]);
            using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
            var result = GeneratedMapPackageConverter.Convert(
                reader, "no-shift-notice", Path.Combine(scratch.Root, "package"),
                PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

            Assert.True(result.Success, string.Join("; ", result.Diagnostics));
            Assert.DoesNotContain(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterOriginShifted);
        }
    }

    private static string[] PackageDigest(string target) =>
        Directory.GetFiles(target, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(target, path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
            .ToArray();

    // A. Origin shift keeps world heights: flat zero terrain, level 1 m, depth 6.6 m; the bed is -5.6,
    // so the shift is 10 game units. Stored heights move by +10 and the origin by -10, so every
    // uncarved sample and the waypoint keep their world height.
    [Fact]
    public void OriginShiftKeepsWorldHeightsAndWaypointAltitude()
    {
        using var onScratch = new PreviewPayloadFixture.ScratchRoot();
        using var offScratch = new PreviewPayloadFixture.ScratchRoot();
        var water = Water(1d, geometry: Square(45, 45, 155, 155), depthMeters: 6.6d);
        var waypoint = PreviewPayloadFixture.Waypoint("wp-known", 300d, 300d, 4.5d, "known");
        PreviewPayloadFixture.CreatePayload(onScratch.Root, features: [water, waypoint], heightOverride: static (_, _) => 0f);
        PreviewPayloadFixture.CreatePayload(offScratch.Root, features: [water, waypoint], heightOverride: static (_, _) => 0f);

        using var onReader = PreviewPayloadFixture.OpenPayload(onScratch.Root);
        using var offReader = PreviewPayloadFixture.OpenPayload(offScratch.Root);
        var on = GeneratedMapPackageConverter.Convert(onReader, "shift-on", Path.Combine(onScratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);
        var off = GeneratedMapPackageConverter.Convert(offReader, "shift-off", Path.Combine(offScratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(on.Success, string.Join("; ", on.Diagnostics));
        Assert.True(off.Success, string.Join("; ", off.Diagnostics));
        var onModel = on.Model!;
        var offModel = off.Model!;

        var oldOrigin = offModel.Layout.GeospatialTransform.VerticalOrigin!.Value.Value;
        var newOrigin = onModel.Layout.GeospatialTransform.VerticalOrigin!.Value.Value;
        Assert.Equal(oldOrigin - (10d * 1d / 1d), newOrigin, 9);

        var trigger = Assert.Single(onModel.PolygonTriggers!.Triggers);
        Assert.All(trigger.Points, point => Assert.Equal(11f, point.Z));

        var plane = 11d;
        var bed = plane - 6.6d;
        for (var y = 0; y <= LatticeMax; y++)
        {
            for (var x = 0; x <= LatticeMax; x++)
            {
                // Column x = 128 is core in chunk 0 and chunk 1 alike; the last column only exists in chunk 1.
                var ownerX = Math.Min(x / ChunkLayout.IntervalsPerChunk, 1);
                var ownerY = Math.Min(y / ChunkLayout.IntervalsPerChunk, 1);
                var onHeight = StoredAt(onModel, ownerX, ownerY, x, y);
                var offHeight = StoredAt(offModel, ownerX, ownerY, x, y);
                var inside = x * 10d >= 45 && x * 10d <= 155 && y * 10d >= 45 && y * 10d <= 155;

                if (!inside)
                {
                    Assert.Equal(offHeight + 10f, onHeight);
                    Assert.Equal(offHeight + oldOrigin, onHeight + newOrigin, 9);
                    continue;
                }

                var distance = Math.Min(Math.Min(x * 10d - 45, 155 - x * 10d), Math.Min(y * 10d - 45, 155 - y * 10d));
                Assert.Equal((float)WaterTerrainCarver.TargetHeight(offHeight + 10d, distance, plane, bed, WaterTerrainCarver.TaperLengthGameUnits), onHeight);
            }
        }

        var onWaypoint = Assert.Single(onModel.Waypoints!.Waypoints, waypoint => waypoint.StableId == "wp-known");
        var offWaypoint = Assert.Single(offModel.Waypoints!.Waypoints, waypoint => waypoint.StableId == "wp-known");
        Assert.Equal(offWaypoint.Z.Value + oldOrigin, onWaypoint.Z.Value + newOrigin, 9);
        Assert.Contains(on.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterOriginShifted
            && notice.Message.Contains("world heights are unchanged; only stored values are re-referenced", StringComparison.Ordinal));
    }

    // B. Beds that already fit above zero do not move the origin.
    [Fact]
    public void OriginIsUnchangedWhenEveryBedFitsAboveTheHeightOrigin()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water()]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader, "no-shift", Path.Combine(scratch.Root, "package"),
            PreviewPayloadFixture.DefaultTextureMap(), selectedWaterSourceIds: ["water-source"]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Equal(0d, result.Model!.Layout.GeospatialTransform.VerticalOrigin!.Value.Value);
        Assert.DoesNotContain(result.Notices, notice => notice.Code == GeneratedMapPackageDiagnosticCodes.WaterOriginShifted);
    }

    // C. Without the opt-in, the layout origin is the payload origin even when a water feature is present.
    [Fact]
    public void WithoutOptInTheLayoutOriginIsThePayloadOrigin()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: [Water(1d, depthMeters: 6.6d)]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(
            reader, "no-optin-origin", Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Equal(0d, result.Model!.Layout.GeospatialTransform.VerticalOrigin!.Value.Value);
        Assert.Null(result.Model.PolygonTriggers);
    }

    private static GeneratedFeature Water(
        double level = 12,
        GeoPolygon? geometry = null,
        string partId = "water-source/reach-1#0",
        string datum = "EGM96",
        bool includeMetadata = true,
        double depthMeters = 8d,
        string? justification = null) => new(
        GeneratedFeatureKind.Water,
        geometry ?? new GeoPolygon(new GeoRing([
            Position(10, 10), Position(20, 10), Position(20, 20),
            Position(10, 20), Position(10, 10),
        ])),
        "water-source", partId, partId, -1,
        includeMetadata
            ? WaterAttributes(level, datum, depthMeters, justification)
            : new Dictionary<string, string>());

    private static Dictionary<string, string> WaterAttributes(double level, string datum, double depthMeters, string? justification)
    {
        var attributes = new Dictionary<string, string>
        {
            ["waterLevelMeters"] = level.ToString(CultureInfo.InvariantCulture),
            ["waterLevelDatum"] = datum,
            ["waterLevelUncertaintyMeters"] = "0.2",
            ["waterLevelMethod"] = "survey",
            ["waterLevelEvidence"] = "operator-evidence",
            ["waterDepthMeters"] = depthMeters.ToString(CultureInfo.InvariantCulture),
        };

        if (justification is not null)
        {
            attributes["waterDepthJustification"] = justification;
        }

        return attributes;
    }

    private static GeoPosition Position(double x, double y) => new(new Vector2d(x, y));

    private static GeoPolygon Square(double left, double bottom, double right, double top) =>
        new(Ring((left, bottom), (right, bottom), (right, top), (left, top), (left, bottom)));

    private static float ExpectedCarve(int x, int y, double left, double bottom, double right, double top, double original, double plane, double depth)
    {
        var px = x * 10d;
        var py = y * 10d;
        var inside = px >= left && px <= right && py >= bottom && py <= top;

        if (!inside)
        {
            return (float)original;
        }

        var distance = Math.Min(Math.Min(px - left, right - px), Math.Min(py - bottom, top - py));
        return (float)WaterTerrainCarver.TargetHeight(original, distance, plane, plane - depth, WaterTerrainCarver.TaperLengthGameUnits);
    }

    private static float StoredAt(MapInterchange model, int chunkX, int chunkY, int latticeX, int latticeY)
    {
        var chunk = model.Layout.Chunks.Single(candidate => candidate.Key.Cx == chunkX && candidate.Key.Cy == chunkY);
        var column = latticeX - (chunkX * ChunkLayout.IntervalsPerChunk) + 1;
        var row = latticeY - (chunkY * ChunkLayout.IntervalsPerChunk) + 1;

        return chunk.Heights.Samples[(row * ChunkLayout.StoredPointsPerChunkAxis) + column];
    }

    // Every stored copy (core and apron) of every lattice point must equal the expected height.
    private static void AssertChunkCopiesMatch(MapInterchange model, Func<int, int, float> expected)
    {
        var checkedCopies = 0;

        foreach (var chunk in model.Layout.Chunks)
        {
            for (var row = 0; row < ChunkLayout.StoredPointsPerChunkAxis; row++)
            {
                for (var column = 0; column < ChunkLayout.StoredPointsPerChunkAxis; column++)
                {
                    var x = (chunk.Key.Cx * ChunkLayout.IntervalsPerChunk) + column - 1;
                    var y = (chunk.Key.Cy * ChunkLayout.IntervalsPerChunk) + row - 1;

                    if (x < 0 || y < 0 || x > LatticeMax || y > LatticeMax)
                    {
                        continue;
                    }

                    Assert.Equal(expected(x, y), chunk.Heights.Samples[(row * ChunkLayout.StoredPointsPerChunkAxis) + column]);
                    checkedCopies++;
                }
            }
        }

        Assert.True(checkedCopies > 0);
    }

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
