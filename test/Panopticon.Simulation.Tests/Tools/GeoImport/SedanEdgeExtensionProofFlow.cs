using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1231 installed proof, flow half. Imports and packages the Sedan inputs with
/// <c>--extend-large-building-edges</c>, checks the extension receipts against the payload and the package,
/// and writes receipts under the fresh run directory. Shares helpers with the WP1191 partial class; the
/// capture half is in <c>SedanEdgeExtensionProofCapture.cs</c>.
/// </summary>
internal static partial class SedanEdgeStructuresProofFlow
{
    private const double ExtensionStepGameUnits = 10d;
    private const double ExtensionCapMeters = 150d;
    private const double ExtensionMetersTolerance = 0.001d;
    private const double ExtensionCoordinateTolerance = 1e-6d;
    private const int ExtensionBeforeIntervals = 384;
    private const int ExtensionIntervalsPerChunk = 128;
    private const string ExtensionRetainedCode = "GEO-PKG-048";
    private const string ExtensionEdgeLabels = "WESN";

    /// <summary>Very-large buildings that WP1191 omitted; each must appear in the plan as originally cut.</summary>
    private static readonly string[] ExtensionKnownVeryLarge =
    [
        "BATIMENT0000002275656499",
        "BATIMENT0000002275657069",
        "BATIMENT0000002275656767",
        "BATIMENT0000002275664404",
        "BATIMENT0000002275655993",
    ];

    private static readonly Regex ExtensionEdgeLine = new(
        @"Edge extension ([WESN]): steps=(\d+); meters=([0-9.]+); capped=(true|false)\.",
        RegexOptions.CultureInvariant);

    private static readonly Regex ExtensionBuildingLine = new(
        @"Edge extension building '([^']+)': areaSquareMeters=([0-9.]+); originalCut=(true|false); finalCut=(true|false); decision=(captured|clipped)\.",
        RegexOptions.CultureInvariant);

    private static readonly Regex ExtensionOutsideDroppedLine = new(
        @"GEO-FEA-001 [A-Za-z]+ Feature '([^']+)' lies entirely outside the map rectangle and was dropped\.",
        RegexOptions.CultureInvariant);

    private static readonly Regex ExtensionRetainedLine = new(
        @"diagnostic: GEO-PKG-048: Retained clipped building '([^']+)': (\d+) of (\d+) part\(s\)",
        RegexOptions.CultureInvariant);

    public static void RunEdgeExtension()
    {
        var inputs = SedanEdgeExtensionProofFactAttribute.ResolvedInputsRoot;
        var beforeRun = SedanEdgeExtensionProofFactAttribute.BeforeRoot;
        var beforePayload = Path.Combine(beforeRun, "payload-after");
        var beforePackage = Path.Combine(beforeRun, "package-after");
        var run = Environment.GetEnvironmentVariable(SedanEdgeExtensionProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        Assert.True(File.Exists(Path.Combine(beforePayload, "payload.json")), $"Before payload not found: {beforePayload}");
        Assert.True(File.Exists(Path.Combine(beforePackage, "manifest.json")), $"Before package not found: {beforePackage}");

        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(inputs);
        var log = new StringBuilder();
        var after = ExtensionBuildAfter(inputs, run, log);
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), log.ToString());

        using var beforeReader = OpenExtensionPayload(beforePayload);
        using var afterReader = OpenExtensionPayload(after.Payload);
        var beforeGrid = beforeReader.Metadata.Grid;
        var afterGrid = afterReader.Metadata.Grid;

        // Edges: four Info lines, W E S N, each a nonnegative integral step count within the cap.
        var stepMeters = ExtensionStepGameUnits * afterGrid.Transform.MetersPerGameUnit;
        var edges = ExtensionParseEdges(after.ImportOutput, stepMeters);
        var west = edges.Single(edge => edge.Edge == "W").Steps;
        var east = edges.Single(edge => edge.Edge == "E").Steps;
        var south = edges.Single(edge => edge.Edge == "S").Steps;
        var north = edges.Single(edge => edge.Edge == "N").Steps;

