using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1156 installed proof. Packages the Sedan inputs without and with the road width scale opt-in,
/// gates that the opt-out package equals the accepted WP1151 package byte for byte, that the opt-in
/// only adds width scales to the paved road objects and swaps the sidewalks for the re-derived ones,
/// then captures old-versus-new frames in the installed game (capture half). Writes only into the
/// fresh run directory.
/// </summary>
internal static partial class SedanRoadWidthsProofFlow
{
    private const string WaterSource = "sedan-proof-water";
    private const string BridgeSource = "sedan-proof-bridges";
    private const string RoadSource = "sedan-proof-roads";
    private const string SidewalkSource = "sedan-proof-sidewalks";
    private const string TemplateAttribute = "roadTemplate";
    private const string WidthScaleAttribute = "roadWidthScale";
    private const string PavedTemplate = "TwoLaneDarkDotted";
    private const string SidewalkTemplate = "Sidewalk";
    private const string OverlaySourceArgument = "sedan-proof-parking;sedan-proof-pedestrian";
    private const string OverlayAttribute = "terrainOverlay";

    /// <summary>Tolerance for matching a placed sidewalk endpoint to an inventory point, in game units.</summary>
    private const float InventoryTolerance = 0.05f;

    /// <summary>Lowest accepted clearance between drawn sidewalk and roadway ribbons in game units. The inputs trim 1 cm inside the touching distance.</summary>
    private const float ClearanceFloor = -0.05f;

    private const float SampleSpacing = 0.5f;

    private const double MetersPerGameUnit = 0.3048;

    /// <summary>RoadWidthInTexture per template: the engine draws RoadWidth x this fraction. The paved value is checked against road-widths.json and every value against the runtime networks.</summary>
    private static readonly Dictionary<string, float> DrawnFraction = new(StringComparer.Ordinal)
    {
        [PavedTemplate] = 0.9f,
        ["DirtPath1"] = 0.95f,
        ["Sidewalk"] = 0.9f,
    };

    /// <summary>The only package members the width opt-in may rewrite.</summary>
    private static readonly string[] AllowedChangedMembers = ["manifest.json", "vectors/vector-features.json"];

    public static void Run()
    {
        var inputs = SedanRoadWidthsProofFactAttribute.InputsRoot;
        var frozen = SedanRoadWidthsProofFactAttribute.FrozenOffPackage;
        var run = Environment.GetEnvironmentVariable(SedanRoadWidthsProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        Assert.True(Directory.Exists(frozen), $"Frozen package not found: {frozen}");

        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(inputs);
        var widths = ReadWidths(inputs);
        var inventory = ReadInventory(inputs);

        var log = new StringBuilder();
        var off = BuildPackage(inputs, run, "off", "manifest-widths-off.json", [], log);
        var on = BuildPackage(inputs, run, "on", "manifest-widths-on.json", ["--road-width-scale-attribute", WidthScaleAttribute], log);
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), log.ToString());

