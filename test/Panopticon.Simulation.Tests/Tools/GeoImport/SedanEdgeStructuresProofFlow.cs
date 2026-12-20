using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1191 installed proof, flow half. Rebuilds the Sedan all-features package with the edge-cut fix and
/// gates it against the pre-fix before build: the payload may differ only by the edgeCut members, the
/// package only in the building members, and the omitted buildings and bridges must match the omission
/// notices. Then the capture half (<see cref="SedanEdgeStructuresProofFlow"/> in the capture file)
/// renders before and after frames at a map edge. Writes only inside the fresh run directory.
/// </summary>
internal static partial class SedanEdgeStructuresProofFlow
{
    private const string WaterSource = "sedan-proof-water";
    private const string BridgeSource = "sedan-proof-bridges";
    private const string RoadSource = "sedan-proof-roads";
    private const string SidewalkSource = "sedan-proof-sidewalks";
    private const string TemplateAttribute = "roadTemplate";
    private const string OverlaySourceArgument = "sedan-proof-parking;sedan-proof-pedestrian";
    private const string OverlayAttribute = "terrainOverlay";
    private const string WidthScaleAttribute = "roadWidthScale";
    private const string EdgeCutMember = ",\"edgeCut\":true";
    private const string BuildingOmittedCode = "GEO-PKG-046";
    private const string BridgeOmittedCode = "GEO-PKG-047";

    /// <summary>The Sedan map is 3 x 3 chunks of 1280 game units.</summary>
    private const double MapSpan = 3840d;

    private const double EdgeTolerance = 1e-6;

    // The expected values below were measured on the pinned inputs at commit b92250ea3.

    /// <summary>Payload features flagged edgeCut on the pinned inputs at b92250ea3.</summary>
    private const int ExpectedEdgeCutMembers = 254;