        // Plan buildings: the five known very-large buildings must be in the plan as originally cut.
        var planBuildings = ExtensionParseBuildings(after.ImportOutput);
        foreach (var known in ExtensionKnownVeryLarge)
        {
            var matches = planBuildings.Where(entry => entry.Id.EndsWith("/" + known, StringComparison.Ordinal)).ToArray();
            Assert.True(matches.Length == 1, $"Known very-large building {known}: expected one plan decision, found {matches.Length}.");
            Assert.True(matches[0].OriginalCut, $"Known very-large building {known} is not originally cut in the plan.");
        }

        // The packaged omissions and retentions must match the plan decisions.
        var afterModel = new PackageReader(after.Package).Read();
        var beforeModel = new PackageReader(beforePackage).Read();
        var afterBuildings = BuildingsById(afterModel);
        var beforeBuildings = BuildingsById(beforeModel);
        var census = ReadCensus(after.PackageOutput);
        var omittedIds = census.Buildings.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var retainedIds = ExtensionRetainedLine.Matches(after.PackageOutput).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var retainedParts = ExtensionRetainedPartKeys(after.Payload);
        var uncutRetained = ExtensionUncutRetainedParts(after.Payload);
        Assert.Equal(0, uncutRetained);

        // A captured candidate that the import dropped as entirely outside the map is not packaged. It is valid
        // only with the exact GEO-FEA-001 entirely-outside diagnostic and no cut on either side.
        var droppedOutside = ExtensionParseOutsideDropped(after.ImportOutput);
        var outsideDropped = new List<string>();
        var capturedPackaged = 0;
        var clippedPackaged = 0;
        foreach (var entry in planBuildings)
        {
            var inAfter = afterBuildings.ContainsKey(entry.Id);
            if (entry.Decision == "captured")
            {
                Assert.False(omittedIds.Contains(entry.Id), $"Captured building {entry.Id} is omitted by GEO-PKG-046.");
                if (inAfter)
                {
                    capturedPackaged++;
                    continue;
                }

                Assert.False(entry.OriginalCut, $"Captured building {entry.Id} is missing from the after package and was originally cut.");
                Assert.False(entry.FinalCut, $"Captured building {entry.Id} is missing from the after package and is finally cut.");
                Assert.True(
                    droppedOutside.Any(bare => entry.Id.EndsWith("/" + bare, StringComparison.Ordinal)),
                    $"Captured building {entry.Id} is missing from the after package without a GEO-FEA-001 entirely-outside diagnostic.");
                outsideDropped.Add(entry.Id);
            }
            else
            {
                Assert.True(inAfter, $"Clipped building {entry.Id} is missing from the after package.");
                Assert.Contains(entry.Id, retainedIds);
                Assert.Contains(entry.Id, retainedParts);
                clippedPackaged++;
            }
        }

        var planCaptured = planBuildings.Count(entry => entry.Decision == "captured");
        var planClipped = planBuildings.Count(entry => entry.Decision == "clipped");
        var unmatchedOutside = droppedOutside
            .Where(bare => !planBuildings.Any(entry => entry.Id.EndsWith("/" + bare, StringComparison.Ordinal)))
            .ToArray();

        var planIds = planBuildings.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(retainedIds, id => Assert.Contains(id, planIds));
        var omittedOutsidePlan = omittedIds.Where(id => !planIds.Contains(id)).Order(StringComparer.Ordinal).ToArray();

        // The before baseline omits all five known very-large buildings.
        foreach (var known in ExtensionKnownVeryLarge)
        {
            Assert.DoesNotContain(beforeBuildings.Keys, id => id.EndsWith("/" + known, StringComparison.Ordinal));
        }