        Assert.DoesNotContain("GEO-PKG-034", off.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("GEO-PKG-034", on.Output, StringComparison.Ordinal);
        var frozenMembers = Members(frozen);
        var offMembers = Members(off.Package);
        var offDelta = Delta(frozenMembers, offMembers);
        Assert.True(offDelta.Length == 0, $"The opt-out package differs from the accepted WP1151 package in: {string.Join(", ", offDelta)}.");
        var delta = AssertPackageDelta(offMembers, Members(on.Package));

        var offObjects = new PackageReader(off.Package).Read().Objects!.Objects;
        var onObjects = new PackageReader(on.Package).Read().Objects!.Objects;
        var roadways = AssertRoadwaysScaled(offObjects, onObjects, widths);
        var offSegments = Segments(offObjects);
        var onSegments = Segments(onObjects);
        var sidewalks = onSegments.Where(segment => segment.Template == SidewalkTemplate).ToArray();
        var origin = ReadPayloadOrigin(on.Payload);
        var agreement = Agreement(inventory, sidewalks, origin);
        Assert.True(agreement.Unmatched == 0, $"{agreement.Unmatched} inventory segment(s) match no placed Sidewalk segment.");
        Assert.Equal(inventory.EmittedSegments, agreement.Matched);
        Assert.Equal(inventory.EmittedSegments, sidewalks.Length);

        var onRoadways = onSegments.Where(segment => segment.Template != SidewalkTemplate).ToArray();
        var clearance = MinimumClearance(sidewalks, onRoadways);
        Assert.True(clearance.Minimum >= ClearanceFloor,
            $"Sidewalk {clearance.SidewalkStableId} comes within {clearance.Minimum} units of {clearance.RoadwayStableId} (floor {ClearanceFloor}).");

        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = inputHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new { path = Path.Combine(inputs, pair.Key), sha256 = pair.Value }),
            commandSeconds = new { importOff = off.ImportSeconds, packageOff = off.PackageSeconds, importOn = on.ImportSeconds, packageOn = on.PackageSeconds },
            frozen = Path.GetFullPath(frozen),
            off = Path.GetFullPath(off.Package),
            on = Path.GetFullPath(on.Package),
            offMatchesFrozen = new { members = frozenMembers.Count, differing = offDelta },
            emitted = new { off = EmittedLine(off.Output), on = EmittedLine(on.Output) },
            delta,
            objects = new { off = offObjects.Count, on = onObjects.Count },
            roadways,
            segments = new { off = CountByTemplate(offSegments), on = CountByTemplate(onSegments) },
            sidewalks = new { inventory = inventory.EmittedSegments, matched = agreement.Matched, unmatched = agreement.Unmatched },
            clearance = new
            {
                samples = clearance.Samples,
                minimum = clearance.Minimum,
                floor = ClearanceFloor,
                pair = new { sidewalk = clearance.SidewalkStableId, roadway = clearance.RoadwayStableId },
            },
        });

        var renders = CaptureInstalled(run, frames, off.Package, on.Package, widths, offSegments, onSegments);
        WriteJson(Path.Combine(receipts, "renders.json"), renders);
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

    /// <summary>Scale per paved troncon and the band table, from road-widths.json.</summary>
    private static WidthTable ReadWidths(string root)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "road-widths.json")));
        var rules = document.RootElement.GetProperty("rules");
        Assert.Equal(WidthScaleAttribute, rules.GetProperty("widthScaleAttribute").GetString());
        var ini = rules.GetProperty("pavedTemplateRoadsIni");
        Assert.Equal(LegacyRoadWidths.Units[PavedTemplate], (float)ini.GetProperty("RoadWidth").GetDouble());
        var bands = rules.GetProperty("bands").EnumerateArray()
            .Select(band => new WidthBand(
                band.GetProperty("name").GetString()!,
                float.Parse(band.GetProperty("scale").GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture),
                band.GetProperty("renderedWidthMeters").GetDouble()))
            .ToArray();
        var scales = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var troncon in document.RootElement.GetProperty("troncons").EnumerateArray())
        {
            if (troncon.GetProperty("template").GetString() == PavedTemplate)
            {
                scales[troncon.GetProperty("cleabs").GetString()!] = float.Parse(troncon.GetProperty("scale").GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        Assert.NotEmpty(scales);
        Assert.All(scales.Values, scale => Assert.Contains(scale, bands.Select(band => band.Scale)));
        Assert.Equal(DrawnFraction[PavedTemplate], (float)ini.GetProperty("RoadWidthInTexture").GetDouble());
        return new WidthTable(scales, bands, (float)ini.GetProperty("RoadWidthInTexture").GetDouble());
    }

    private static Inventory ReadInventory(string root)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "sidewalk-inventory.json")));
        var emitted = document.RootElement.GetProperty("counts").GetProperty("emitted");
        var polylines = document.RootElement.GetProperty("polylines").EnumerateArray()
            .Select(polyline => polyline.GetProperty("points").EnumerateArray()
                .Select(point => new Vector2d(point[0].GetDouble(), point[1].GetDouble()))
                .ToArray())
            .ToArray();
        return new Inventory(polylines, emitted.GetProperty("segments").GetInt32());
    }

    private static PackageBuild BuildPackage(string inputs, string run, string name, string manifest, string[] extra, StringBuilder log)
    {
        var payload = Path.Combine(run, $"payload-{name}");
        var package = Path.Combine(run, $"package-{name}");
        var import = RunCli(["import", "--manifest", Path.Combine(inputs, manifest), "--out", payload, "--imagery-cache", SedanRoadWidthsProofFactAttribute.ImageryCache], log);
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
                "--building-textures", SedanRoadWidthsProofFactAttribute.BuildingMaterials,
                "--building-kit",
                "--terrain-overlay-source", OverlaySourceArgument,
                "--terrain-overlay-attribute", OverlayAttribute,
                .. extra,
            ],
            log);
        return new PackageBuild(payload, package, packageRun.Output, import.Seconds, packageRun.Seconds);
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

    private static string EmittedLine(string output)
    {
        var line = output.Split('\n').FirstOrDefault(candidate => candidate.Contains("GEO-PKG-033", StringComparison.Ordinal));
        Assert.NotNull(line);
        return line!.Trim();
    }

    private static string[] AssertPackageDelta(SortedDictionary<string, string> before, SortedDictionary<string, string> after)
    {
        Assert.Equal(before.Keys, after.Keys);
        var changed = Delta(before, after);
        Assert.NotEmpty(changed);
        Assert.All(changed, name => Assert.Contains(name, AllowedChangedMembers));
        return changed;
    }

    /// <summary>
    /// The roadway objects (everything but sidewalks) keep their order, identity and position; paved
    /// ones gain exactly their troncon's width scale and every other object stays without properties.
    /// </summary>
    private static object AssertRoadwaysScaled(IReadOnlyList<PlacedObject> off, IReadOnlyList<PlacedObject> on, WidthTable widths)
    {
        var offRoadways = off.Where(placed => placed.Type.Name != SidewalkTemplate).ToArray();
        var onRoadways = on.Where(placed => placed.Type.Name != SidewalkTemplate).ToArray();
        Assert.Equal(offRoadways.Length, onRoadways.Length);
        var scaledByBand = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var unscaled = 0;
        for (var index = 0; index < offRoadways.Length; index++)
        {
            var before = offRoadways[index];
            var after = onRoadways[index];
            var same = before.StableId == after.StableId && before.Type.Name == after.Type.Name
                && before.X.Value == after.X.Value && before.Y.Value == after.Y.Value && before.Z.Value == after.Z.Value
                && before.RoadType == after.RoadType;
            Assert.True(same, $"Roadway object {index} changed from {before.StableId} to {after.StableId}.");
            Assert.Equal(before.LegacyProperties, after.LegacyProperties.Where(pair => pair.Key != WidthScaleAttribute));

            var isRoad = (after.RoadType & (uint)RoadType.PrimaryType) is (uint)RoadType.Start or (uint)RoadType.End;
            if (isRoad && after.Type.Name == PavedTemplate)
            {
                var cleabs = Cleabs(after.StableId);
                Assert.True(widths.Scales.TryGetValue(cleabs, out var expected), $"{after.StableId}: troncon {cleabs} is not in road-widths.json.");
                var actual = Assert.IsType<MapPropertyValue.RealValue>(after.LegacyProperties[WidthScaleAttribute]).Value;
                Assert.True(actual == expected, $"{after.StableId}: width scale {actual}, expected {expected}.");
                var band = widths.Bands.Single(candidate => candidate.Scale == expected).Name;
                scaledByBand[band] = scaledByBand.GetValueOrDefault(band) + 1;
            }
            else
            {
                Assert.False(after.LegacyProperties.ContainsKey(WidthScaleAttribute), $"{after.StableId} ({after.Type.Name}) carries a width scale.");
                unscaled++;
            }
        }

        return new { roadwayObjects = onRoadways.Length, scaledObjectsByBand = scaledByBand, unscaledObjects = unscaled };
    }

    /// <summary>Road object StableIds read <c>Road_{cleabs}/{source}/{cleabs}#{part}_{index}_{Start|End}</c>.</summary>
    private static string Cleabs(string stableId)
    {
        Assert.StartsWith("Road_", stableId, StringComparison.Ordinal);
        var slash = stableId.IndexOf('/', StringComparison.Ordinal);
        Assert.True(slash > 5, $"Unexpected road StableId: {stableId}");
        return stableId[5..slash];
    }

    private static Segment[] Segments(IReadOnlyList<PlacedObject> objects)
    {
        var segments = new List<Segment>();
        var runs = new List<(string Line, bool StartCap, bool EndCap)>();
        for (var index = 0; index < objects.Count; index++)
        {
            if ((objects[index].RoadType & (uint)RoadType.PrimaryType) != (uint)RoadType.Start)
            {
                Assert.NotEqual((uint)RoadType.End, objects[index].RoadType & (uint)RoadType.PrimaryType);
                continue;
            }

            var start = objects[index];
            var end = objects[++index];
            Assert.Equal((uint)RoadType.End, end.RoadType & (uint)RoadType.PrimaryType);
            Assert.Equal(start.Type.Name, end.Type.Name);
            runs.Add((RoadLineKey(start.StableId), (start.RoadType & (uint)RoadType.EndCap) != 0, (end.RoadType & (uint)RoadType.EndCap) != 0));
            var scale = start.LegacyProperties.TryGetValue(WidthScaleAttribute, out var value)
                ? ((MapPropertyValue.RealValue)value).Value
                : 1f;
            segments.Add(new Segment(
                start.Type.Name,
                start.StableId,
                new Vector2((float)start.X.Value, (float)start.Y.Value),
                new Vector2((float)end.X.Value, (float)end.Y.Value),
                LegacyRoadWidths.Units[start.Type.Name] * scale,
                LegacyRoadWidths.Units[start.Type.Name] * scale * DrawnFraction[start.Type.Name]));
        }

        AssertEndCapOnLineTerminals(runs);
        return segments.ToArray();
    }

    /// <summary>EndCap marks only the first Start and the last End of each line, including map-edge cuts.</summary>
    private static void AssertEndCapOnLineTerminals(IReadOnlyList<(string Line, bool StartCap, bool EndCap)> runs)
    {
        for (var index = 0; index < runs.Count; index++)
        {
            var run = runs[index];
            Assert.Equal(index == 0 || runs[index - 1].Line != run.Line, run.StartCap);
            Assert.Equal(index == runs.Count - 1 || runs[index + 1].Line != run.Line, run.EndCap);
        }
    }

    /// <summary>Line identity: the StableId without its trailing <c>_{index}_{Start|End}</c>.</summary>
    private static string RoadLineKey(string stableId)
    {
        var withoutEnd = stableId[..stableId.LastIndexOf('_')];
        return withoutEnd[..withoutEnd.LastIndexOf('_')];
    }

    private static Dictionary<string, int> CountByTemplate(Segment[] segments) =>
        segments.GroupBy(segment => segment.RoadWidth == LegacyRoadWidths.Units[segment.Template]
                ? segment.Template
                : $"{segment.Template} RoadWidth {segment.RoadWidth.ToString("0.###", CultureInfo.InvariantCulture)}", StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    private static PayloadOrigin ReadPayloadOrigin(string payload)
    {
        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payload, diagnostics);
        Assert.NotNull(reader);
        Assert.False(diagnostics.HasErrors, string.Join(Environment.NewLine, diagnostics.Items.Select(item => item.Message)));
        var transform = reader!.Metadata.Grid.Transform;
        Assert.Equal(MetersPerGameUnit, transform.MetersPerGameUnit, 9);
        return new PayloadOrigin(transform.OriginEastingNorthing, transform.MetersPerGameUnit);
    }

    private static InventoryAgreement Agreement(Inventory inventory, Segment[] sidewalks, PayloadOrigin origin)
    {
        var used = new bool[sidewalks.Length];
        var segments = 0;
        var unmatched = 0;
        foreach (var polyline in inventory.Polylines)
        {
            for (var index = 0; index + 1 < polyline.Length; index++)
            {
                segments++;
                var start = ToGameUnits(polyline[index], origin);
                var end = ToGameUnits(polyline[index + 1], origin);
                var match = Array.FindIndex(sidewalks, candidate =>
                    (Near(candidate.Start, start) && Near(candidate.End, end)) || (Near(candidate.Start, end) && Near(candidate.End, start)));
                while (match >= 0 && used[match])
                {
                    var next = Array.FindIndex(sidewalks, match + 1, candidate =>
                        (Near(candidate.Start, start) && Near(candidate.End, end)) || (Near(candidate.Start, end) && Near(candidate.End, start)));
                    match = next;
                }

                if (match < 0)
                {
                    unmatched++;
                    continue;
                }

                used[match] = true;
            }
        }

        return new InventoryAgreement(segments - unmatched, unmatched);
    }

    private static Vector2 ToGameUnits(Vector2d point, PayloadOrigin origin) =>
        new((float)((point.X - origin.Origin.X) / origin.MetersPerGameUnit), (float)((point.Y - origin.Origin.Y) / origin.MetersPerGameUnit));

    private static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) <= InventoryTolerance;

    /// <summary>Minimum clearance over every sidewalk sample and every roadway segment, both at their drawn widths.</summary>
    private static Clearance MinimumClearance(Segment[] sidewalks, Segment[] roadways)
    {
        var minimum = float.PositiveInfinity;
        var roadwayStableId = string.Empty;
        var sidewalkStableId = string.Empty;
        long samples = 0;
        foreach (var sidewalk in sidewalks)
        {
            foreach (var point in SamplePoints(sidewalk))
            {
                samples++;
                foreach (var road in roadways)
                {
                    var clearance = DistanceToSegment(point, road.Start, road.End) - ((road.DrawnWidth + sidewalk.DrawnWidth) / 2f);
                    if (clearance < minimum)
                    {
                        minimum = clearance;
                        roadwayStableId = road.StableId;
                        sidewalkStableId = sidewalk.StableId;
                    }
                }
            }
        }

        return new Clearance(samples, minimum, roadwayStableId, sidewalkStableId);
    }

    private static IEnumerable<Vector2> SamplePoints(Segment segment)
    {
        var length = Vector2.Distance(segment.Start, segment.End);
        var along = length == 0f ? Vector2.Zero : (segment.End - segment.Start) / length;
        for (var distance = 0f; distance < length; distance += SampleSpacing)
        {
            yield return segment.Start + (along * distance);
        }

        yield return segment.End;
    }

    private static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var lengthSquared = Vector2.Dot(ab, ab);
        var t = lengthSquared == 0f ? 0f : Math.Clamp(Vector2.Dot(point - a, ab) / lengthSquared, 0f, 1f);
        return Vector2.Distance(point, a + (ab * t));
    }

    private static string[] Delta(SortedDictionary<string, string> before, SortedDictionary<string, string> after) =>
        before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Where(name => !before.TryGetValue(name, out var a) || !after.TryGetValue(name, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static SortedDictionary<string, string> Members(string package) =>
        new(Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), path => Sha256(File.ReadAllBytes(path)), StringComparer.Ordinal),
            StringComparer.Ordinal);

    private static string Timestamp() =>
        DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    private sealed record WidthBand(string Name, float Scale, double RenderedWidthMeters);

    private sealed record WidthTable(Dictionary<string, float> Scales, WidthBand[] Bands, float RoadWidthInTexture);

    private sealed record Inventory(Vector2d[][] Polylines, int EmittedSegments);

    private sealed record InventoryAgreement(int Matched, int Unmatched);

    /// <summary>A placed road segment; <c>RoadWidth</c> is the template RoadWidth in legacy units times its width scale, <c>DrawnWidth</c> that times RoadWidthInTexture.</summary>
    private sealed record Segment(string Template, string StableId, Vector2 Start, Vector2 End, float RoadWidth, float DrawnWidth);

    private sealed record Clearance(long Samples, float Minimum, string RoadwayStableId, string SidewalkStableId);

    private sealed record PayloadOrigin(Vector2d Origin, double MetersPerGameUnit);

    private sealed record CliRun(string Output, double Seconds);

    private sealed record PackageBuild(string Payload, string Package, string Output, double ImportSeconds, double PackageSeconds);
}