    /// <summary>Edge-cut features per source on the pinned inputs at b92250ea3.</summary>
    private static readonly IReadOnlyDictionary<string, int> ExpectedEdgeCutBySource = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["sedan-proof-buildings"] = 182,
        ["sedan-proof-roads"] = 70,
        ["sedan-proof-water"] = 2,
    };

    /// <summary>Omitted buildings on the pinned inputs at b92250ea3.</summary>
    private const int ExpectedOmittedBuildings = 88;

    /// <summary>Source parts of the omitted buildings on the pinned inputs at b92250ea3.</summary>
    private const int ExpectedOmittedParts = 91;

    /// <summary>Omitted bridges on the pinned inputs at b92250ea3.</summary>
    private const int ExpectedOmittedBridges = 0;

    /// <summary>Buildings in the before package on the pinned inputs at b92250ea3.</summary>
    private const int ExpectedBeforeBuildings = 1676;

    /// <summary>Buildings in the after package on the pinned inputs at b92250ea3.</summary>
    private const int ExpectedAfterBuildings = 1588;

    /// <summary>Package members that differ between the before and after packages, in ordinal order, on the pinned inputs at b92250ea3.</summary>
    private static readonly string[] ExpectedChangedMembers =
    [
        "buildings/buildings.json",
        "buildings/chunk-0-0.bin",
        "buildings/chunk-0-1.bin",
        "buildings/chunk-0-2.bin",
        "buildings/chunk-1-0.bin",
        "buildings/chunk-1-1.bin",
        "buildings/chunk-1-2.bin",
        "buildings/chunk-2-0.bin",
        "buildings/chunk-2-1.bin",
        "buildings/chunk-2-2.bin",
        "buildings/structure.pbs",
        "buildings/textures/provenance.json",
        "manifest.json",
    ];

    private static readonly Regex BuildingOmissionLine = new(
        @"diagnostic: GEO-PKG-046: Omitted building '([^']+)': (\d+) of (\d+) part\(s\) cross the map edge; structures cut by the map edge are not drawn\.",
        RegexOptions.CultureInvariant);

    private static readonly Regex BridgeOmissionLine = new(
        @"diagnostic: GEO-PKG-047: Omitted bridge '([^']+)': its source line crosses the map edge; structures cut by the map edge are not drawn\.",
        RegexOptions.CultureInvariant);

    private static readonly Regex ChunkMember = new(@"^buildings/chunk-\d+-\d+\.bin$", RegexOptions.CultureInvariant);

    /// <summary>Height sources that may move when a median pool loses an omitted building.</summary>
    private const string SourceAttributeHeightSource = "SourceAttribute";

    private static readonly string[] MedianHeightSources = ["UsageMedian", "GlobalMedian"];

    public static void Run()
    {
        var inputs = SedanEdgeStructuresProofFactAttribute.InputsRoot;
        var beforePayload = Path.Combine(SedanEdgeStructuresProofFactAttribute.BeforeRoot, "payload");
        var beforePackage = Path.Combine(SedanEdgeStructuresProofFactAttribute.BeforeRoot, "package");
        var run = Environment.GetEnvironmentVariable(SedanEdgeStructuresProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        Assert.True(File.Exists(Path.Combine(beforePayload, "payload.json")), $"Pre-fix payload not found: {beforePayload}");
        Assert.True(File.Exists(Path.Combine(beforePackage, "manifest.json")), $"Pre-fix package not found: {beforePackage}");

        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(inputs);
        var log = new StringBuilder();
        var after = BuildAfter(inputs, run, log);
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), log.ToString());

        var payloadGate = PayloadGateOf(
            File.ReadAllText(Path.Combine(beforePayload, "payload.json")),
            File.ReadAllText(Path.Combine(after.Payload, "payload.json")));
        Assert.True(
            ExpectedEdgeCutMembers == payloadGate.Members,
            $"Edge-cut members: expected {ExpectedEdgeCutMembers}, actual {payloadGate.Members}.");
        Assert.True(
            FormatCounts(ExpectedEdgeCutBySource) == FormatCounts(payloadGate.BySource),
            $"Edge-cut members by source: expected {FormatCounts(ExpectedEdgeCutBySource)}, actual {FormatCounts(payloadGate.BySource)}.");

        var delta = AssertPackageDelta(Members(beforePackage), Members(after.Package));
        Assert.Equal(ExpectedChangedMembers, delta);

        var census = ReadCensus(after.Output);
        var beforeModel = new PackageReader(beforePackage).Read();
        var afterModel = new PackageReader(after.Package).Read();
        var beforeBuildings = BuildingsById(beforeModel);
        var afterBuildings = BuildingsById(afterModel);
        var omittedIds = census.Buildings.Select(entry => entry.Id).ToArray();
        var omitted = omittedIds.Select(id =>
        {
            Assert.True(beforeBuildings.ContainsKey(id), $"Omitted building {id} is not in the before package.");
            return beforeBuildings[id];
        }).ToArray();

        foreach (var id in omittedIds)
        {
            Assert.False(afterBuildings.ContainsKey(id), $"Omitted building {id} is still in the after package.");
        }

        Assert.Equal(omittedIds.Length, beforeBuildings.Count - afterBuildings.Count);
        Assert.Equal(
            beforeBuildings.Keys.Except(omittedIds).Order(StringComparer.Ordinal),
            afterBuildings.Keys.Order(StringComparer.Ordinal));
        Assert.True(
            ExpectedOmittedBuildings == census.Buildings.Length,
            $"Omitted buildings: expected {ExpectedOmittedBuildings}, actual {census.Buildings.Length}.");
        Assert.True(
            ExpectedOmittedBridges == census.Bridges.Length,
            $"Omitted bridges: expected {ExpectedOmittedBridges}, actual {census.Bridges.Length}.");
        Assert.True(
            ExpectedBeforeBuildings == beforeBuildings.Count,
            $"Before buildings: expected {ExpectedBeforeBuildings}, actual {beforeBuildings.Count}.");
        Assert.True(
            ExpectedAfterBuildings == afterBuildings.Count,
            $"After buildings: expected {ExpectedAfterBuildings}, actual {afterBuildings.Count}.");

        var keptHeightChanges = CompareKeptBuildings(beforeBuildings, afterBuildings);

        var beforeObjects = Objects(beforeModel);
        var afterObjects = Objects(afterModel);
        var objects = ObjectsSummary(beforeObjects, afterObjects);

        var buildingReceipts = new List<object>();
        var edgeCounts = new SortedDictionary<string, int>(StringComparer.Ordinal) { ["W"] = 0, ["E"] = 0, ["S"] = 0, ["N"] = 0 };
        var omittedParts = 0;
        for (var index = 0; index < census.Buildings.Length; index++)
        {
            var entry = census.Buildings[index];
            var building = omitted[index];
            Assert.Equal(entry.Total, building.Parts.Count);
            omittedParts += building.Parts.Count;

            var bounds = FootprintBounds(building);
            var edges = EdgesOf(bounds);
            Assert.NotEmpty(edges);
            foreach (var edge in edges)
            {
                edgeCounts[edge.ToString(CultureInfo.InvariantCulture)] += 1;
            }

            buildingReceipts.Add(new
            {
                id = entry.Id,
                cutParts = entry.Cut,
                parts = entry.Total,
                edges,
                centreX = (bounds.MinX + bounds.MaxX) / 2d,
                centreY = (bounds.MinY + bounds.MaxY) / 2d,
                heightMeters = building.HeightMeters,
            });
        }

        Assert.True(
            ExpectedOmittedParts == omittedParts,
            $"Omitted parts: expected {ExpectedOmittedParts}, actual {omittedParts}.");

        var beforeCommit = SedanEdgeStructuresProofFactAttribute.BeforeCommit;
        WriteJson(Path.Combine(receipts, "omitted.json"), new
        {
            beforeCommit,
            buildings = buildingReceipts,
            counts = new { buildings = census.Buildings.Length, parts = omittedParts, byEdge = edgeCounts },
            bridges = census.Bridges,
            payloadEdgeCutMembers = payloadGate.Members,
            edgeCutBySource = payloadGate.BySource,
        });

        var afterOutput = after.Output;
        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            beforeCommit,
            inputs = inputHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new { path = Path.Combine(inputs, pair.Key), sha256 = pair.Value }),
            commandSeconds = new { importAfter = after.ImportSeconds, packageAfter = after.PackageSeconds },
            before = new { payload = Path.GetFullPath(beforePayload), package = Path.GetFullPath(beforePackage) },
            after = new { payload = Path.GetFullPath(after.Payload), package = Path.GetFullPath(after.Package) },
            payloadGate = new { edgeCutMembers = payloadGate.Members, edgeCutBySource = payloadGate.BySource },
            packageDelta = new { changedMembers = delta, count = delta.Length },
            census = new { buildings = census.Buildings.Length, parts = omittedParts, bridges = census.Bridges.Length, beforeBuildings = beforeBuildings.Count, afterBuildings = afterBuildings.Count },
            keptHeightChanges,
            objects,
            diagnostics = new
            {
                buildingsGenerated = DiagnosticLines(afterOutput, "GEO-PKG-013"),
                bridgePairs = DiagnosticLines(afterOutput, "GEO-PKG-019"),
                kitApplied = DiagnosticLines(afterOutput, "GEO-PKG-040"),
            },
        });

        var (rendersReceipt, shots) = CaptureInstalled(run, frames, beforePackage, after.Package, omitted);
        WriteJson(Path.Combine(receipts, "renders.json"), rendersReceipt);

        foreach (var shot in shots)
        {
            AssertGates(shot);
        }
    }

    private static Dictionary<string, string> VerifyInputs(string root)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "output-manifest.json")));
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in document.RootElement.GetProperty("files").EnumerateObject())
        {
            var actual = Sha256(File.ReadAllBytes(Path.Combine(root, file.Name)));
            Assert.True(file.Value.GetString() == actual, $"Pinned input changed: {file.Name}");
            hashes[file.Name] = actual;
        }

        return hashes;
    }

    /// <summary>Imports and packages the Sedan inputs with the edge-cut fix, using the road widths "on" arguments.</summary>
    private static AfterBuild BuildAfter(string inputs, string run, StringBuilder log)
    {
        var payload = Path.Combine(run, "payload-after");
        var package = Path.Combine(run, "package-after");
        var import = RunCli(
            ["import", "--manifest", Path.Combine(inputs, "manifest-widths-on.json"), "--out", payload, "--imagery-cache", SedanEdgeStructuresProofFactAttribute.ImageryCache],
            log);
        var packageRun = RunCli(
            [
                "package",
                "--payload", payload,
                "--out", package,
                "--textures", Path.Combine(inputs, "textures-paved.json"),
                "--name", "sedan-showcase",
                "--water-source", WaterSource,
                "--bridge-source", BridgeSource,
                "--road-source", $"{RoadSource};{SidewalkSource}",
                "--road-template-attribute", TemplateAttribute,
                "--building-textures", SedanEdgeStructuresProofFactAttribute.BuildingMaterials,
                "--building-kit",
                "--terrain-overlay-source", OverlaySourceArgument,
                "--terrain-overlay-attribute", OverlayAttribute,
                "--road-width-scale-attribute", WidthScaleAttribute,
            ],
            log);
        return new AfterBuild(payload, package, packageRun.Output, import.Seconds, packageRun.Seconds);
    }

    private static CliRun RunCli(string[] arguments, StringBuilder log)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var start = Stopwatch.GetTimestamp();
        var exit = GeoImportCli.Run(arguments, output, error, CancellationToken.None);
        var seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {error}\n{output}");
        log.AppendLine($"### {Timestamp()} geoimport {string.Join(' ', arguments)} ({seconds.ToString("F2", CultureInfo.InvariantCulture)} s)");
        log.AppendLine(output.ToString());
        log.AppendLine(error.ToString());
        return new CliRun(output.ToString() + error, seconds);
    }

    /// <summary>
    /// The edge-cut fix writes only the ",\"edgeCut\":true\" members. Removing them from the after text
    /// must recover the before text exactly, and the flagged features are counted per source.
    /// </summary>
    private static PayloadGate PayloadGateOf(string before, string after)
    {
        var stripped = after.Replace(EdgeCutMember, string.Empty, StringComparison.Ordinal);
        Assert.True(string.Equals(before, stripped, StringComparison.Ordinal), "The after payload differs from the before payload in more than the edgeCut members.");

        var members = Regex.Matches(after, Regex.Escape(EdgeCutMember)).Count;
        var bySource = new SortedDictionary<string, int>(StringComparer.Ordinal);
        using (var document = JsonDocument.Parse(after))
        {
            foreach (var item in document.RootElement.GetProperty("features").GetProperty("items").EnumerateArray())
            {
                if (item.TryGetProperty("edgeCut", out var flag) && flag.GetBoolean())
                {
                    var source = item.GetProperty("sourceId").GetString()!;
                    bySource[source] = bySource.GetValueOrDefault(source) + 1;
                }
            }
        }

        Assert.Equal(members, bySource.Values.Sum());
        return new PayloadGate(members, bySource);
    }

    /// <summary>
    /// Only the building members and the manifest may change. Layers, vectors, retained data and every
    /// building texture other than provenance must stay byte-identical.
    /// </summary>
    private static string[] AssertPackageDelta(SortedDictionary<string, string> before, SortedDictionary<string, string> after)
    {
        Assert.Equal(before.Keys, after.Keys);
        var changed = Delta(before, after);
        Assert.All(changed, name => Assert.True(IsAllowedChange(name), $"Unexpected changed package member: {name}"));

        var mustMatch = before.Keys.Where(IsByteIdenticalRequired).ToArray();
        Assert.All(mustMatch, name => Assert.DoesNotContain(name, changed));
        return changed;
    }

    private static bool IsAllowedChange(string name) =>
        name is "manifest.json" or "buildings/buildings.json" or "buildings/structure.pbs" or "buildings/textures/provenance.json"
        || ChunkMember.IsMatch(name);

    private static bool IsByteIdenticalRequired(string name) =>
        name.StartsWith("layers/", StringComparison.Ordinal)
        || name.StartsWith("vectors/", StringComparison.Ordinal)
        || name.StartsWith("retained/", StringComparison.Ordinal)
        || (name.StartsWith("buildings/textures/", StringComparison.Ordinal) && name != "buildings/textures/provenance.json");

    /// <summary>Parses the omission notices from the after package output and checks each count against its line count.</summary>
    private static Census ReadCensus(string output)
    {
        var buildings = BuildingOmissionLine.Matches(output)
            .Select(match => new OmittedBuilding(
                match.Groups[1].Value,
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)))
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ToArray();
        var bridges = BridgeOmissionLine.Matches(output)
            .Select(match => match.Groups[1].Value)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(DiagnosticLines(output, BuildingOmittedCode).Length, buildings.Length);
        Assert.Equal(DiagnosticLines(output, BridgeOmittedCode).Length, bridges.Length);
        return new Census(buildings, bridges);
    }

    private static Dictionary<string, GeneratedBuilding> BuildingsById(MapInterchange model)
    {
        var buildings = model.Buildings?.Buildings ?? Array.Empty<GeneratedBuilding>();
        var byId = new Dictionary<string, GeneratedBuilding>(StringComparer.Ordinal);
        foreach (var building in buildings)
        {
            byId.Add($"{building.SourceId}/{building.FeatureId}", building);
        }

        return byId;
    }

    private static List<object> CompareKeptBuildings(Dictionary<string, GeneratedBuilding> before, Dictionary<string, GeneratedBuilding> after)
    {
        var changes = new List<object>();
        foreach (var id in after.Keys.Order(StringComparer.Ordinal))
        {
            Assert.True(before.ContainsKey(id), $"Kept building {id} is not in the before package.");
            var b = before[id];
            var a = after[id];
            Assert.Equal(b.RoofRule, a.RoofRule);
            Assert.Equal(b.MaterialVariant, a.MaterialVariant);
            Assert.Equal(b.SupportMinZ, a.SupportMinZ);
            Assert.Equal(b.SupportMaxZ, a.SupportMaxZ);
            Assert.Equal(b.BaseZ, a.BaseZ);
            Assert.Equal(b.Parts.Select(part => part.PartStableId).ToArray(), a.Parts.Select(part => part.PartStableId).ToArray());
            Assert.Equal(FootprintText(b), FootprintText(a));

            // A source height is fixed by the payload, so it and the eave it sets must not move.
            if (b.HeightSource == SourceAttributeHeightSource)
            {
                Assert.Equal(SourceAttributeHeightSource, a.HeightSource);
                Assert.Equal(b.HeightMeters, a.HeightMeters);
                Assert.Equal(b.EaveZ, a.EaveZ);
                continue;
            }

            // A median height may move when omitted buildings leave the height population; the eave follows it.
            Assert.Contains(a.HeightSource, MedianHeightSources);
            if (b.HeightMeters != a.HeightMeters || b.HeightSource != a.HeightSource)
            {
                changes.Add(new
                {
                    id,
                    before = b.HeightMeters,
                    after = a.HeightMeters,
                    heightSourceBefore = b.HeightSource,
                    heightSourceAfter = a.HeightSource,
                });
            }
        }

        return changes;
    }

    private static IReadOnlyList<PlacedObject> Objects(MapInterchange model) =>
        model.Objects?.Objects ?? Array.Empty<PlacedObject>();

    /// <summary>Asserts that the placed objects match pairwise and returns their counts by type.</summary>
    private static object ObjectsSummary(IReadOnlyList<PlacedObject> before, IReadOnlyList<PlacedObject> after)
    {
        var equal = before.Select(ObjectText).SequenceEqual(after.Select(ObjectText), StringComparer.Ordinal);
        Assert.Equal(before.Count, after.Count);
        Assert.True(equal, "Placed objects differ between the before and after packages.");

        var byType = before
            .GroupBy(placed => $"{placed.Type.Name}/{placed.RoadType.ToString(CultureInfo.InvariantCulture)}", StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return new { count = before.Count, equal, byTypeAndRoadType = byType };
    }

    private static string ObjectText(PlacedObject placed)
    {
        var properties = string.Join(",", placed.LegacyProperties
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}={pair.Value}"));
        return string.Join("|", new[]
        {
            placed.StableId,
            placed.X.Value.ToString("R", CultureInfo.InvariantCulture),
            placed.Y.Value.ToString("R", CultureInfo.InvariantCulture),
            placed.Z.Value.ToString("R", CultureInfo.InvariantCulture),
            placed.OrientationRadians.ToString("R", CultureInfo.InvariantCulture),
            placed.Type.Name,
            placed.RoadType.ToString(CultureInfo.InvariantCulture),
            properties,
        });
    }

    private static string FootprintText(GeneratedBuilding building) =>
        string.Join("#", building.Parts.Select(part => $"{part.PartStableId}={PolygonText(Assert.IsType<VectorPolygonGeometry>(part.Footprint))}"));

    private static string PolygonText(VectorPolygonGeometry polygon)
    {
        var rings = new[] { polygon.OuterRing }.Concat(polygon.InnerRings);
        return string.Join("|", rings.Select(ring => string.Join(";", ring.Positions.Select(position =>
            $"{position.X.ToString("R", CultureInfo.InvariantCulture)},{position.Y.ToString("R", CultureInfo.InvariantCulture)}"))));
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) FootprintBounds(GeneratedBuilding building)
    {
        var positions = building.Parts
            .SelectMany(part => Assert.IsType<VectorPolygonGeometry>(part.Footprint).OuterRing.Positions)
            .ToArray();
        return (
            positions.Min(position => position.X),
            positions.Min(position => position.Y),
            positions.Max(position => position.X),
            positions.Max(position => position.Y));
    }

    private static string EdgesOf((double MinX, double MinY, double MaxX, double MaxY) bounds)
    {
        var edges = new StringBuilder();
        if (Math.Abs(bounds.MaxY - MapSpan) <= EdgeTolerance)
        {
            edges.Append('N');
        }

        if (Math.Abs(bounds.MinY) <= EdgeTolerance)
        {
            edges.Append('S');
        }

        if (Math.Abs(bounds.MaxX - MapSpan) <= EdgeTolerance)
        {
            edges.Append('E');
        }

        if (Math.Abs(bounds.MinX) <= EdgeTolerance)
        {
            edges.Append('W');
        }

        return edges.ToString();
    }

    private static string[] DiagnosticLines(string output, string code) =>
        output.Split('\n').Where(line => line.Contains(code + ":", StringComparison.Ordinal)).Select(line => line.Trim()).ToArray();

    private static SortedDictionary<string, string> Members(string package) =>
        new(Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), path => Sha256(File.ReadAllBytes(path)), StringComparer.Ordinal),
            StringComparer.Ordinal);

    private static string FormatCounts(IEnumerable<KeyValuePair<string, int>> counts) =>
        string.Join(", ", counts.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));

    private static string[] Delta(SortedDictionary<string, string> before, SortedDictionary<string, string> after) =>
        before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Where(name => !before.TryGetValue(name, out var a) || !after.TryGetValue(name, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string Timestamp() =>
        DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    private static void AssertGates(ShotResult shot)
    {
        var name = shot.Shot.Name;
        var maskShare = shot.MaskPixels / (double)(FrameSize * FrameSize);
        Assert.Equal(ExpectedWaterTriggers, shot.WaterTriggers);
        Assert.True(shot.CameraMatches, $"{name}: the camera differs between the before and after captures.");
        Assert.True(
            shot.Difference.Changed >= shot.Shot.MinimumChangedPixels,
            $"{name}: changed only {shot.Difference.Changed} counted pixels (minimum {shot.Shot.MinimumChangedPixels}).");
        Assert.True(
            shot.Difference.OnMaskShare >= OnMaskShareFloor,
            $"{name}: only {shot.Difference.OnMaskShare:P2} of the changes lie on the omitted-structure mask (floor {OnMaskShareFloor:P0}).");
        Assert.True(maskShare <= MaximumMaskShare, $"{name}: the mask covers {maskShare:P2} of the frame (ceiling {MaximumMaskShare:P0}).");
        Assert.True(shot.Before.BrightShare >= MinimumBrightShare, $"{name}: before frame bright share {shot.Before.BrightShare:F4} is below {MinimumBrightShare}.");
        Assert.True(shot.After.BrightShare >= MinimumBrightShare, $"{name}: after frame bright share {shot.After.BrightShare:F4} is below {MinimumBrightShare}.");
    }

    private sealed record AfterBuild(string Payload, string Package, string Output, double ImportSeconds, double PackageSeconds);

    private sealed record CliRun(string Output, double Seconds);

    private sealed record PayloadGate(int Members, SortedDictionary<string, int> BySource);

    private sealed record OmittedBuilding(string Id, int Cut, int Total);

    private sealed record Census(OmittedBuilding[] Buildings, string[] Bridges);
}