        // Lattice: before 384 intervals; after 384 + west + east and 384 + south + north, with minimal chunks.
        Assert.Equal(ExtensionBeforeIntervals, beforeGrid.LatticeWidth - 1);
        Assert.Equal(ExtensionBeforeIntervals, beforeGrid.LatticeHeight - 1);
        Assert.Equal(ExtensionBeforeIntervals + west + east, afterGrid.LatticeWidth - 1);
        Assert.Equal(ExtensionBeforeIntervals + south + north, afterGrid.LatticeHeight - 1);
        Assert.Equal(MinimalChunks(beforeGrid.LatticeWidth - 1), beforeGrid.ChunksX);
        Assert.Equal(MinimalChunks(beforeGrid.LatticeHeight - 1), beforeGrid.ChunksY);
        Assert.Equal(MinimalChunks(afterGrid.LatticeWidth - 1), afterGrid.ChunksX);
        Assert.Equal(MinimalChunks(afterGrid.LatticeHeight - 1), afterGrid.ChunksY);
        Assert.Equal((afterGrid.LatticeWidth - 1) * ExtensionStepGameUnits, afterGrid.MapWidthGameUnits, 6);
        Assert.Equal((afterGrid.LatticeHeight - 1) * ExtensionStepGameUnits, afterGrid.MapHeightGameUnits, 6);

        // Package layout must match the payload lattice.
        var layout = afterModel.Layout;
        Assert.Equal(afterGrid.LatticeWidth, layout.LatticeWidth);
        Assert.Equal(afterGrid.LatticeHeight, layout.LatticeHeight);
        Assert.Equal(afterGrid.ChunksX, layout.ChunksX);
        Assert.Equal(afterGrid.ChunksY, layout.ChunksY);

        // Every payload feature coordinate stays inside the actual map bounds.
        var features = ExtensionFeatureBounds(afterReader.Metadata.Features, afterGrid.MapWidthGameUnits, afterGrid.MapHeightGameUnits);
        Assert.Equal(0L, features.Violations);

        // Terrain, imagery and classification outside-fill samples are each required to be zero.
        var fill = ExtensionOutsideFill(afterReader.Report);
        Assert.True(fill.Terrain == 0, $"Terrain outside-fill samples: {fill.Terrain}.");
        Assert.True(fill.Imagery == 0, $"Imagery outside-fill samples: {fill.Imagery}.");
        Assert.True((fill.Classification ?? 0) == 0, $"Classification outside-fill samples: {fill.Classification}.");

        // The playable area follows the final edge decisions; holes are preserved.
        var playable = ExtensionPlayableCheck(beforeGrid.PlayableArea, afterGrid.PlayableArea, west, east, south, north, stepMeters);

        var overlayCount = afterModel.TerrainOverlays?.Overlays.Count ?? 0;
        var objectCount = afterModel.Objects?.Objects.Count ?? 0;

