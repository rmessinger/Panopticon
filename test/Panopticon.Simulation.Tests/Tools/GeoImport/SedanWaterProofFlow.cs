#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using NetTopologySuite.Geometries;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Preview;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using Panopticon.Tools.WorldBuilder.Core;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Coordinate = NetTopologySuite.Geometries.Coordinate;
using Geometry = NetTopologySuite.Geometries.Geometry;
using GeometryCollection = NetTopologySuite.Geometries.GeometryCollection;
using GeometryFactory = NetTopologySuite.Geometries.GeometryFactory;
using LinearRing = NetTopologySuite.Geometries.LinearRing;
using Polygon = NetTopologySuite.Geometries.Polygon;

namespace Panopticon.Tests.Tools.GeoImport;

internal static class SedanWaterProofFlow
{
    private const string V2Root = "/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v2";
    private const string KmlSha256 = "3567d2c137c6befc031d1d5cc660ecf22fe38f75befcc5da3a852fdbd27b88bd";
    private const string ReachFeaturesSha256 = "13858d8373329f8e24229e790a411bcabb977669e2eb35c1a26dfccc5ce85ec5";
    private const string BodyLevelsSha256 = "3b3cab4688f67f4818695070a661d875667b10c312a4573a0cccc335250da366";
    private const string ManifestWaterSha256 = "de0863bd73254e06bdd1456e001c3f9a5bb6f4789f5568d4284a078e0513c9de";
    private const string V2WaterReceiptSha256 = "8b87a83647bc1b16cec91d2641f6e4b68e30724831ddab7999766431bf7c2669";
    private const string IslandCleab = "SURF_EAU0000000026821990";
    private const string BasinCleab = "SURF_EAU0000002007232431";

    /// <summary>
    /// The one trigger exempt from the per-trigger coverage floor, and only when every uncovered pixel lies within one
    /// lattice spacing of its projected boundary. The pond polygon contains bank ground above the plane, and terrain
    /// outside the polygons is untouched by design, so the surface interpolated between a carved edge sample and its
    /// unmodified outside neighbour stays above the plane within about one lattice cell of the boundary.
    /// </summary>
    private const string PondFeatureId = "SURF_EAU0000000026821831/lower/1";
    private const string PondExceptionReason = "pond polygon contains bank ground above the plane; terrain outside the polygons is untouched by design, so the interpolated surface between a carved edge sample and its unmodified outside neighbour stays above the plane within about one lattice cell of the boundary";
    private const string IslandNorthFeature = "SURF_EAU0000000026821990/central/1";
    private const string IslandSouthFeature = "SURF_EAU0000000026821990/lower/1";
    private const double OffOriginMeters = 149.381;
    private const double MetersPerGameUnit = 0.3048;
    private const double IslandCutNorthing = 5507325;
    private const int LatticeIntervals = 128;
    private const int ChunkCells = 131;
    private const int LatticeSpacing = 10;
    private const double TerrainTolerance = 1e-6;
    private const double WorldTolerance = 1e-9;
    private const double AreaTolerance = 0.005;
    private const double CoverageFloorPercent = 90d;
    private const double PreRunShareCeilingPercent = 1d;
    private const double BlackFrameShareCeiling = 0.05;

    private static readonly string[] Reaches = ["south", "weir", "central", "lower", "north"];

    private static readonly int[] ReachCounts = [1, 2, 2, 2, 2];

    private static readonly Dictionary<string, double> PreviousCoveragePercent = new(StringComparer.Ordinal)
    {
        ["SURF_EAU0000000026821991/north/1"] = 100.0,
        ["SURF_EAU0000000026821831/lower/1"] = 50.8,
        ["SURF_EAU0000000026821990/south/1"] = 27.3,
        ["SURF_EAU0000000026821990/weir/1"] = 62.1,
        ["SURF_EAU0000000026821990/central/1"] = 95.7,
        ["SURF_EAU0000000026821990/lower/1"] = 57.3,
        ["SURF_EAU0000000026821990/north/1"] = 98.1,
        ["SURF_EAU0000000026821985/weir/1"] = 0.0,
        ["SURF_EAU0000000026821985/central/1"] = 0.0,
    };