        WriteJson(Path.Combine(receipts, "extension.json"), new
        {
            upstreamReceipt = ExtensionUpstreamReceipt(inputs),
            inputs = inputHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new { path = Path.Combine(inputs, pair.Key), sha256 = pair.Value }),
            commandSeconds = new { importAfter = after.ImportSeconds, packageAfter = after.PackageSeconds },
            edges = edges.Select(edge => new { edge = edge.Edge, steps = edge.Steps, extensionMeters = edge.Meters, capped = edge.Capped }),
            buildings = planBuildings.Select(entry => new
            {
                id = entry.Id,
                areaSquareMeters = entry.AreaSquareMeters,
                originalCut = entry.OriginalCut,
                finalCut = entry.FinalCut,
                decision = entry.Decision,
                packaged = afterBuildings.ContainsKey(entry.Id),
                outsideDropped = outsideDropped.Contains(entry.Id),
            }),
            counts = new
            {
                planCandidates = planBuildings.Count,
                planCaptured,
                planClipped,
                capturedPackaged,
                clippedPackaged,
                outsideDropped = outsideDropped.Count,
                omittedSmall = omittedOutsidePlan.Length,
                beforeBuildings = beforeBuildings.Count,
                afterBuildings = afterBuildings.Count,
            },
            outsideDropped,
            omittedOutsidePlan,
            retainedClipped = retainedIds.Order(StringComparer.Ordinal).ToArray(),
            grid = new
            {
                before = ExtensionGridReceipt(beforeGrid, beforePayload),
                after = ExtensionGridReceipt(afterGrid, after.Payload),
            },
            package = new
            {
                layoutLatticeWidth = layout.LatticeWidth,
                layoutLatticeHeight = layout.LatticeHeight,
                layoutChunksX = layout.ChunksX,
                layoutChunksY = layout.ChunksY,
                terrainOverlays = overlayCount,
                objects = objectCount,
                buildings = afterBuildings.Count,
                payloadFeatures = afterReader.Metadata.Features.Count,
            },
            checks = new
            {
                features,
                outsideFill = fill,
                playable,
                beforeReceipt = SedanEdgeExtensionProofFactAttribute.BeforeRoot,
            },
            diagnostics = new
            {
                edgeLines = edges.Count,
                buildingLines = planBuildings.Count,
                outsideDroppedLines = droppedOutside.Count,
                unmatchedOutsideDiagnostics = unmatchedOutside,
                omittedBuildingLines = census.Buildings.Length,
            },
        });

        Assert.True(File.Exists(Path.Combine(receipts, "extension.json")), "The extension receipt was not written.");

        var geo = ExtensionGeoLookAtCheck(beforeGrid, afterGrid, west, south);
        var renders = CaptureExtension(
            run,
            frames,
            beforePackage,
            after.Package,
            afterModel,
            afterBuildings,
            afterGrid,
            west,
            south,
            geo);
        WriteJson(Path.Combine(receipts, "renders.json"), renders);
    }

    /// <summary>
    /// The upstream derivation verifies and hash-binds its own sources. Its recorded <c>derivedFrom</c>
    /// hashes are copied into the receipt without requiring the upstream manifest to be mounted.
    /// </summary>
    private static object ExtensionUpstreamReceipt(string inputs)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(inputs, "output-manifest.json")));
        if (!document.RootElement.TryGetProperty("derivedFrom", out var derivedFrom))
        {
            return new { derivedFrom = (object?)null };
        }

        return new { derivedFrom = derivedFrom.Clone() };
    }

    private static ExtensionBuildResult ExtensionBuildAfter(string inputs, string run, StringBuilder log)
    {
        var payload = Path.Combine(run, "payload-after");
        var package = Path.Combine(run, "package-after");
        var import = RunCli(
            ["import", "--manifest", Path.Combine(inputs, "manifest-widths-on.json"), "--out", payload, "--imagery-cache", SedanEdgeExtensionProofFactAttribute.ImageryCache, "--extend-large-building-edges"],
            log);
        var packageRun = RunCli(
            [
                "package",
                "--payload", payload,
                "--out", package,
                "--textures", Path.Combine(inputs, "textures-paved.json"),
                "--name", "sedan-showcase",
                "--water-source", "sedan-proof-water",
                "--bridge-source", "sedan-proof-bridges",
                "--road-source", "sedan-proof-roads;sedan-proof-sidewalks",
                "--road-template-attribute", "roadTemplate",
                "--building-textures", SedanEdgeStructuresProofFactAttribute.BuildingMaterials,
                "--building-kit",
                "--terrain-overlay-source", "sedan-proof-parking;sedan-proof-pedestrian",
                "--terrain-overlay-attribute", "terrainOverlay",
                "--road-width-scale-attribute", "roadWidthScale",
            ],
            log);
        return new ExtensionBuildResult(payload, package, import.Output, packageRun.Output, import.Seconds, packageRun.Seconds);
    }

    private static GeneratedMapPayloadReader OpenExtensionPayload(string directory)
    {
        var diagnostics = new GeoDiagnosticBag();
        var reader = GeneratedMapPayloadReader.Open(directory, diagnostics);
        Assert.True(reader is not null, $"Payload did not open: {directory}");
        return reader;
    }

    private static List<ExtensionEdgeRecord> ExtensionParseEdges(string importOutput, double stepMeters)
    {
        var edges = ExtensionEdgeLine.Matches(importOutput)
            .Select(match => new ExtensionEdgeRecord(
                match.Groups[1].Value,
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture),
                bool.Parse(match.Groups[4].Value)))
            .ToList();
        Assert.Equal(ExtensionEdgeLabels.Select(c => c.ToString()), edges.Select(edge => edge.Edge));
        foreach (var edge in edges)
        {
            Assert.False(edge.Capped && edge.Steps != 0, $"Edge {edge.Edge}: capped with {edge.Steps} steps.");
            Assert.True(edge.Steps * stepMeters <= ExtensionCapMeters + ExtensionMetersTolerance, $"Edge {edge.Edge}: {edge.Steps} steps exceed the cap.");
            Assert.True(Math.Abs(edge.Meters - (edge.Steps * stepMeters)) <= ExtensionMetersTolerance, $"Edge {edge.Edge}: reported {edge.Meters} m for {edge.Steps} steps.");
        }

        return edges;
    }

    private static List<ExtensionBuildingRecord> ExtensionParseBuildings(string importOutput)
    {
        var buildings = ExtensionBuildingLine.Matches(importOutput)
            .Select(match => new ExtensionBuildingRecord(
                match.Groups[1].Value,
                double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                bool.Parse(match.Groups[3].Value),
                bool.Parse(match.Groups[4].Value),
                match.Groups[5].Value))
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ToList();
        foreach (var entry in buildings)
        {
            Assert.True(entry.Decision == (entry.FinalCut ? "clipped" : "captured"), $"{entry.Id}: decision {entry.Decision} does not match finalCut {entry.FinalCut}.");
        }

        return buildings;
    }

    /// <summary>
    /// Bare feature IDs of the exact GEO-FEA-001 entirely-outside diagnostic. Other GEO-FEA-001 wording is
    /// not matched, so unrelated feature diagnostics cannot excuse a missing candidate.
    /// </summary>
    private static List<string> ExtensionParseOutsideDropped(string importOutput) =>
        ExtensionOutsideDroppedLine.Matches(importOutput)
            .Select(match => match.Groups[1].Value)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>Keys of payload features flagged both edgeCut and retainClipped.</summary>
    private static HashSet<string> ExtensionRetainedPartKeys(string payloadDirectory)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in ExtensionPayloadItems(payloadDirectory))
        {
            if (item.EdgeCut && item.RetainClipped)
            {
                keys.Add(item.Key);
            }
        }

        return keys;
    }

    private static int ExtensionUncutRetainedParts(string payloadDirectory) =>
        ExtensionPayloadItems(payloadDirectory).Count(item => item.RetainClipped && !item.EdgeCut);

    private static List<ExtensionPayloadItem> ExtensionPayloadItems(string payloadDirectory)
    {
        var items = new List<ExtensionPayloadItem>();
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(payloadDirectory, "payload.json")));
        foreach (var item in document.RootElement.GetProperty("features").GetProperty("items").EnumerateArray())
        {
            var edgeCut = item.TryGetProperty("edgeCut", out var edge) && edge.GetBoolean();
            var retain = item.TryGetProperty("retainClipped", out var retained) && retained.GetBoolean();
            var key = item.GetProperty("sourceId").GetString() + "/" + item.GetProperty("featureId").GetString();
            items.Add(new ExtensionPayloadItem(key, edgeCut, retain));
        }

        return items;
    }

    private static int MinimalChunks(int intervals) => (intervals + ExtensionIntervalsPerChunk - 1) / ExtensionIntervalsPerChunk;

    /// <summary>Walks every payload feature geometry and counts coordinates outside the map rectangle.</summary>
    private static ExtensionFeatureCheck ExtensionFeatureBounds(IReadOnlyList<Panopticon.Geospatial.Features.GeneratedFeature> features, double width, double height)
    {
        long positions = 0;
        long violations = 0;
        foreach (var feature in features)
        {
            ExtensionWalkGeometry(feature.Geometry, position =>
            {
                positions++;
                if (position.Coordinate.X < -ExtensionCoordinateTolerance
                    || position.Coordinate.X > width + ExtensionCoordinateTolerance
                    || position.Coordinate.Y < -ExtensionCoordinateTolerance
                    || position.Coordinate.Y > height + ExtensionCoordinateTolerance)
                {
                    violations++;
                }
            });
        }

        return new ExtensionFeatureCheck(features.Count, positions, violations);
    }

    private static void ExtensionWalkGeometry(GeoGeometry geometry, Action<GeoPosition> visit)
    {
        switch (geometry)
        {
            case GeoPointGeometry point:
                visit(point.Position);
                break;
            case GeoLineString line:
                foreach (var position in line.Positions)
                {
                    visit(position);
                }

                break;
            case GeoPolygon polygon:
                foreach (var position in polygon.OuterRing.Positions)
                {
                    visit(position);
                }

                foreach (var ring in polygon.InnerRings)
                {
                    foreach (var position in ring.Positions)
                    {
                        visit(position);
                    }
                }

                break;
            case GeoMultiGeometry multi:
                foreach (var child in multi.Geometries)
                {
                    ExtensionWalkGeometry(child, visit);
                }

                break;
            default:
                throw new NotSupportedException($"Unsupported payload geometry type: {geometry.GetType().Name}.");
        }
    }

    /// <summary>Terrain, imagery and classification outside-fill counts. Imagery is required by these inputs.</summary>
    private static ExtensionFillCheck ExtensionOutsideFill(GeneratedMapPayloadReport report)
    {
        Assert.NotNull(report.Imagery);
        var terrain = report.Terrain.Sampling;
        var imagery = report.Imagery!.Sampling;
        var classification = report.ClassificationSampling;
        return new ExtensionFillCheck(
            terrain.OutsideFillCount,
            imagery.OutsideFillCount,
            classification?.OutsideFillCount,
            terrain.OutsideFillCount + imagery.OutsideFillCount + (classification?.OutsideFillCount ?? 0),
            terrain.NoDataFillCount,
            imagery.NoDataFillCount,
            terrain.FailedSampleCount,
            imagery.FailedSampleCount);
    }

    /// <summary>
    /// Outer bounds of the playable area move by the edge steps, in meters, on each edge independently.
    /// Hole rings must match the before area exactly.
    /// </summary>
    private static object ExtensionPlayableCheck(GeoPolygon before, GeoPolygon after, int west, int east, int south, int north, double stepMeters)
    {
        var expected = ExtensionRingBounds(before.OuterRing.Positions);
        var actual = ExtensionRingBounds(after.OuterRing.Positions);
        Assert.True(Math.Abs(actual.MinX - (expected.MinX - (west * stepMeters))) <= ExtensionCoordinateTolerance, $"Playable minX: expected {expected.MinX - (west * stepMeters)}, actual {actual.MinX}.");
        Assert.True(Math.Abs(actual.MinY - (expected.MinY - (south * stepMeters))) <= ExtensionCoordinateTolerance, $"Playable minY: expected {expected.MinY - (south * stepMeters)}, actual {actual.MinY}.");
        Assert.True(Math.Abs(actual.MaxX - (expected.MaxX + (east * stepMeters))) <= ExtensionCoordinateTolerance, $"Playable maxX: expected {expected.MaxX + (east * stepMeters)}, actual {actual.MaxX}.");
        Assert.True(Math.Abs(actual.MaxY - (expected.MaxY + (north * stepMeters))) <= ExtensionCoordinateTolerance, $"Playable maxY: expected {expected.MaxY + (north * stepMeters)}, actual {actual.MaxY}.");

        Assert.Equal(before.InnerRings.Count, after.InnerRings.Count);
        for (var index = 0; index < before.InnerRings.Count; index++)
        {
            var left = before.InnerRings[index].Positions;
            var right = after.InnerRings[index].Positions;
            Assert.Equal(left.Count, right.Count);
            for (var vertex = 0; vertex < left.Count; vertex++)
            {
                Assert.True(
                    Math.Abs(left[vertex].Coordinate.X - right[vertex].Coordinate.X) <= ExtensionCoordinateTolerance
                    && Math.Abs(left[vertex].Coordinate.Y - right[vertex].Coordinate.Y) <= ExtensionCoordinateTolerance,
                    $"Hole {index} vertex {vertex} moved.");
            }
        }

        return new
        {
            outerVertices = after.OuterRing.Positions.Count,
            holeCount = after.InnerRings.Count,
            stepMeters,
            steps = new { west, east, south, north },
            beforeOuterBounds = ExtensionBoundsObject(expected),
            afterOuterBounds = ExtensionBoundsObject(actual),
        };
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) ExtensionRingBounds(IReadOnlyList<GeoPosition> positions)
    {
        return (
            positions.Min(position => position.Coordinate.X),
            positions.Min(position => position.Coordinate.Y),
            positions.Max(position => position.Coordinate.X),
            positions.Max(position => position.Coordinate.Y));
    }

    private static object ExtensionBoundsObject((double MinX, double MinY, double MaxX, double MaxY) bounds) => new
    {
        minX = bounds.MinX,
        minY = bounds.MinY,
        maxX = bounds.MaxX,
        maxY = bounds.MaxY,
    };

    private sealed record ExtensionFeatureCheck(int Features, long Positions, long Violations);

    private sealed record ExtensionFillCheck(
        long Terrain,
        long Imagery,
        long? Classification,
        long Total,
        long TerrainNoData,
        long ImageryNoData,
        long TerrainFailed,
        long ImageryFailed);


    private static object ExtensionGridReceipt(PayloadGridDefinition grid, string directory) => new
    {
        payload = Path.GetFullPath(directory),
        payloadSha256 = Sha256(File.ReadAllBytes(Path.Combine(directory, "payload.json"))),
        chunks = new { x = grid.ChunksX, y = grid.ChunksY },
        lattice = new { width = grid.LatticeWidth, height = grid.LatticeHeight },
        origin = new { easting = grid.Transform.OriginEastingNorthing.X, northing = grid.Transform.OriginEastingNorthing.Y },
        metersPerGameUnit = grid.Transform.MetersPerGameUnit,
        mapGameUnits = new { width = grid.MapWidthGameUnits, height = grid.MapHeightGameUnits },
        playableArea = new
        {
            outerVertices = grid.PlayableArea.OuterRing.Positions.Count,
            holeCount = grid.PlayableArea.InnerRings.Count,
            outerBounds = ExtensionBoundsObject(ExtensionRingBounds(grid.PlayableArea.OuterRing.Positions)),
        },
    };

    /// <summary>Checks that the look-at geographic point is unchanged when the after camera shifts by the extension.</summary>
    private static ExtensionGeoCheck ExtensionGeoLookAtCheck(PayloadGridDefinition before, PayloadGridDefinition after, int westSteps, int southSteps)
    {
        var metersBefore = before.Transform.MetersPerGameUnit;
        var metersAfter = after.Transform.MetersPerGameUnit;
        Assert.Equal(metersBefore, metersAfter, 12);

        var beforeX = before.Transform.OriginEastingNorthing.X + (ExtensionWestBlockLookAt.X * metersBefore);
        var beforeY = before.Transform.OriginEastingNorthing.Y + (ExtensionWestBlockLookAt.Y * metersBefore);
        var afterLookAt = new System.Numerics.Vector2(
            (float)(ExtensionWestBlockLookAt.X + (ExtensionStepGameUnits * westSteps)),
            (float)(ExtensionWestBlockLookAt.Y + (ExtensionStepGameUnits * southSteps)));
        var afterX = after.Transform.OriginEastingNorthing.X + (afterLookAt.X * metersAfter);
        var afterY = after.Transform.OriginEastingNorthing.Y + (afterLookAt.Y * metersAfter);
        var tolerance = ExtensionCoordinateTolerance * Math.Max(1d, Math.Abs(beforeX) + Math.Abs(beforeY));
        Assert.True(Math.Abs(beforeX - afterX) <= tolerance && Math.Abs(beforeY - afterY) <= tolerance,
            $"Geographic look-at differs: before ({beforeX}, {beforeY}), after ({afterX}, {afterY}).");
        return new ExtensionGeoCheck(afterLookAt, beforeX, beforeY, afterX, afterY);
    }

    private sealed record ExtensionBuildResult(string Payload, string Package, string ImportOutput, string PackageOutput, double ImportSeconds, double PackageSeconds);

    private sealed record ExtensionEdgeRecord(string Edge, int Steps, double Meters, bool Capped);

    private sealed record ExtensionBuildingRecord(string Id, double AreaSquareMeters, bool OriginalCut, bool FinalCut, string Decision);

    private sealed record ExtensionPayloadItem(string Key, bool EdgeCut, bool RetainClipped);

    internal sealed record ExtensionGeoCheck(System.Numerics.Vector2 AfterLookAt, double BeforeX, double BeforeY, double AfterX, double AfterY);
}