    public static void Run()
    {
        var root = SedanWaterProofFactAttribute.ProofRoot;
        var run = Path.Combine(root, "run");
        Assert.False(Directory.Exists(run), $"Refusing to overwrite evidence: {run}");
        AssertPin(Path.Combine(root, "prepared", "sedan-proof-water.kml"), KmlSha256);
        AssertPin(Path.Combine(root, "reach-features.json"), ReachFeaturesSha256);
        AssertPin(Path.Combine(root, "body-levels.json"), BodyLevelsSha256);
        AssertPin(Path.Combine(root, "manifest-water.json"), ManifestWaterSha256);
        var v2ReceiptPath = Path.Combine(V2Root, "run", "candidate", "receipts", "water-proof-details.json");
        AssertPin(v2ReceiptPath, V2WaterReceiptSha256);
        Directory.CreateDirectory(run);
        var payloadPath = Path.Combine(run, "payload");
        RunCli(["import", "--manifest", Path.Combine(root, "manifest-water.json"), "--out", payloadPath]);

        var diagnostics = new Panopticon.Geospatial.GeoDiagnosticBag();
        using var payload = Panopticon.Geospatial.Payload.GeneratedMapPayloadReader.Open(payloadPath, diagnostics);
        Assert.NotNull(payload);
        Assert.False(diagnostics.HasErrors, string.Join(Environment.NewLine, diagnostics.Items.Select(item => item.Message)));
        var grid = payload!.Metadata.Grid;
        var transform = grid.Transform;
        var originEast = transform.OriginEastingNorthing.X;
        var originNorth = transform.OriginEastingNorthing.Y;
        var metersPerGameUnit = transform.MetersPerGameUnit;
        var verticalExaggeration = transform.VerticalExaggeration;
        Assert.Equal(MetersPerGameUnit, metersPerGameUnit, 1e-12);
        Assert.Equal(1d, verticalExaggeration, 1e-12);
        Assert.Equal(OffOriginMeters, transform.VerticalOriginMeters, 1e-9);
        Assert.Equal(3, grid.ChunksX);
        Assert.Equal(3, grid.ChunksY);

        var sourceWater = payload.Metadata.Features.Where(feature => feature.SourceId == "sedan-proof-water").ToArray();
        Assert.Equal(9, sourceWater.Length);
        Assert.All(sourceWater, feature => Assert.Equal(Panopticon.Geospatial.Features.GeneratedFeatureKind.Water, feature.Kind));
        Assert.DoesNotContain(sourceWater, feature => feature.Kind == Panopticon.Geospatial.Features.GeneratedFeatureKind.Annotation);
        const string retenueCleabs = "SURF_EAU0000002007232431";
        Assert.DoesNotContain(sourceWater, feature => feature.FeatureId.Contains(retenueCleabs, StringComparison.Ordinal));
        Assert.DoesNotContain(payload.Metadata.Features, feature => feature.FeatureId.Contains(retenueCleabs, StringComparison.Ordinal));
        var featureCounts = sourceWater.GroupBy(feature => ReachOf(feature.FeatureId))
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        for (var index = 0; index < Reaches.Length; index++)
        {
            Assert.Equal(ReachCounts[index], featureCounts[Reaches[index]]);
        }

        using var bodyLevels = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "body-levels.json")));
        var parts = bodyLevels.RootElement.GetProperty("parts").EnumerateArray()
            .ToDictionary(part => part.GetProperty("featureId").GetString()!, StringComparer.Ordinal);
        Assert.Equal(9, parts.Count);
        var shiftUnits = bodyLevels.RootElement.GetProperty("expectedShift").GetProperty("shiftGameUnits").GetInt32();
        Assert.Equal(10, shiftUnits);
        Assert.All(sourceWater, feature =>
        {
            var part = parts[feature.FeatureId];
            Assert.Equal(part.GetProperty("levelMeters").GetDouble(), double.Parse(feature.Attributes["waterLevelMeters"], CultureInfo.InvariantCulture), 1e-9);
            Assert.Equal(part.GetProperty("depthMeters").GetDouble(), DepthMetersOf(feature), 1e-9);
            Assert.Equal(part.GetProperty("method").GetString(), feature.Attributes["waterLevelMethod"]);
            Assert.Equal("NGF-IGN69", feature.Attributes["waterLevelDatum"]);
        });

        var candidate = Path.Combine(run, "candidate");
        var frames = Path.Combine(candidate, "frames");
        var receipts = Path.Combine(candidate, "receipts");
        Directory.CreateDirectory(frames);
        Directory.CreateDirectory(receipts);
        var payloadKinds = sourceWater.GroupBy(feature => feature.Kind.ToString()).ToDictionary(group => group.Key, group => group.Count());
        WriteJson(Path.Combine(receipts, "payload-features.json"), new
        {
            source = "sedan-proof-water",
            kindCounts = payloadKinds,
            featureCountsByReach = featureCounts,
            featureIds = sourceWater.Select(feature => feature.FeatureId).Order(StringComparer.Ordinal).ToArray(),
        });

        var playable = ToPolygon(grid.PlayableArea, (x, y) => new Coordinate((x - originEast) / metersPerGameUnit, (y - originNorth) / metersPerGameUnit));
        var bodyPieces = sourceWater.OrderBy(feature => feature.FeatureId, StringComparer.Ordinal)
            .Select(feature => (Feature: feature, Piece: PieceOf(feature, playable)))
            .ToArray();

        var off = Path.Combine(run, "off");
        var on = Path.Combine(run, "on");
        Package(payloadPath, off, root, false);
        Package(payloadPath, on, root, true);
        var offFiles = Files(off);
        var onFiles = Files(on);
        var delta = offFiles.Keys.Union(onFiles.Keys).Where(name =>
            !offFiles.TryGetValue(name, out var before) || !onFiles.TryGetValue(name, out var after) || !before.SequenceEqual(after))
            .Order(StringComparer.Ordinal).ToArray();
        var unexpectedDelta = delta.Where(name => !IsWaterDeltaMember(name)).ToArray();
        Assert.True(unexpectedDelta.Length == 0, $"Unexpected OFF/ON package members differ: {string.Join(", ", unexpectedDelta)}");
        Assert.Contains("manifest.json", delta);
        Assert.Contains("retained/PolygonTriggers.bin", delta);
        AssertPackageCategoriesIdentical(offFiles, onFiles);
        Assert.DoesNotContain(offFiles.Keys.Concat(onFiles.Keys), name => name.Contains("grade", StringComparison.OrdinalIgnoreCase));
        var heightMembersChanged = delta.Count(IsHeightMember);
        WriteJson(Path.Combine(receipts, "package-members.json"), new
        {
            allowedDeltaRule = "manifest.json, retained/PolygonTriggers.bin, layers/heights_*.bin, buildings/buildings.json, buildings/chunk-*.bin; every other member byte-identical",
            delta,
            heightMembersChanged,
            offSha256 = HashFiles(offFiles),
            onSha256 = HashFiles(onFiles),
            offMembers = offFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)),
            onMembers = onFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)),
        });

        using var v2Receipt = JsonDocument.Parse(File.ReadAllBytes(v2ReceiptPath));
        var v2OffHashes = v2Receipt.RootElement.GetProperty("packages").GetProperty("memberHashes").GetProperty("off")
            .EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.GetString()!, StringComparer.Ordinal);
        Assert.Equal(51, v2OffHashes.Count);
        var basePackage = Path.Combine(run, "base-no-water");
        Package(Path.Combine(V2Root, "run", "payload"), basePackage, root, false);
        var baseFiles = Files(basePackage);
        var baseHashes = baseFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value), StringComparer.Ordinal);
        var baseMismatches = v2OffHashes.Keys.Union(baseHashes.Keys, StringComparer.Ordinal)
            .Where(name => !v2OffHashes.TryGetValue(name, out var expectedHash) || !baseHashes.TryGetValue(name, out var actualHash) || expectedHash != actualHash)
            .Order(StringComparer.Ordinal).ToArray();
        WriteJson(Path.Combine(receipts, "base-identity.json"), new
        {
            source = "V2 run/candidate/receipts/water-proof-details.json packages.memberHashes.off",
            v2MemberCount = v2OffHashes.Count,
            baseMemberCount = baseHashes.Count,
            mismatches = baseMismatches,
            baseSha256 = HashFiles(baseFiles),
            identical = baseMismatches.Length == 0,
        });
        Assert.True(baseMismatches.Length == 0, $"Base package differs from the V2 OFF members: {string.Join(", ", baseMismatches)}");

        var offOrigin = ReadVerticalOriginMeters(off);
        var onOrigin = ReadVerticalOriginMeters(on);
        Assert.Equal(OffOriginMeters, offOrigin, 1e-9);
        Assert.Equal(offOrigin - (shiftUnits * metersPerGameUnit / verticalExaggeration), onOrigin, 1e-9);
        var measuredShift = (int)Math.Round((offOrigin - onOrigin) / metersPerGameUnit, MidpointRounding.ToEven);
        Assert.Equal(shiftUnits, measuredShift);

        var offInterchange = new PackageReader(off).Read();
        var onInterchange = new PackageReader(on).Read();
        var offNative = Panopticon.Data.Map.MapFile.FromInterchange(offInterchange);
        var onNative = Panopticon.Data.Map.MapFile.FromInterchange(onInterchange);
        Assert.Equal((ushort)4, onNative.PolygonTriggers!.Version);
        var offTriggers = offNative.PolygonTriggers?.Triggers ?? [];
        Assert.DoesNotContain(offTriggers, trigger => trigger.IsWater);
        var triggers = onNative.PolygonTriggers!.Triggers;
        Assert.Equal(9, triggers.Count);
        Assert.All(triggers, trigger =>
        {
            Assert.True(trigger.IsWater);
            Assert.False(trigger.IsRiver);
        });
        Assert.Equal(9, triggers.Select(trigger => trigger.TriggerId).Distinct().Count());
        Assert.Equal(9, triggers.Select(trigger => trigger.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(triggers, trigger => trigger.Name.Contains(retenueCleabs, StringComparison.Ordinal));
        for (var index = 0; index < Reaches.Length; index++)
        {
            Assert.Equal(ReachCounts[index], triggers.Count(trigger => ReachOf(trigger.Name) == Reaches[index]));
        }

        var bodies = bodyPieces.Select(entry =>
        {
            var key = "_" + entry.Feature.FeatureId.Replace('/', '_') + "_";
            var trigger = triggers.Single(item => item.Name.Contains(key, StringComparison.Ordinal));
            return (Feature: entry.Feature, Part: parts[entry.Feature.FeatureId], Trigger: trigger, Z: NativeZ(trigger), Piece: entry.Piece);
        }).ToArray();
        foreach (var body in bodies)
        {
            var levelMeters = body.Part.GetProperty("levelMeters").GetDouble();
            var previous = body.Part.GetProperty("previous");
            var expectedZ = (int)Math.Round((levelMeters - onOrigin) / metersPerGameUnit, MidpointRounding.ToEven);
            Assert.Equal(expectedZ, body.Z);
            Assert.Equal(previous.GetProperty("nativeZ").GetInt32() + shiftUnits, body.Z);
            Assert.Equal(previous.GetProperty("storedMeters").GetDouble(), onOrigin + (body.Z * metersPerGameUnit), 1e-9);
        }

        WriteJson(Path.Combine(receipts, "native-triggers.json"), new
        {
            version = onNative.PolygonTriggers.Version,
            count = triggers.Count,
            triggers = triggers.Select(trigger => new { trigger.Name, trigger.TriggerId, trigger.IsWater, trigger.IsRiver, z = new[] { NativeZ(trigger) } }),
        });

        var width = grid.ChunksX * LatticeIntervals + 1;
        var height = grid.ChunksY * LatticeIntervals + 1;
        var terrainFailures = new List<string>();
        var rawPath = Path.Combine(root, "raw", "water-surfaces.json");
        var terrainPieces = bodies.Select(body => (FeatureId: body.Feature.FeatureId, Piece: body.Piece, Plane: body.Z,
            DepthUnits: DepthMetersOf(body.Feature) * verticalExaggeration / metersPerGameUnit)).ToArray();
        var hole = RingPolygon(ReadSourceRing(rawPath, IslandCleab, 1), originEast, originNorth, metersPerGameUnit);
        var basin = RingPolygon(ReadSourceRing(rawPath, BasinCleab, 0), originEast, originNorth, metersPerGameUnit);
        var offLattice = ReadLattice(off, grid.ChunksX, grid.ChunksY);
        var onLattice = ReadLattice(on, grid.ChunksX, grid.ChunksY);
        var (terrainReceipt, carved, terrainStats) = AnalyzeTerrain(offLattice, onLattice, width, height, shiftUnits, offOrigin, onOrigin,
            terrainPieces, hole, basin, terrainFailures);
        var chunkChecks = CheckHeightChunks(off, on, carved, width, height, grid.ChunksX, grid.ChunksY, shiftUnits, terrainFailures);
        var buildingShift = CheckBuildingShift(off, on, shiftUnits, terrainFailures);
        var preRunChecks = bodies.Select(body =>
        {
            var stats = terrainStats[body.Feature.FeatureId];
            var share = stats.Covered == 0 ? 0d : stats.AtOrAbove * 100d / stats.Covered;
            if (share > PreRunShareCeilingPercent)
            {
                terrainFailures.Add($"Pre-run terrain check: {share:F3}% of covered samples of {body.Feature.FeatureId} are at or above the plane (limit {PreRunShareCeilingPercent}%).");
            }

            return new { featureId = body.Feature.FeatureId, nativeZ = body.Z, coveredSamples = stats.Covered, atOrAboveSamples = stats.AtOrAbove, atOrAboveSharePercent = share };
        }).ToArray();
        WriteJson(Path.Combine(receipts, "terrain-proof.json"), new
        {
            terrain = terrainReceipt,
            heightChunks = chunkChecks,
            buildings = buildingShift,
            preRunAtOrAbove = preRunChecks,
            failures = terrainFailures,
        });

        var h6Failures = new List<string>();
        var h6HeightChanges = new Dictionary<string, object>(StringComparer.Ordinal);
        var h6 = ExerciseEditorRetention(on, Path.Combine(run, "h6"), h6Failures, h6HeightChanges);
        WriteJson(Path.Combine(receipts, "h6-retention.json"), new { h6, h6Failures, heightApronChanges = h6HeightChanges });

        var originalOn = Path.Combine(run, "h6", "original-on");
        var shiftPath = Path.Combine(run, "shift");
        var shiftSource = new PackageReader(originalOn).Read();
        // The ON read carries the triggers twice: as the typed field and as the opaque retained section. Both must go,
        // or the retained copy is written back and the SHIFT frame renders water.
        var shiftRetained = shiftSource.RetainedSections
            .Where(section => section.SectionName != Panopticon.Data.Map.PolygonTriggers.AssetName)
            .ToArray();
        var shiftInterchange = shiftSource with { RetainedSections = shiftRetained, PolygonTriggers = null };
        var shiftWrite = LegacyMapPackageImporter.Write(shiftInterchange, shiftPath);
        Assert.True(shiftWrite.Success, string.Join(Environment.NewLine, shiftWrite.Diagnostics.Select(item => item.ToString())));
        Assert.False(File.Exists(Path.Combine(shiftPath, "retained", "PolygonTriggers.bin")), "SHIFT package still contains retained/PolygonTriggers.bin.");
        var shiftFiles = Files(shiftPath);
        var originalOnFiles = Files(originalOn);
        var shiftHeights = shiftFiles.Keys.Where(IsHeightMember).Order(StringComparer.Ordinal).ToArray();
        var onHeightMembers = originalOnFiles.Keys.Where(IsHeightMember).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(onHeightMembers, shiftHeights);
        var shiftHeightMismatches = shiftHeights.Where(name => !shiftFiles[name].SequenceEqual(originalOnFiles[name])).ToArray();
        Assert.Empty(shiftHeightMismatches);
        var shiftOrigin = ReadVerticalOriginMeters(shiftPath);
        Assert.Equal(onOrigin, shiftOrigin, 1e-9);
        var shiftReceipt = new
        {
            writeSucceeded = shiftWrite.Success,
            memberCount = shiftFiles.Count,
            heightMembers = shiftHeights.Length,
            heightsByteIdenticalToOn = shiftHeightMismatches.Length == 0,
            originMeters = shiftOrigin,
            hasPolygonTriggers = shiftFiles.ContainsKey("retained/PolygonTriggers.bin"),
        };

        var pixelFailures = new List<string>();
        var (render, onCamera, offItems, onItems) = Render(off, shiftPath, originalOn, frames, receipts, run, originEast, originNorth, metersPerGameUnit, shiftUnits, pixelFailures);
        var targets = bodies.Select(body => (body.Feature.FeatureId, Outline: Assert.IsType<GeoPolygon>(body.Feature.Geometry), body.Piece, body.Z)).ToArray();
        var pixels = VerifyPixels(frames, targets, playable, onCamera, receipts, rawPath, originEast, originNorth, metersPerGameUnit, pixelFailures, out var perTrigger);

        var triggerRows = bodies.Select(body =>
        {
            var previous = body.Part.GetProperty("previous");
            var depthMeters = DepthMetersOf(body.Feature);
            var depthUnits = depthMeters * verticalExaggeration / metersPerGameUnit;
            var depthAfterQuantization = body.Z - WaterTerrainCarver.QuantizeToResidentGrid(body.Z - depthUnits);
            var storedMeters = onOrigin + (body.Z * metersPerGameUnit / verticalExaggeration);
            var previousStored = previous.GetProperty("storedMeters").GetDouble();
            var stats = terrainStats[body.Feature.FeatureId];
            var (projected, changed, coverageGate) = perTrigger[body.Feature.FeatureId];
            var basis = body.Part.GetProperty("basis").GetString()!;
            return new
            {
                featureId = body.Feature.FeatureId,
                reach = ReachOf(body.Feature.FeatureId),
                basis,
                levelMeters = body.Part.GetProperty("levelMeters").GetDouble(),
                previousNativeZ = previous.GetProperty("nativeZ").GetInt32(),
                nativeZ = body.Z,
                previousStoredMeters = previousStored,
                storedMeters,
                planeDeltaMeters = storedMeters - previousStored,
                depthMeters,
                depthAfterQuantizationGameUnits = depthAfterQuantization,
                depthAfterQuantizationMeters = depthAfterQuantization * metersPerGameUnit,
                realisedDepthMinGameUnits = Finite(stats.MinDepthGameUnits),
                realisedDepthMedianGameUnits = Finite(stats.MedianDepthGameUnits),
                realisedDepthMinMeters = Finite(stats.MinDepthGameUnits * metersPerGameUnit),
                realisedDepthMedianMeters = Finite(stats.MedianDepthGameUnits * metersPerGameUnit),
                carvedSamples = stats.Carved,
                atOrAboveSharePreRun = stats.Covered == 0 ? 0d : stats.AtOrAbove * 100d / stats.Covered,
                projectedPixels = projected,
                changedPixels = changed,
                coveragePercent = projected == 0 ? 0d : changed * 100d / projected,
                previousCoveragePercent = PreviousCoveragePercent[body.Feature.FeatureId],
                coverageGate,
                justification = "plane kept at the measured level (basis: " + basis + "); terrain carved to plane minus depth with a two-cell bank taper",
            };
        }).ToArray();

        var packageHashes = new { off = HashFiles(offFiles), on = HashFiles(onFiles) };
        var receipt = new SedanWaterProofReceipt(
            root,
            run,
            HashFiles(offFiles),
            HashFiles(onFiles),
            delta,
            triggers.Count,
            offItems,
            onItems,
            SedanWaterProofReceipt.DefaultCaveat);
        receipt.Write(Path.Combine(receipts, "candidate-receipt.json"));
        WriteJson(Path.Combine(receipts, "water-proof-details.json"), new
        {
            payload = new { featureCounts = payloadKinds, sourceCount = sourceWater.Length },
            baseIdentity = new { identical = true, memberCount = baseHashes.Count },
            origins = new { offMeters = offOrigin, onMeters = onOrigin, shiftGameUnits = measuredShift },
            packages = new { hashes = packageHashes, memberDelta = delta, heightMembersChanged, memberHashes = new { off = offFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)), on = onFiles.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value)) } },
            native = new
            {
                triggerCount = triggers.Count,
                triggers = triggers.Select(trigger => new { trigger.Name, trigger.TriggerId, trigger.IsWater, trigger.IsRiver, z = new[] { NativeZ(trigger) } }),
                noRetenueTrigger = true,
                terrainCarvedOnlyUnderWaterSource = true,
            },
            terrain = terrainReceipt,
            heightChunks = chunkChecks,
            shift = shiftReceipt,
            triggers = triggerRows,
            pixels,
            h6,
            render,
            h6Failures,
            pixelFailures,
            terrainFailures,
            h6HeightChanges,
            caveats = receipt.Caveat,
        });
        Assert.True(h6Failures.Count == 0 && pixelFailures.Count == 0 && terrainFailures.Count == 0,
            $"Proof assertion failures:{Environment.NewLine}{string.Join(Environment.NewLine, h6Failures.Concat(pixelFailures).Concat(terrainFailures))}");
    }

    private static void AssertPin(string path, string expected) =>
        Assert.Equal(expected, Sha256(File.ReadAllBytes(path)));

    private static string ReachOf(string featureId)
    {
        foreach (var reach in Reaches)
        {
            if (featureId.Contains($"/{reach}/", StringComparison.Ordinal)
                || featureId.Contains($"_{reach}_", StringComparison.Ordinal))
            {
                return reach;
            }
        }

        throw new InvalidOperationException($"Unknown water reach feature ID: {featureId}");
    }

    private static string CleabOf(string featureId) => featureId.Split('/')[0];

    private static double DepthMetersOf(GeneratedFeature feature) =>
        double.Parse(feature.Attributes["waterDepthMeters"], CultureInfo.InvariantCulture);

    private static int NativeZ(Panopticon.Logic.Map.PolygonTrigger trigger)
    {
        // Runtime trigger points are meters; the proof compares native game units.
        var zs = trigger.Points.Select(point => (int)Math.Round(UnitConversionPolicy.UnscaleLength(point.Z))).Distinct().ToArray();
        Assert.Single(zs);
        return zs[0];
    }

    private static double? Finite(double value) => double.IsFinite(value) ? value : null;

    private static bool IsHeightMember(string name) =>
        name.StartsWith("layers/heights_", StringComparison.Ordinal) && name.EndsWith(".bin", StringComparison.Ordinal);

    private static bool IsWaterDeltaMember(string name) =>
        name is "manifest.json" or "retained/PolygonTriggers.bin" || IsHeightMember(name) || IsBuildingMember(name);

    // Building bases and eaves are stored in game units, so the origin shift moves them with the terrain.
    private static bool IsBuildingMember(string name) =>
        name == "buildings/buildings.json" || (name.StartsWith("buildings/chunk-", StringComparison.Ordinal) && name.EndsWith(".bin", StringComparison.Ordinal));

    private static double ReadVerticalOriginMeters(string package)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "manifest.json")));
        return manifest.RootElement.GetProperty("layout").GetProperty("geospatialTransform")
            .GetProperty("verticalOrigin").GetProperty("value").GetDouble();
    }

    private static Polygon ToPolygon(GeoPolygon polygon, Func<double, double, Coordinate> convert)
    {
        var factory = new GeometryFactory();
        var shell = factory.CreateLinearRing(polygon.OuterRing.Positions.Select(position => convert(position.Coordinate.X, position.Coordinate.Y)).ToArray());
        var holes = polygon.InnerRings.Select(ring => factory.CreateLinearRing(ring.Positions.Select(position => convert(position.Coordinate.X, position.Coordinate.Y)).ToArray())).ToArray();
        return factory.CreatePolygon(shell, holes);
    }

    private static Polygon RingPolygon(IReadOnlyList<Vector2d> ring, double originEast, double originNorth, double metersPerGameUnit)
    {
        var factory = new GeometryFactory();
        var shell = factory.CreateLinearRing(ring
            .Select(point => new Coordinate((point.X - originEast) / metersPerGameUnit, (point.Y - originNorth) / metersPerGameUnit))
            .ToArray());
        return factory.CreatePolygon(shell, Array.Empty<LinearRing>());
    }

    // Mirrors GeneratedWaterAreaBuilder.TryPlan: the feature polygon is already in game units, then clipped to the playable area.
    private static Polygon PieceOf(GeneratedFeature feature, Polygon playable)
    {
        var source = ToPolygon(Assert.IsType<GeoPolygon>(feature.Geometry), (x, y) => new Coordinate(x, y));
        source.Normalize();
        var pieces = Polygons(source.Intersection(playable)).ToArray();
        Assert.Single(pieces);
        pieces[0].Normalize();
        return pieces[0];
    }

    private static IEnumerable<Polygon> Polygons(Geometry geometry)
    {
        if (geometry is Polygon polygon)
        {
            yield return polygon;
        }
        else if (geometry is GeometryCollection collection)
        {
            for (var index = 0; index < collection.NumGeometries; index++)
            {
                foreach (var part in Polygons(collection.GetGeometryN(index)))
                {
                    yield return part;
                }
            }
        }
    }

    private static void AssertPackageCategoriesIdentical(SortedDictionary<string, byte[]> off, SortedDictionary<string, byte[]> on)
    {
        foreach (var (category, predicate) in new (string Name, Func<string, bool> Matches)[]
        {
            ("material", name => name.StartsWith("layers/materials_", StringComparison.Ordinal)),
            ("mask", name => name.StartsWith("layers/masks_", StringComparison.Ordinal)),
            ("imagery", name => name.StartsWith("layers/imagery_", StringComparison.Ordinal)),
            ("vector", name => name.StartsWith("vectors/", StringComparison.Ordinal)),
            ("road", name => name == "vectors/vector-features.json"),
        })
        {
            var members = off.Keys.Union(on.Keys).Where(predicate).ToArray();
            Assert.NotEmpty(members);
            foreach (var name in members)
            {
                Assert.True(off.TryGetValue(name, out var a) && on.TryGetValue(name, out var b) && a.SequenceEqual(b), $"Changed {category} member {name}");
            }
        }
    }

    private static void Package(string payload, string output, string root, bool water)
    {
        var args = new List<string> { "package", "--payload", payload, "--textures", Path.Combine(root, "textures-water.json"), "--out", output, "--name", "sedan-water" };
        if (water)
        {
            args.AddRange(["--water-source", "sedan-proof-water"]);
        }

        RunCli(args.ToArray());
    }

    private static void RunCli(string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var result = GeoImportCli.Run(args, output, error, CancellationToken.None);
        if (result != 0 && args[0] == "package")
        {
            var outputIndex = Array.IndexOf(args, "--out");
            if (outputIndex >= 0 && outputIndex + 1 < args.Length)
            {
                var runRoot = Directory.GetParent(Path.GetFullPath(args[outputIndex + 1]))!.FullName;
                var failureDirectory = Path.Combine(runRoot, "candidate", "receipts");
                Directory.CreateDirectory(failureDirectory);
                WriteJson(Path.Combine(failureDirectory, "package-cli-failure.json"), new
                {
                    arguments = args,
                    exitCode = result,
                    standardError = error.ToString(),
                    standardOutput = output.ToString(),
                });
            }
        }

        Assert.True(result == 0, $"GeoImport {args[0]} failed: {error}\n{output}");
    }

    // Lattice sample (x, y) lives in the core of chunk (x / 128, y / 128), clamped to the last chunk; file axes are [y][x].
    private static float[] ReadLattice(string package, int chunksX, int chunksY)
    {
        var width = (chunksX * LatticeIntervals) + 1;
        var height = (chunksY * LatticeIntervals) + 1;
        var chunks = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var lattice = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            var cy = Math.Min(y / LatticeIntervals, chunksY - 1);
            var row = y - (cy * LatticeIntervals) + 1;
            for (var x = 0; x < width; x++)
            {
                var cx = Math.Min(x / LatticeIntervals, chunksX - 1);
                var col = x - (cx * LatticeIntervals) + 1;
                var member = $"layers/heights_{cx}_{cy}.bin";
                if (!chunks.TryGetValue(member, out var bytes))
                {
                    bytes = File.ReadAllBytes(Path.Combine(package, member));
                    chunks[member] = bytes;
                }

                lattice[(y * width) + x] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(((row * ChunkCells) + col) * sizeof(float)));
            }
        }

        return lattice;
    }

    private static (object Receipt, bool[] Carved, Dictionary<string, (int Covered, int Carved, int FullDepth, double MinDepthGameUnits, double MedianDepthGameUnits, int AtOrAbove)> Stats) AnalyzeTerrain(
        float[] offHeights,
        float[] onHeights,
        int width,
        int height,
        int shiftUnits,
        double offOrigin,
        double onOrigin,
        IReadOnlyList<(string FeatureId, Polygon Piece, int Plane, double DepthUnits)> pieces,
        Polygon hole,
        Polygon basin,
        List<string> failures)
    {
        var factory = new GeometryFactory();
        var count = width * height;
        var uncarved = new float[count];
        for (var index = 0; index < count; index++)
        {
            uncarved[index] = (float)(offHeights[index] + (double)shiftUnits);
        }

        var coverCount = new int[count];
        var minTarget = new double[count];
        Array.Fill(minTarget, double.PositiveInfinity);
        var stats = new Dictionary<string, (int Covered, int Carved, int FullDepth, double MinDepthGameUnits, double MedianDepthGameUnits, int AtOrAbove)>(StringComparer.Ordinal);

        // Mirrors WaterTerrainCarver.Plan: covered lattice samples inside each piece, original = uncarved shifted terrain.
        foreach (var piece in pieces)
        {
            var envelope = piece.Piece.EnvelopeInternal;
            var minX = Math.Max(0, (int)Math.Floor(envelope.MinX / LatticeSpacing));
            var maxX = Math.Min(width - 1, (int)Math.Ceiling(envelope.MaxX / LatticeSpacing));
            var minY = Math.Max(0, (int)Math.Floor(envelope.MinY / LatticeSpacing));
            var maxY = Math.Min(height - 1, (int)Math.Ceiling(envelope.MaxY / LatticeSpacing));
            var bed = piece.Plane - piece.DepthUnits;
            var boundary = piece.Piece.Boundary;
            var covered = 0;
            var carvedCount = 0;
            var fullDepth = 0;
            var atOrAbove = 0;
            var realised = new List<double>();
            for (var y = minY; y <= maxY; y++)
            {
                for (var x = minX; x <= maxX; x++)
                {
                    var point = factory.CreatePoint(new Coordinate(x * LatticeSpacing, y * LatticeSpacing));
                    if (!piece.Piece.Covers(point))
                    {
                        continue;
                    }

                    var index = (y * width) + x;
                    var distance = boundary.Distance(point);
                    var target = WaterTerrainCarver.TargetHeight((double)uncarved[index], distance, piece.Plane, bed, WaterTerrainCarver.TaperLengthGameUnits);
                    covered++;
                    coverCount[index]++;
                    minTarget[index] = Math.Min(minTarget[index], target);
                    if (onHeights[index] >= piece.Plane)
                    {
                        atOrAbove++;
                    }

                    if (onHeights[index] != uncarved[index])
                    {
                        carvedCount++;
                        realised.Add(piece.Plane - onHeights[index]);
                        if (distance >= WaterTerrainCarver.TaperLengthGameUnits)
                        {
                            fullDepth++;
                        }
                    }
                }
            }

            realised.Sort();
            stats[piece.FeatureId] = (covered, carvedCount, fullDepth,
                realised.Count == 0 ? double.NaN : realised[0], Median(realised), atOrAbove);
            if (covered == 0)
            {
                failures.Add($"Water piece {piece.FeatureId} covers no lattice samples.");
            }
        }

        var carved = new bool[count];
        var uncoveredChanged = 0;
        var carvedUncovered = 0;
        var holeSamples = 0;
        var holeChanged = 0;
        var basinSamples = 0;
        var basinChanged = 0;
        var coveredSamples = 0;
        var carvedSamples = 0;
        var exactMismatches = 0;
        var maxDifference = 0d;
        var maxWorldDelta = 0d;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width) + x;
                carved[index] = onHeights[index] != uncarved[index];
                var worldDelta = Math.Abs(((onHeights[index] * MetersPerGameUnit) + onOrigin) - ((offHeights[index] * MetersPerGameUnit) + offOrigin));
                if (!carved[index])
                {
                    maxWorldDelta = Math.Max(maxWorldDelta, worldDelta);
                }

                var point = factory.CreatePoint(new Coordinate(x * LatticeSpacing, y * LatticeSpacing));
                if (hole.Contains(point))
                {
                    holeSamples++;
                    if (carved[index])
                    {
                        holeChanged++;
                    }
                }

                if (basin.Contains(point))
                {
                    basinSamples++;
                    if (carved[index])
                    {
                        basinChanged++;
                    }
                }

                if (coverCount[index] == 0)
                {
                    if (carved[index])
                    {
                        carvedUncovered++;
                        uncoveredChanged++;
                    }

                    continue;
                }

                coveredSamples++;
                if (carved[index])
                {
                    carvedSamples++;
                }

                var expected = (float)minTarget[index];
                if (onHeights[index] != expected)
                {
                    exactMismatches++;
                }

                maxDifference = Math.Max(maxDifference, Math.Abs((double)onHeights[index] - expected));
            }
        }

        if (uncoveredChanged != 0)
        {
            failures.Add($"Gate A: {uncoveredChanged} uncovered lattice samples differ from off + shift.");
        }

        if (maxWorldDelta >= WorldTolerance)
        {
            failures.Add($"Gate A: uncarved world height drifted by {maxWorldDelta} m.");
        }

        if (carvedUncovered != 0)
        {
            failures.Add($"Gate B: {carvedUncovered} carved lattice samples are not covered by any piece.");
        }

        if (holeChanged + basinChanged != 0)
        {
            failures.Add($"Gate C: island hole changed {holeChanged} samples and excluded basin changed {basinChanged} samples.");
        }

        if (maxDifference > TerrainTolerance)
        {
            failures.Add($"Gate D: carved heights differ from the carver rule by up to {maxDifference} game units.");
        }

        if (carvedSamples == 0)
        {
            failures.Add("No lattice sample was carved under the water opt-in.");
        }

        var receipt = new
        {
            latticeSamples = count,
            coveredSamples,
            carvedSamples,
            gateA = new { uncoveredSamplesChanged = uncoveredChanged, maxWorldDeltaNonCarvedMeters = maxWorldDelta, requirement = "uncovered samples equal off + shift; non-carved world delta below 1e-9 m" },
            gateB = new { carvedUncoveredSamples = carvedUncovered },
            gateC = new { holeSamples, holeChangedSamples = holeChanged, basinSamples, basinChangedSamples = basinChanged },
            gateD = new
            {
                exactMismatches,
                maxAbsDifferenceGameUnits = maxDifference,
                tolerance = exactMismatches == 0 ? "exact" : "1e-6 (all mismatches within tolerance)",
            },
            pieces = pieces.Select(piece =>
            {
                var entry = stats[piece.FeatureId];
                return new
                {
                    featureId = piece.FeatureId,
                    coveredSamples = entry.Covered,
                    carvedSamples = entry.Carved,
                    fullDepthSamples = entry.FullDepth,
                    realisedDepthMinGameUnits = Finite(entry.MinDepthGameUnits),
                    realisedDepthMedianGameUnits = Finite(entry.MedianDepthGameUnits),
                    realisedDepthMinMeters = Finite(entry.MinDepthGameUnits * MetersPerGameUnit),
                    realisedDepthMedianMeters = Finite(entry.MedianDepthGameUnits * MetersPerGameUnit),
                };
            }).ToArray(),
        };
        return (receipt, carved, stats);
    }

    // The converter shifts every stored sample, so chunk bytes differ between OFF and ON. The check requires every
    // non-carved cell to equal off + shift exactly.
    private static object[] CheckHeightChunks(
        string offPackage,
        string onPackage,
        bool[] carved,
        int width,
        int height,
        int chunksX,
        int chunksY,
        int shiftUnits,
        List<string> failures)
    {
        var rows = new List<object>();
        for (var cy = 0; cy < chunksY; cy++)
        {
            for (var cx = 0; cx < chunksX; cx++)
            {
                var member = $"layers/heights_{cx}_{cy}.bin";
                var offBytes = File.ReadAllBytes(Path.Combine(offPackage, member));
                var onBytes = File.ReadAllBytes(Path.Combine(onPackage, member));
                var carvedCells = 0;
                var mismatched = 0;
                for (var row = 0; row < ChunkCells; row++)
                {
                    for (var col = 0; col < ChunkCells; col++)
                    {
                        var x = (cx * LatticeIntervals) + col - 1;
                        var y = (cy * LatticeIntervals) + row - 1;
                        var inside = x >= 0 && y >= 0 && x < width && y < height;
                        var offset = ((row * ChunkCells) + col) * sizeof(float);
                        if (inside && carved[(y * width) + x])
                        {
                            carvedCells++;
                            continue;
                        }

                        var offValue = BinaryPrimitives.ReadSingleLittleEndian(offBytes.AsSpan(offset));
                        var onValue = BinaryPrimitives.ReadSingleLittleEndian(onBytes.AsSpan(offset));
                        if (onValue != (float)((double)offValue + shiftUnits))
                        {
                            mismatched++;
                        }
                    }
                }

                if (mismatched != 0)
                {
                    failures.Add($"Height chunk {member} has {mismatched} non-carved cells that differ from off + shift.");
                }

                rows.Add(new
                {
                    member,
                    carvedCells,
                    nonCarvedCellsNotShifted = mismatched,
                });
            }
        }

        return rows.ToArray();
    }

    private static List<(string FeatureId, double SupportMinZ, double SupportMaxZ, double BaseZ, double EaveZ)> ReadBuildings(string package)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "buildings", "buildings.json")));
        return document.RootElement.GetProperty("buildings").EnumerateArray()
            .Select(building => (
                FeatureId: building.GetProperty("featureId").GetString()!,
                SupportMinZ: building.GetProperty("supportMinZ").GetDouble(),
                SupportMaxZ: building.GetProperty("supportMaxZ").GetDouble(),
                BaseZ: building.GetProperty("baseZ").GetDouble(),
                EaveZ: building.GetProperty("eaveZ").GetDouble()))
            .ToList();
    }

    // Eave and support top move by exactly the shift. Base and support bottom move by at most the shift: the
    // below-ground skirt bottom follows a carved bank sample, so its delta can be smaller than S.
    private static object CheckBuildingShift(string offPackage, string onPackage, int shiftUnits, List<string> failures)
    {
        const double tolerance = 1e-6;
        var off = ReadBuildings(offPackage);
        var on = ReadBuildings(onPackage);
        if (off.Count != on.Count || !off.Select(building => building.FeatureId).SequenceEqual(on.Select(building => building.FeatureId), StringComparer.Ordinal))
        {
            failures.Add($"Building lists differ in count or order: off={off.Count}, on={on.Count}.");
        }

        bool InBand(double delta) => delta > 0 && delta <= shiftUnits + tolerance;
        var offById = off.ToDictionary(building => building.FeatureId, StringComparer.Ordinal);
        var matched = 0;
        var baseBelowShift = 0;
        var minBaseDelta = double.PositiveInfinity;
        foreach (var building in on)
        {
            if (!offById.TryGetValue(building.FeatureId, out var before))
            {
                failures.Add($"Building {building.FeatureId} is missing from the OFF package.");
                continue;
            }

            matched++;
            var eaveDelta = building.EaveZ - before.EaveZ;
            var supportMaxDelta = building.SupportMaxZ - before.SupportMaxZ;
            var baseDelta = building.BaseZ - before.BaseZ;
            var supportMinDelta = building.SupportMinZ - before.SupportMinZ;
            if (Math.Abs(eaveDelta - shiftUnits) > tolerance || Math.Abs(supportMaxDelta - shiftUnits) > tolerance)
            {
                failures.Add($"Building {building.FeatureId} eave or support top moved by {eaveDelta} and {supportMaxDelta} game units, expected {shiftUnits}.");
            }

            if (!InBand(baseDelta) || !InBand(supportMinDelta))
            {
                failures.Add($"Building {building.FeatureId} base or support bottom delta {baseDelta} / {supportMinDelta} is outside (0, {shiftUnits}].");
            }

            if (baseDelta < shiftUnits - tolerance)
            {
                baseBelowShift++;
            }

            minBaseDelta = Math.Min(minBaseDelta, baseDelta);
        }

        return new
        {
            buildings = on.Count,
            matched,
            shiftGameUnits = shiftUnits,
            baseZBelowShiftCount = baseBelowShift,
            minBaseZDeltaGameUnits = Finite(minBaseDelta),
            rule = "eaveZ and supportMaxZ deltas equal S (1e-6); baseZ and supportMinZ deltas in (0, S]",
        };
    }

    private static double Median(IReadOnlyList<double> sorted)
    {
        if (sorted.Count == 0)
        {
            return double.NaN;
        }

        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2d;
    }

    private static object ExerciseEditorRetention(
        string on,
        string h6,
        List<string> failures,
        Dictionary<string, object> heightChanges)
    {
        Directory.CreateDirectory(h6);
        var original = Files(on);
        var waterBytes = original["retained/PolygonTriggers.bin"];
        const string sidesListPath = "retained/SidesList.bin";
        if (original.ContainsKey(sidesListPath))
        {
            failures.Add($"Original ON package unexpectedly contains {sidesListPath}.");
        }

        DirectoryCopy(on, Path.Combine(h6, "original-on"));
        var originalGeometry = WaterGeometry(on);
        var ordinary = EditorMap.OpenPackage(on);
        if (ordinary.PackageContext?.Generated is null)
        {
            failures.Add("Ordinary EditorMap.OpenPackage did not engage Generated retention.");
        }

        ordinary.Save();
        var afterSave = Files(on);
        var sidesListBytes = afterSave.TryGetValue(sidesListPath, out var savedSidesList) ? savedSidesList : [];
        if (sidesListBytes.Length == 0)
        {
            failures.Add($"In-place save omitted {sidesListPath}.");
        }

        var sidesListSha256 = Sha256(sidesListBytes);
        if (sidesListSha256 != "67c4bd87f6f0e0eff974174338fe9110d95b419d994871f6725f78c834f81f00")
        {
            failures.Add($"In-place save {sidesListPath} SHA-256 was {sidesListSha256}, expected 67c4bd87f6f0e0eff974174338fe9110d95b419d994871f6725f78c834f81f00.");
        }

        var inPlaceHeightChanges = new List<object>();
        var geometryAndCountZStable = RecordH6Stage(original, afterSave, on, waterBytes, originalGeometry, "in-place save", sidesListBytes, failures, inPlaceHeightChanges);
        heightChanges["inPlaceSave"] = SummarizeHeightChanges(inPlaceHeightChanges);
        var fresh = EditorMap.OpenPackage(on);
        if (fresh.PackageContext?.Generated is null)
        {
            failures.Add("Reopened EditorMap.OpenPackage did not engage Generated retention.");
        }

        var freshFiles = Files(on);
        var reopenHeightChanges = new List<object>();
        geometryAndCountZStable &= RecordH6Stage(original, freshFiles, on, waterBytes, originalGeometry, "fresh open", sidesListBytes, failures, reopenHeightChanges);
        heightChanges["freshOpen"] = SummarizeHeightChanges(reopenHeightChanges);
        var savedAs = Path.Combine(h6, "save-as");
        fresh.SaveAsPackage(savedAs);
        var copied = Files(savedAs);
        var saveAsSidesListBytes = copied.TryGetValue(sidesListPath, out var savedAsSidesList) ? savedAsSidesList : [];
        var saveAsSidesListSha256 = Sha256(saveAsSidesListBytes);
        if (saveAsSidesListSha256 != "c4c91ec2ce084ddc489bdcce3ec49d1d05555e6fe32cd10bb32f3ad49b0a27ee")
        {
            failures.Add($"SaveAsPackage {sidesListPath} SHA-256 was {saveAsSidesListSha256}, expected c4c91ec2ce084ddc489bdcce3ec49d1d05555e6fe32cd10bb32f3ad49b0a27ee.");
        }

        var saveAsHeightChanges = new List<object>();
        geometryAndCountZStable &= RecordH6Stage(original, copied, savedAs, waterBytes, originalGeometry, "SaveAsPackage", saveAsSidesListBytes, failures, saveAsHeightChanges);
        heightChanges["saveAsPackage"] = SummarizeHeightChanges(saveAsHeightChanges);
        var reload = EditorMap.OpenPackage(savedAs);
        if (reload.PackageContext?.Generated is null)
        {
            failures.Add("Fresh SaveAs package reload did not engage Generated retention.");
        }

        var reloaded = Files(savedAs);
        var reloadedSidesListBytes = reloaded.TryGetValue(sidesListPath, out var reloadedSides) ? reloadedSides : [];
        var reloadedSidesListSha256 = Sha256(reloadedSidesListBytes);
        if (!reloadedSidesListBytes.SequenceEqual(saveAsSidesListBytes))
        {
            failures.Add("Fresh reload did not retain the SaveAsPackage SidesList bytes.");
        }

        var reloadHeightChanges = new List<object>();
        geometryAndCountZStable &= RecordH6Stage(original, reloaded, savedAs, waterBytes, originalGeometry, "fresh reload", saveAsSidesListBytes, failures, reloadHeightChanges);
        heightChanges["freshReload"] = SummarizeHeightChanges(reloadHeightChanges);

        DirectoryCopy(on, Path.Combine(h6, "in-place-save"));
        DirectoryCopy(savedAs, Path.Combine(h6, "save-as-package"));
        return new
        {
            retainedSha256 = Sha256(waterBytes),
            originalOnMemberCount = original.Count,
            originalOnPackageSha256 = HashFiles(original),
            afterSaveMemberCount = afterSave.Count,
            afterSavePackageSha256 = HashFiles(afterSave),
            saveAsMemberCount = copied.Count,
            saveAsPackageSha256 = HashFiles(copied),
            freshReloadMemberCount = reloaded.Count,
            freshReloadPackageSha256 = HashFiles(reloaded),
            manifestChangedOnSaveAs = !original["manifest.json"].SequenceEqual(reloaded["manifest.json"]),
            sidesList = new
            {
                path = sidesListPath,
                inPlaceSaveSha256 = sidesListSha256,
                saveAsSha256 = saveAsSidesListSha256,
                freshReloadSha256 = reloadedSidesListSha256,
                inPlaceSaveToSaveAsTransition = "67c4bd87f6f0e0eff974174338fe9110d95b419d994871f6725f78c834f81f00 -> c4c91ec2ce084ddc489bdcce3ec49d1d05555e6fe32cd10bb32f3ad49b0a27ee",
                saveAsBytesRetainedByFreshReload = reloadedSidesListBytes.SequenceEqual(saveAsSidesListBytes),
                allowedBecause = "This exact editor-generated SidesList transition is an accepted repository behavior; no other member additions or changes are allowed, and it is not part of the initial OFF/ON package delta.",
            },
            heightApronRegeneration = new
            {
                reason = "EditorMap.Save regenerates only the outer apron samples; all height chunks are decoded as 131x131 little-endian float arrays and interior samples are required to remain byte-identical.",
                inPlaceSave = heightChanges["inPlaceSave"],
                freshOpen = heightChanges["freshOpen"],
                saveAsPackage = heightChanges["saveAsPackage"],
                freshReload = heightChanges["freshReload"],
            },
            ordinaryOpenRetentionEngaged = ordinary.PackageContext?.Generated is not null,
            reopenedRetentionEngaged = fresh.PackageContext?.Generated is not null,
            reloadRetentionEngaged = reload.PackageContext?.Generated is not null,
            geometryAndCountZStable,
        };
    }

    private static bool RecordH6Stage(
        SortedDictionary<string, byte[]> original,
        SortedDictionary<string, byte[]> stage,
        string stageRoot,
        byte[] waterBytes,
        string originalGeometry,
        string stageName,
        byte[] expectedSidesListBytes,
        List<string> failures,
        List<object> heightChanges)
    {
        var expectedMembers = original.Keys.Append("retained/SidesList.bin").ToHashSet(StringComparer.Ordinal);
        var actualMembers = stage.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var added in actualMembers.Except(expectedMembers).Order(StringComparer.Ordinal))
        {
            failures.Add($"H6 {stageName} added unexpected member {added}.");
        }

        foreach (var removed in expectedMembers.Except(actualMembers).Order(StringComparer.Ordinal))
        {
            failures.Add($"H6 {stageName} omitted required member {removed}.");
        }

        if (!stage.ContainsKey("manifest.json"))
        {
            failures.Add($"H6 {stageName} omitted manifest.json.");
        }

        if (!stage.TryGetValue("retained/SidesList.bin", out var stageSidesList)
            || !stageSidesList.SequenceEqual(expectedSidesListBytes))
        {
            failures.Add($"H6 {stageName} changed or omitted retained/SidesList.bin.");
        }

        if (!stage.TryGetValue("retained/PolygonTriggers.bin", out var stageWater)
            || !stageWater.SequenceEqual(waterBytes))
        {
            failures.Add($"H6 {stageName} changed retained/PolygonTriggers.bin.");
        }

        var waterGeometryStable = stage.ContainsKey("manifest.json")
            && string.Equals(originalGeometry, WaterGeometry(stageRoot), StringComparison.Ordinal);
        if (!waterGeometryStable)
        {
            failures.Add($"H6 {stageName} changed water geometry, count, or Z.");
        }

        foreach (var pair in original)
        {
            if (pair.Key is "manifest.json" or "retained/PolygonTriggers.bin")
            {
                continue;
            }

            if (pair.Key.StartsWith("layers/heights_", StringComparison.Ordinal) && pair.Key.EndsWith(".bin", StringComparison.Ordinal))
            {
                if (stage.TryGetValue(pair.Key, out var heightBytes))
                {
                    var change = AnalyzeHeightChunk(pair.Key, pair.Value, heightBytes, stageName, failures);
                    heightChanges.Add(change.Receipt);
                }
                else
                {
                    failures.Add($"H6 {stageName} omitted required member {pair.Key}.");
                }

                continue;
            }

            if (!stage.TryGetValue(pair.Key, out var bytes) || !pair.Value.SequenceEqual(bytes))
            {
                failures.Add($"H6 {stageName} changed unexpected member {pair.Key}.");
            }
        }

        return waterGeometryStable;
    }

    private static (object Receipt, int ChangedApronSamples, int ChangedInteriorSamples, double MaxAbsApronDeltaGameUnits) AnalyzeHeightChunk(
        string member,
        byte[] original,
        byte[] stage,
        string stageName,
        List<string> failures)
    {
        const int samplesPerAxis = 131;
        const int expectedBytes = samplesPerAxis * samplesPerAxis * sizeof(float);
        if (original.Length != expectedBytes || stage.Length != expectedBytes)
        {
            failures.Add($"H6 {stageName} {member} length changed or is invalid: original={original.Length}, stage={stage.Length}, expected={expectedBytes}.");
            return (new { member, validLength = false, originalBytes = original.Length, stageBytes = stage.Length }, 0, 0, 0);
        }

        var changedApronSamples = 0;
        var changedInteriorSamples = 0;
        var maxAbsApronDeltaGameUnits = 0d;
        for (var index = 0; index < samplesPerAxis * samplesPerAxis; index++)
        {
            var offset = index * sizeof(float);
            if (original.AsSpan(offset, sizeof(float)).SequenceEqual(stage.AsSpan(offset, sizeof(float))))
            {
                continue;
            }

            var x = index % samplesPerAxis;
            var y = index / samplesPerAxis;
            var before = BinaryPrimitives.ReadSingleLittleEndian(original.AsSpan(offset, sizeof(float)));
            var after = BinaryPrimitives.ReadSingleLittleEndian(stage.AsSpan(offset, sizeof(float)));
            if (x == 0 || x == samplesPerAxis - 1 || y == 0 || y == samplesPerAxis - 1)
            {
                changedApronSamples++;
                if (float.IsFinite(before) && float.IsFinite(after))
                {
                    maxAbsApronDeltaGameUnits = Math.Max(maxAbsApronDeltaGameUnits, Math.Abs((double)after - before));
                }
                else
                {
                    failures.Add($"H6 {stageName} {member} has non-finite apron sample at ({x},{y}).");
                }
            }
            else
            {
                changedInteriorSamples++;
            }
        }

        if (changedInteriorSamples != 0)
        {
            failures.Add($"H6 {stageName} {member} changed {changedInteriorSamples} interior height samples.");
        }

        var receipt = new
        {
            member,
            changedApronSamples,
            changedInteriorSamples,
            maxAbsApronDeltaGameUnits,
            maxAbsApronDeltaMeters = maxAbsApronDeltaGameUnits * 0.3048,
        };
        return (receipt, changedApronSamples, changedInteriorSamples, maxAbsApronDeltaGameUnits);
    }

    private static object SummarizeHeightChanges(IReadOnlyList<object> chunks)
    {
        var jsonChunks = chunks.Select(chunk => JsonSerializer.SerializeToElement(chunk)).ToArray();
        var changedApronSamples = jsonChunks.Sum(chunk => chunk.TryGetProperty("changedApronSamples", out var value) ? value.GetInt32() : 0);
        var changedInteriorSamples = jsonChunks.Sum(chunk => chunk.TryGetProperty("changedInteriorSamples", out var value) ? value.GetInt32() : 0);
        var maxAbsApronDeltaGameUnits = jsonChunks.Select(chunk => chunk.TryGetProperty("maxAbsApronDeltaGameUnits", out var value) ? value.GetDouble() : 0).DefaultIfEmpty().Max();
        return new
        {
            chunks,
            totalChangedApronSamples = changedApronSamples,
            totalChangedInteriorSamples = changedInteriorSamples,
            maxAbsApronDeltaGameUnits,
            maxAbsApronDeltaMeters = maxAbsApronDeltaGameUnits * 0.3048,
        };
    }

    private static string WaterGeometry(string package)
    {
        var interchange = new PackageReader(package).Read();
        var native = Panopticon.Data.Map.MapFile.FromInterchange(interchange);
        Assert.Equal((ushort)4, native.PolygonTriggers!.Version);
        var water = native.PolygonTriggers.Triggers.Where(trigger => trigger.IsWater).ToArray();
        Assert.Equal(9, water.Length);
        return JsonSerializer.Serialize(water
            .OrderBy(trigger => trigger.Name, StringComparer.Ordinal)
            .Select(trigger => new
            {
                trigger.Name,
                trigger.TriggerId,
                trigger.IsWater,
                trigger.IsRiver,
                Points = trigger.Points.Select(point => new { point.X, point.Y, point.Z }).ToArray(),
            }));
    }

    private static (object Receipt, Matrix4x4 Camera, int OffItems, int OnItems) Render(
        string baseOff,
        string shift,
        string on,
        string frames,
        string receipts,
        string run,
        double originEast,
        double originNorth,
        double metersPerGameUnit,
        int shiftUnits,
        List<string> pixelFailures)
    {
        var userDataRoot = Path.Combine(run, "user");
        Directory.CreateDirectory(userDataRoot);
        using var game = new Panopticon.Game(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals), preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userDataRoot }, window: null);
        var result = new List<object>();
        var itemCounts = new List<int>();
        var grids = new List<object>();
        var gridPaths = new List<string>();
        Matrix4x4? camera = null;
        var cameraPositions = new Dictionary<string, Vector3>(StringComparer.Ordinal);

        // base-off is the v3 OFF package (origin, no carve, no water) and is informational: it isolates the camera and
        // terrain from the origin shift. SHIFT and ON are the gated sides.
        foreach (var (package, suffix) in new[] { (baseOff, "base-off"), (shift, "off"), (on, "on") })
        {
            game.LoadMap(package, [], GameType.SinglePlayer);
            var view = game.Scene3D.TacticalView;
            view.InitHeightForMap();
            view.SetAngleAndPitchToDefault();
            view.SetPitch(-0.6283f);
            view.SnapHeightAboveGround((float)UnitConversionPolicy.ScaleLength(4500));
            view.LookAt(new Vector3(
                (float)UnitConversionPolicy.ScaleLength(1804.462f),
                (float)UnitConversionPolicy.ScaleLength(1804.4622f),
                0));
            var pipeline = game.Graphics.RenderPipeline!;
            var waterBoxes = new List<AxisAlignedBoundingBox>();
            void OnBuildingRenderList(object? _, Panopticon.Graphics.Rendering.BuildingRenderListEventArgs args)
            {
                var renderItems = args.RenderList.Water.RenderItems;
                for (var i = 0; i < renderItems.Length; i++)
                {
                    waterBoxes.Add(renderItems[i].BoundingBox);
                }
            }

            pipeline.BuildingRenderList += OnBuildingRenderList;
            try
            {
                for (var i = 0; i < 3; i++)
                {
                    waterBoxes.Clear();
                    game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, 1600, 1600));
                    game.Render();
                }
            }
            finally
            {
                pipeline.BuildingRenderList -= OnBuildingRenderList;
            }

            var frustum = game.Scene3D.Camera.BoundingFrustum;
            var visibleWater = waterBoxes.Count(box => frustum.Intersects(box));
            var framePath = Path.Combine(frames, $"water-{suffix}.png");
            FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, framePath);
            var blackPixelShare = BlackPixelShare(framePath);
            if (suffix != "base-off" && blackPixelShare > BlackFrameShareCeiling)
            {
                pixelFailures.Add($"frame {framePath} is black (share {blackPixelShare.ToString("F6", CultureInfo.InvariantCulture)})");
            }

            var itemsWater = pipeline.Statistics.ItemsWater;
            var expectedWater = suffix == "on" ? 9 : 0;
            Assert.Equal(expectedWater, itemsWater);
            Assert.Equal(itemsWater, waterBoxes.Count);
            Assert.Equal(expectedWater, visibleWater);
            itemCounts.Add(itemsWater);
            var sideGrid = BuildControlGrid(game, originEast, originNorth, metersPerGameUnit);
            camera = game.Scene3D.Camera.ViewProjection;
            cameraPositions[suffix] = game.Scene3D.Camera.Position;
            grids.Add(sideGrid);
            var gridPathForSide = Path.Combine(receipts, $"game-control-grid-water-{suffix}.json");
            WriteJson(gridPathForSide, sideGrid);
            gridPaths.Add(gridPathForSide);

            result.Add(new
            {
                side = suffix,
                itemsWater,
                waterListCount = waterBoxes.Count,
                waterVisibleAfterCull = visibleWater,
                frame = framePath,
                frameSha256 = Sha256(File.ReadAllBytes(framePath)),
                blackPixelShare,
                viewProjection = MatrixRows(game.Scene3D.Camera.ViewProjection),
                view = MatrixRows(game.Scene3D.Camera.View),
                projection = MatrixRows(game.Scene3D.Camera.Projection),
                cameraPosition = VectorValues(game.Scene3D.Camera.Position),
                pitch = view.Pitch,
                angle = view.Angle,
                lookAt = new[] { 1804.462f, 1804.4622f, 0f },
                height = 4500f,
                width = 1600,
                heightPixels = 1600,
            });
        }

        var parsed = JsonSerializer.SerializeToElement(result);
        var offDetails = parsed[1];
        var onDetails = parsed[2];
        Assert.Equal(offDetails.GetProperty("view").GetRawText(), onDetails.GetProperty("view").GetRawText());
        Assert.Equal(offDetails.GetProperty("projection").GetRawText(), onDetails.GetProperty("projection").GetRawText());
        Assert.Equal(offDetails.GetProperty("viewProjection").GetRawText(), onDetails.GetProperty("viewProjection").GetRawText());
        Assert.Equal(offDetails.GetProperty("cameraPosition").GetRawText(), onDetails.GetProperty("cameraPosition").GetRawText());
        Assert.Equal(JsonSerializer.Serialize(grids[1]), JsonSerializer.Serialize(grids[2]));
        var baseCameraPosition = cameraPositions["base-off"];
        var onCameraPosition = cameraPositions["on"];
        var cameraDeltaX = UnitConversionPolicy.UnscaleLength((double)onCameraPosition.X - baseCameraPosition.X);
        var cameraDeltaY = UnitConversionPolicy.UnscaleLength((double)onCameraPosition.Y - baseCameraPosition.Y);
        var cameraZDeltaMinusShift = UnitConversionPolicy.UnscaleLength((double)onCameraPosition.Z - baseCameraPosition.Z) - shiftUnits;
        // Informational only, no gate. The camera recipe looks at stored Z 0 and snaps to a fixed height above the
        // ground, so a package whose stored heights are shifted by S is viewed from a different camera. No equality
        // is expected. The gated comparison is SHIFT against ON, which share one stored terrain and one camera.
        var cameraDifferenceFromOriginShift = new
        {
            baseOffCameraPosition = VectorValues(baseCameraPosition),
            onCameraPosition = VectorValues(onCameraPosition),
            deltaX = cameraDeltaX,
            deltaY = cameraDeltaY,
            zDeltaMinusShift = cameraZDeltaMinusShift,
            shiftGameUnits = shiftUnits,
        };
        var gridHashes = gridPaths.Select(path => Sha256(File.ReadAllBytes(path))).ToArray();
        WriteJson(Path.Combine(receipts, "render-captures.json"), new
        {
            captures = result,
            grids = gridPaths.Select((path, index) => new { path, sha256 = gridHashes[index] }).ToArray(),
        });
        var receiptObject = new { captures = result, cameraDifferenceFromOriginShift, baseOffItems = itemCounts[0], offItems = itemCounts[1], onItems = itemCounts[2], grids = gridPaths, gridHashes };
        return (receiptObject, camera!.Value, itemCounts[1], itemCounts[2]);
    }

    // Share of pixels with R = G = B = 0 over all pixels; alpha is ignored.
    private static double BlackPixelShare(string framePath)
    {
        using var image = Image.Load<Rgba32>(framePath);
        long black = 0;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = image[x, y];
                if (pixel.R == 0 && pixel.G == 0 && pixel.B == 0)
                {
                    black++;
                }
            }
        }

        return (double)black / ((long)image.Width * image.Height);
    }

    private static float[][] MatrixRows(Matrix4x4 matrix) =>
    [
        [matrix.M11, matrix.M12, matrix.M13, matrix.M14],
        [matrix.M21, matrix.M22, matrix.M23, matrix.M24],
        [matrix.M31, matrix.M32, matrix.M33, matrix.M34],
        [matrix.M41, matrix.M42, matrix.M43, matrix.M44],
    ];

    // Runtime camera positions are meters; the receipts record game units, as before the metric cutover.
    private static float[] VectorValues(Vector3 vector) =>
    [
        (float)UnitConversionPolicy.UnscaleLength(vector.X),
        (float)UnitConversionPolicy.UnscaleLength(vector.Y),
        (float)UnitConversionPolicy.UnscaleLength(vector.Z),
    ];

    private static object BuildControlGrid(Panopticon.Game game, double originEast, double originNorth, double metersPerGameUnit)
    {
        var points = new List<float[]>(33 * 33);
        for (var j = 32; j >= 0; j--)
        {
            for (var i = 0; i <= 32; i++)
            {
                var u = i / 32f;
                var v = j / 32f;
                var easting = originEast + u * 1100d;
                var northing = originNorth + v * 1100d;
                var x = (float)((easting - originEast) / metersPerGameUnit);
                var y = (float)((northing - originNorth) / metersPerGameUnit);
                var z = game.TerrainLogic.GetGroundHeight(
                    (float)UnitConversionPolicy.ScaleLength(x),
                    (float)UnitConversionPolicy.ScaleLength(y));
                var clip = Vector4.Transform(
                    new Vector4(
                        (float)UnitConversionPolicy.ScaleLength(x),
                        (float)UnitConversionPolicy.ScaleLength(y),
                        z,
                        1f),
                    game.Scene3D.Camera.ViewProjection);
                var sx = (clip.X / clip.W + 1) * 800;
                var sy = (1 - clip.Y / clip.W) * 800;
                points.Add([u, v, sx, sy, (float)UnitConversionPolicy.UnscaleLength(z)]);
            }
        }

        return new { n = 33, points };
    }

    private static bool[] ProjectedMask(int width, int height, GeoPolygon polygon, int nativeZ, Matrix4x4 camera)
    {
        var mask = new bool[width * height];
        FillPolygon(mask, width, height, Project(polygon.OuterRing.Positions.Select(position => (position.Coordinate.X, position.Coordinate.Y)), nativeZ, camera));
        foreach (var hole in polygon.InnerRings)
        {
            FillPolygon(mask, width, height, Project(hole.Positions.Select(position => (position.Coordinate.X, position.Coordinate.Y)), nativeZ, camera), false);
        }

        return mask;
    }

    private static bool[] ProjectedMask(int width, int height, Polygon polygon, int nativeZ, Matrix4x4 camera)
    {
        var mask = new bool[width * height];
        FillPolygon(mask, width, height, Project(polygon.ExteriorRing.Coordinates.Select(coordinate => (coordinate.X, coordinate.Y)), nativeZ, camera));
        for (var index = 0; index < polygon.NumInteriorRings; index++)
        {
            FillPolygon(mask, width, height, Project(polygon.GetInteriorRingN(index).Coordinates.Select(coordinate => (coordinate.X, coordinate.Y)), nativeZ, camera), false);
        }

        return mask;
    }

    private static List<(string Cleab, Polygon Polygon)> RawClippedPolygons(
        string rawPath,
        IReadOnlyCollection<string> cleabs,
        double originEast,
        double originNorth,
        double metersPerGameUnit,
        Polygon playable)
    {
        var factory = new GeometryFactory();
        var result = new List<(string Cleab, Polygon Polygon)>();
        using var document = JsonDocument.Parse(File.ReadAllBytes(rawPath));
        foreach (var feature in document.RootElement.GetProperty("features").EnumerateArray())
        {
            var cleab = feature.GetProperty("properties").GetProperty("cleabs").GetString()!;
            if (!cleabs.Contains(cleab))
            {
                continue;
            }

            foreach (var polygonRings in feature.GetProperty("geometry").GetProperty("coordinates").EnumerateArray())
            {
                var rings = polygonRings.EnumerateArray()
                    .Select(ring => factory.CreateLinearRing(ring.EnumerateArray()
                        .Select(point => new Coordinate((point[0].GetDouble() - originEast) / metersPerGameUnit, (point[1].GetDouble() - originNorth) / metersPerGameUnit))
                        .ToArray()))
                    .ToArray();
                var raw = factory.CreatePolygon(rings[0], rings.Skip(1).ToArray());
                foreach (var part in Polygons(raw.Intersection(playable)))
                {
                    result.Add((cleab, part));
                }
            }
        }

        return result;
    }

    private static List<Vector2[]> ProjectRings(GeoPolygon polygon, int nativeZ, Matrix4x4 camera)
    {
        var rings = new List<Vector2[]>
        {
            Project(polygon.OuterRing.Positions.Select(position => (position.Coordinate.X, position.Coordinate.Y)), nativeZ, camera),
        };
        foreach (var hole in polygon.InnerRings)
        {
            rings.Add(Project(hole.Positions.Select(position => (position.Coordinate.X, position.Coordinate.Y)), nativeZ, camera));
        }

        return rings;
    }

    // Pixels per game unit per axis, from the ON control grid (the 33x33 grid spans 1100 m).
    private static (double PixelsPerUnitX, double PixelsPerUnitY) GridPixelScales(string gridPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(gridPath));
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var point in document.RootElement.GetProperty("points").EnumerateArray())
        {
            xs.Add(point[2].GetDouble());
            ys.Add(point[3].GetDouble());
        }

        var spanGameUnits = 1100d / MetersPerGameUnit;
        return ((xs.Max() - xs.Min()) / spanGameUnits, (ys.Max() - ys.Min()) / spanGameUnits);
    }

    // Counts uncovered pixels (in the mask, not changed) by the game-unit distance from each pixel centre to the nearest
    // projected ring segment. The distance is the per-axis pixel offset to the closest point, divided by the per-axis
    // pixel scale. Pixels within bandGameUnits of a boundary are inside the band, the rest are beyond it.
    internal static (long Uncovered, long InsideBand, long BeyondBand) PondBoundaryBand(
        int width,
        int height,
        bool[] mask,
        bool[] changed,
        IReadOnlyList<IReadOnlyList<Vector2>> rings,
        double pixelsPerUnitX,
        double pixelsPerUnitY,
        double bandGameUnits)
    {
        long uncovered = 0;
        long insideBand = 0;
        long beyondBand = 0;
        for (var index = 0; index < width * height; index++)
        {
            if (!mask[index] || changed[index])
            {
                continue;
            }

            uncovered++;
            var px = (index % width) + 0.5d;
            var py = (index / width) + 0.5d;
            var nearest = double.PositiveInfinity;
            foreach (var ring in rings)
            {
                for (var i = 0; i < ring.Count; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + 1) % ring.Count];
                    var dx = b.X - a.X;
                    var dy = b.Y - a.Y;
                    var lengthSquared = (dx * dx) + (dy * dy);
                    var t = lengthSquared == 0d ? 0d : Math.Clamp((((px - a.X) * dx) + ((py - a.Y) * dy)) / lengthSquared, 0d, 1d);
                    var gameX = (px - (a.X + (t * dx))) / pixelsPerUnitX;
                    var gameY = (py - (a.Y + (t * dy))) / pixelsPerUnitY;
                    nearest = Math.Min(nearest, Math.Sqrt((gameX * gameX) + (gameY * gameY)));
                }
            }

            if (nearest <= bandGameUnits)
            {
                insideBand++;
            }
            else
            {
                beyondBand++;
            }
        }

        return (uncovered, insideBand, beyondBand);
    }

    private static int ZOf(IReadOnlyList<(string FeatureId, GeoPolygon Outline, Polygon Piece, int Z)> targets, string featureId) =>
        targets.Single(target => target.FeatureId == featureId).Z;

    private static object VerifyPixels(
        string frames,
        IReadOnlyList<(string FeatureId, GeoPolygon Outline, Polygon Piece, int Z)> targets,
        Polygon playable,
        Matrix4x4 camera,
        string receipts,
        string rawPath,
        double originEast,
        double originNorth,
        double metersPerGameUnit,
        List<string> failures,
        out Dictionary<string, (long Projected, long Changed, object CoverageGate)> perTrigger)
    {
        const int width = 1600;
        const int height = 1600;
        var pixelCount = width * height;
        using var off = Image.Load<Rgba32>(Path.Combine(frames, "water-off.png"));
        using var on = Image.Load<Rgba32>(Path.Combine(frames, "water-on.png"));
        Assert.Equal(off.Size, on.Size);

        var triggerMasks = targets
            .Select(target => (target.FeatureId, Mask: ProjectedMask(width, height, target.Outline, target.Z, camera), target.Z))
            .ToArray();
        var waterMask = new bool[pixelCount];
        foreach (var trigger in triggerMasks)
        {
            for (var index = 0; index < pixelCount; index++)
            {
                waterMask[index] |= trigger.Mask[index];
            }
        }

        var dilatedWaterMask = DilateMask(waterMask, width, height);

        // The island keeps the uncarved hole outline; north and south of the cut each use the z of the trigger that bounds them.
        var island = ReadSourceRing(rawPath, IslandCleab, 1);
        var islandNorthZ = ZOf(targets, IslandNorthFeature);
        var islandSouthZ = ZOf(targets, IslandSouthFeature);
        var islandMask = new bool[pixelCount];
        var islandNorth = ClipRingAtNorthing(island, IslandCutNorthing, keepNorth: true)
            .Select(point => ((point.X - originEast) / metersPerGameUnit, (point.Y - originNorth) / metersPerGameUnit)).ToArray();
        var islandSouth = ClipRingAtNorthing(island, IslandCutNorthing, keepNorth: false)
            .Select(point => ((point.X - originEast) / metersPerGameUnit, (point.Y - originNorth) / metersPerGameUnit)).ToArray();
        FillPolygon(islandMask, width, height, Project(islandNorth, islandNorthZ, camera));
        FillPolygon(islandMask, width, height, Project(islandSouth, islandSouthZ, camera));
        var islandCoreMask = ErodeMask(islandMask, width, height);

        // The excluded basin has no trigger; it is projected at the lower pool z it borders.
        var basinZ = ZOf(targets, IslandSouthFeature);
        var basin = ReadSourceRing(rawPath, BasinCleab, 0)
            .Select(point => ((point.X - originEast) / metersPerGameUnit, (point.Y - originNorth) / metersPerGameUnit)).ToArray();
        var basinMask = new bool[pixelCount];
        FillPolygon(basinMask, width, height, Project(basin, basinZ, camera));

        var keptCleabs = targets.Select(target => CleabOf(target.FeatureId)).Distinct(StringComparer.Ordinal).ToArray();
        var rawPolygons = RawClippedPolygons(rawPath, keptCleabs, originEast, originNorth, metersPerGameUnit, playable);
        var rawMask = new bool[pixelCount];
        var rawAreaSquareMeters = 0d;
        var rawUnmatched = 0;
        foreach (var raw in rawPolygons)
        {
            rawAreaSquareMeters += raw.Polygon.Area * metersPerGameUnit * metersPerGameUnit;
            var zs = targets
                .Where(target => CleabOf(target.FeatureId) == raw.Cleab && target.Piece.Intersects(raw.Polygon))
                .Select(target => target.Z)
                .Distinct()
                .ToArray();
            if (zs.Length == 0)
            {
                rawUnmatched++;
                continue;
            }

            foreach (var z in zs)
            {
                var projected = ProjectedMask(width, height, raw.Polygon, z, camera);
                for (var index = 0; index < pixelCount; index++)
                {
                    rawMask[index] |= projected[index];
                }
            }
        }

        var pieceAreaSquareMeters = targets.Sum(target => target.Piece.Area) * metersPerGameUnit * metersPerGameUnit;

        var changed = new bool[pixelCount];
        long changedTotal = 0;
        long insideWater = 0;
        long outsideWater = 0;
        long edgeAntialias = 0;
        long outsideAfterDilation = 0;
        long waterPixels = 0;
        long islandPixels = 0;
        long islandCorePixels = 0;
        long islandChanges = 0;
        long islandCoreChanges = 0;
        long islandEdgeChanges = 0;
        long islandOutsideBand = 0;
        long basinPixels = 0;
        long basinChanges = 0;
        long rawPixels = 0;
        long rawOutsideDilated = 0;
        var maxIslandRgbDelta = 0;
        var islandChangedCoordinates = new List<object>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width) + x;
                var a = off[x, y];
                var b = on[x, y];
                var isChanged = a.R != b.R || a.G != b.G || a.B != b.B || a.A != b.A;
                changed[index] = isChanged;
                if (isChanged)
                {
                    changedTotal++;
                }

                var rgbDelta = Math.Max(Math.Max(Math.Abs(a.R - b.R), Math.Abs(a.G - b.G)), Math.Abs(a.B - b.B));
                if (waterMask[index])
                {
                    waterPixels++;
                    if (isChanged)
                    {
                        insideWater++;
                    }
                }
                else if (isChanged)
                {
                    outsideWater++;
                    if (dilatedWaterMask[index])
                    {
                        edgeAntialias++;
                    }
                    else
                    {
                        outsideAfterDilation++;
                    }
                }

                if (islandMask[index])
                {
                    islandPixels++;
                    if (isChanged)
                    {
                        islandChanges++;
                        islandChangedCoordinates.Add(new { x, y, rgbDelta, alphaDelta = Math.Abs(a.A - b.A) });
                        maxIslandRgbDelta = Math.Max(maxIslandRgbDelta, rgbDelta);
                        if (islandCoreMask[index])
                        {
                            islandCoreChanges++;
                        }
                        else
                        {
                            islandEdgeChanges++;
                        }

                        if (!dilatedWaterMask[index])
                        {
                            islandOutsideBand++;
                        }
                    }
                }

                if (islandCoreMask[index])
                {
                    islandCorePixels++;
                }

                if (basinMask[index])
                {
                    basinPixels++;
                    if (isChanged)
                    {
                        basinChanges++;
                    }
                }

                if (rawMask[index])
                {
                    rawPixels++;
                    if (!dilatedWaterMask[index])
                    {
                        rawOutsideDilated++;
                    }
                }
            }
        }

        var gridScales = GridPixelScales(Path.Combine(receipts, "game-control-grid-water-on.json"));
        var pond = targets.Single(target => target.FeatureId == PondFeatureId);
        var pondRings = ProjectRings(pond.Outline, pond.Z, camera);
        perTrigger = new Dictionary<string, (long Projected, long Changed, object CoverageGate)>(StringComparer.Ordinal);
        var triggerRows = new List<object>();
        foreach (var trigger in triggerMasks)
        {
            long projected = 0;
            long changedInside = 0;
            for (var index = 0; index < pixelCount; index++)
            {
                if (!trigger.Mask[index])
                {
                    continue;
                }

                projected++;
                if (changed[index])
                {
                    changedInside++;
                }
            }

            var coverage = projected == 0 ? 0d : changedInside * 100d / projected;
            var isPond = trigger.FeatureId == PondFeatureId;
            long? insideBand = null;
            long? beyondBand = null;
            if (isPond)
            {
                var band = PondBoundaryBand(width, height, trigger.Mask, changed, pondRings, gridScales.PixelsPerUnitX, gridScales.PixelsPerUnitY, LatticeSpacing);
                insideBand = band.InsideBand;
                beyondBand = band.BeyondBand;
            }

            var exceptionApplied = isPond && coverage < CoverageFloorPercent;
            var coverageGate = new
            {
                thresholdPercent = CoverageFloorPercent,
                exceptionApplied,
                exceptionReason = exceptionApplied ? PondExceptionReason : null,
                uncoveredInsideBand = insideBand,
                uncoveredBeyondBand = beyondBand,
                uncoveredPixels = projected - changedInside,
            };
            perTrigger[trigger.FeatureId] = (projected, changedInside, coverageGate);
            triggerRows.Add(new { featureId = trigger.FeatureId, z = trigger.Z, projectedPixels = projected, changedPixels = changedInside, coveragePercent = coverage, coverageGate });
            if (projected == 0)
            {
                failures.Add($"Trigger {trigger.FeatureId} projects no pixels.");
            }
            else if (coverage < CoverageFloorPercent && !(isPond && beyondBand == 0))
            {
                failures.Add($"Trigger {trigger.FeatureId} coverage {coverage:F2}% is below {CoverageFloorPercent}% ({changedInside} of {projected} projected pixels changed; pond uncovered beyond band: {beyondBand?.ToString(CultureInfo.InvariantCulture) ?? "n/a"}).");
            }
        }

        var rawAreaRelativeError = pieceAreaSquareMeters == 0 ? double.PositiveInfinity : Math.Abs(rawAreaSquareMeters - pieceAreaSquareMeters) / pieceAreaSquareMeters;
        if (outsideAfterDilation != 0)
        {
            failures.Add($"Differences remain outside the one-pixel water dilation: {outsideAfterDilation}.");
        }

        if (islandPixels == 0 || islandCorePixels == 0)
        {
            failures.Add($"Island mask/core is empty: mask={islandPixels}, core={islandCorePixels}.");
        }

        if (islandCoreChanges != 0)
        {
            failures.Add($"Island core changed pixels: {islandCoreChanges}.");
        }

        if (islandEdgeChanges != islandChanges)
        {
            failures.Add($"Not all island changes were on the one-pixel boundary: total={islandChanges}, edge={islandEdgeChanges}.");
        }

        if (islandOutsideBand != 0)
        {
            failures.Add($"Island boundary changes outside the one-pixel water antialias band: {islandOutsideBand}.");
        }

        if (basinPixels == 0 || basinChanges != 0)
        {
            failures.Add($"Excluded basin mask/count gate failed: pixels={basinPixels}, changed={basinChanges}.");
        }

        if (rawPixels == 0)
        {
            failures.Add("Raw BD TOPO mask is empty.");
        }

        if (rawOutsideDilated != 0)
        {
            failures.Add($"Raw BD TOPO mask pixels outside the one-pixel dilated trigger union: {rawOutsideDilated}.");
        }

        if (rawUnmatched != 0)
        {
            failures.Add($"Raw BD TOPO polygons with no intersecting trigger piece: {rawUnmatched}.");
        }

        if (rawAreaRelativeError > AreaTolerance)
        {
            failures.Add($"Raw clipped area {rawAreaSquareMeters} m2 and piece area {pieceAreaSquareMeters} m2 differ by {rawAreaRelativeError:P3}.");
        }

        var details = new
        {
            imageWidth = width,
            imageHeight = height,
            changedPixelsTotal = changedTotal,
            nonzeroDifferencesInsideWater = insideWater,
            nonzeroDifferencesOutsideWater = outsideWater,
            nonzeroDifferencesOutsideOnePixelDilatedWaterMask = outsideAfterDilation,
            edgeAntialiasPixels = edgeAntialias,
            projectedWaterPixelCount = waterPixels,
            triggers = triggerRows,
            projectedIslandPixelCount = islandPixels,
            islandCorePixelCount = islandCorePixels,
            islandCoreChangedPixels = islandCoreChanges,
            islandChangedPixels = islandChanges,
            islandEdgeChangedPixels = islandEdgeChanges,
            islandChangedOutsideOnePixelWaterBand = islandOutsideBand,
            islandChangedCoordinates,
            islandNorthZ,
            islandSouthZ,
            maxIslandRgbDelta,
            projectedExcludedBasinPixelCount = basinPixels,
            excludedBasinChangedPixels = basinChanges,
            excludedBasinZ = basinZ,
            rawBdTopo = new
            {
                maskPixels = rawPixels,
                maskPixelsOutsideOnePixelDilatedUnion = rawOutsideDilated,
                unionPixels = waterPixels,
                rawClippedAreaSquareMeters = rawAreaSquareMeters,
                pieceAreaSquareMeters,
                relativeAreaError = rawAreaRelativeError,
                unmatchedRawPolygons = rawUnmatched,
            },
            comparison = "exact RGBA inequality; all differences outside the projected water union are reported, and only a one-pixel Chebyshev dilation is permitted if it contains every outside difference; no tolerance elsewhere",
            coverage = "per trigger: changed pixels inside that trigger's projected mask over its projected pixels, required at least 90 percent",
            islandClassification = "island core (one-pixel eroded) must be nonempty with zero changes; changed boundary pixels are recorded with coordinates and RGB deltas and must lie inside the one-pixel water antialias band",
            gameXYQuantization = "signed integer round-half-to-even before camera projection",
            maskSource = "payload water feature polygons (game units) projected at each trigger's native z; the union of trigger masks is the water mask",
            islandSource = "raw/water-surfaces.json SURF_EAU0000000026821990 interior ring, clipped at N=5507325; north projected at central/1 z, south at lower/1 z",
            excludedBasinSource = "raw/water-surfaces.json SURF_EAU0000002007232431 exterior ring, projected at lower/1 z",
            rawSource = "raw/water-surfaces.json outer rings minus holes of the four kept cleabs, clipped to the playable area, projected at the z of every same-cleab trigger whose piece intersects it",
        };
        WriteJson(Path.Combine(receipts, "pixel-proof.json"), details);
        return details;
    }

    private static bool[] ErodeMask(bool[] source, int width, int height)
    {
        var result = new bool[source.Length];
        for (var y = 1; y < height - 1; y++)
        {
            for (var x = 1; x < width - 1; x++)
            {
                var keep = true;
                for (var dy = -1; dy <= 1 && keep; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (!source[((y + dy) * width) + x + dx])
                        {
                            keep = false;
                            break;
                        }
                    }
                }

                result[(y * width) + x] = keep;
            }
        }

        return result;
    }

    private static bool[] DilateMask(bool[] source, int width, int height)
    {
        var result = new bool[source.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!source[(y * width) + x])
                {
                    continue;
                }

                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var neighborX = x + dx;
                        var neighborY = y + dy;
                        if (neighborX >= 0 && neighborX < width && neighborY >= 0 && neighborY < height)
                        {
                            result[(neighborY * width) + neighborX] = true;
                        }
                    }
                }
            }
        }

        return result;
    }

    private static Vector2[] Project(IEnumerable<(double X, double Y)> positions, int nativeZ, Matrix4x4 camera)
    {
        return positions.Select(position =>
        {
            var x = checked((int)Math.Round(position.X, MidpointRounding.ToEven));
            var y = checked((int)Math.Round(position.Y, MidpointRounding.ToEven));
            var clip = Vector4.Transform(
                new Vector4(
                    (float)UnitConversionPolicy.ScaleLength(x),
                    (float)UnitConversionPolicy.ScaleLength(y),
                    (float)UnitConversionPolicy.ScaleLength(nativeZ),
                    1f),
                camera);
            return new Vector2((clip.X / clip.W + 1) * 800, (1 - clip.Y / clip.W) * 800);
        }).ToArray();
    }

    private static IReadOnlyList<Vector2d> ClipRingAtNorthing(IReadOnlyList<Vector2d> closedRing, double northing, bool keepNorth)
    {
        var input = closedRing.Count > 1 && closedRing[0] == closedRing[^1] ? closedRing.Take(closedRing.Count - 1).ToArray() : closedRing.ToArray();
        var output = new List<Vector2d>();
        var previous = input[^1];
        var previousInside = keepNorth ? previous.Y >= northing : previous.Y <= northing;
        foreach (var current in input)
        {
            var currentInside = keepNorth ? current.Y >= northing : current.Y <= northing;
            if (currentInside != previousInside)
            {
                var fraction = (northing - previous.Y) / (current.Y - previous.Y);
                output.Add(new Vector2d(previous.X + fraction * (current.X - previous.X), northing));
            }

            if (currentInside)
            {
                output.Add(current);
            }

            previous = current;
            previousInside = currentInside;
        }

        return output;
    }

    private static void FillPolygon(bool[] mask, int width, int height, IReadOnlyList<Vector2> polygon, bool value = true)
    {
        if (polygon.Count < 3)
        {
            return;
        }

        var minX = Math.Clamp((int)MathF.Floor(polygon.Min(point => point.X)), 0, width - 1);
        var maxX = Math.Clamp((int)MathF.Ceiling(polygon.Max(point => point.X)), 0, width - 1);
        var minY = Math.Clamp((int)MathF.Floor(polygon.Min(point => point.Y)), 0, height - 1);
        var maxY = Math.Clamp((int)MathF.Ceiling(polygon.Max(point => point.Y)), 0, height - 1);
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                if (Contains(polygon, x + 0.5f, y + 0.5f))
                {
                    mask[(y * width) + x] = value;
                }
            }
        }
    }

    private static bool Contains(IReadOnlyList<Vector2> points, float x, float y)
    {
        var inside = false;
        for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
        {
            var a = points[i];
            var b = points[j];
            if ((a.Y > y) != (b.Y > y) && x < ((b.X - a.X) * (y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static IReadOnlyList<Vector2d> ReadSourceRing(string path, string cleabs, int ringIndex)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var feature = document.RootElement.GetProperty("features").EnumerateArray()
            .Single(item => item.GetProperty("properties").GetProperty("cleabs").GetString() == cleabs);
        var polygon = feature.GetProperty("geometry").GetProperty("coordinates")[0];
        return polygon[ringIndex].EnumerateArray()
            .Select(point => new Vector2d(point[0].GetDouble(), point[1].GetDouble())).ToArray();
    }

    private static SortedDictionary<string, byte[]> Files(string root) =>
        new(Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllBytes), StringComparer.Ordinal);

    private static void DirectoryCopy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static string HashFiles(SortedDictionary<string, byte[]> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var pair in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(pair.Key));
            hash.AppendData(pair.Value);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}
