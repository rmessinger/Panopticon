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
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Projection;
using Panopticon.Geospatial.Readers;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1151 installed proof. Packages the Sedan derived inputs with the sidewalk opt-in next to the
/// frozen building kit and paved areas package, gates that the opt-in adds only placed Sidewalk road
/// objects matching the derived inventory and clear of roadways, buildings and water, then captures
/// before/after frames in the installed game (see <see cref="SedanSidewalksProofFlow"/> capture half).
/// Writes only into the fresh run directory.
/// </summary>
internal static partial class SedanSidewalksProofFlow
{
    private const string WaterSource = "sedan-proof-water";
    private const string BridgeSource = "sedan-proof-bridges";
    private const string RoadSource = "sedan-proof-roads";
    private const string SidewalkSource = "sedan-proof-sidewalks";
    private const string TemplateAttribute = "roadTemplate";
    private const string SidewalkTemplate = "Sidewalk";
    private const string OverlaySourceArgument = "sedan-proof-parking;sedan-proof-pedestrian";
    private const string OverlayAttribute = "terrainOverlay";

    /// <summary>UTM zone 31N: the projected CRS of the Sedan payloads and polygon sources.</summary>
    private const int ProjectedEpsg = 32631;

    /// <summary>Tolerance for matching a placed sidewalk endpoint to an inventory point, in game units.</summary>
    private const float InventoryTolerance = 0.05f;

    /// <summary>Lowest accepted sidewalk-to-roadway clearance in game units. The inputs trim 1 cm inside the touching distance.</summary>
    private const float ClearanceFloor = -0.05f;

    /// <summary>Spacing of the centreline samples taken along each sidewalk, in game units.</summary>
    private const float SampleSpacing = 0.5f;

    private static readonly string[] MeasuredTemplates = ["TwoLaneDarkDotted", "DirtPath1", SidewalkTemplate];

    private static readonly string[] BeforeTemplates = ["DirtPath1", "TwoLaneDarkDotted"];

    /// <summary>The only package members the sidewalk opt-in may rewrite.</summary>
    private static readonly string[] AllowedChangedMembers = ["manifest.json", "vectors/vector-features.json"];

    public static void Run()
    {
        var inputs = SedanSidewalksProofFactAttribute.InputsRoot;
        var before = SedanSidewalksProofFactAttribute.BeforePackage;
        var run = Environment.GetEnvironmentVariable(SedanSidewalksProofFactAttribute.OutputVariable)!.Trim();
        var intersection = ParseIntersection(Environment.GetEnvironmentVariable(SedanSidewalksProofFactAttribute.IntersectionVariable));
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        Assert.True(Directory.Exists(before), $"Before package not found: {before}");
        Assert.True(Directory.Exists(SedanSidewalksProofFactAttribute.BuildingMaterials), $"Building materials directory not found: {SedanSidewalksProofFactAttribute.BuildingMaterials}");

        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(inputs);
        var inventory = ReadInventory(inputs);

        var log = new StringBuilder();
        var payload = Path.Combine(run, "payload-sidewalks");
        var after = Path.Combine(run, "package-sidewalks");
        var import = RunCli(["import", "--manifest", Path.Combine(inputs, "manifest-sidewalks.json"), "--out", payload, "--imagery-cache", SedanSidewalksProofFactAttribute.ImageryCache], log);
        var package = RunCli(
            [
                "package",
                "--payload", payload,
                "--out", after,
                "--textures", Path.Combine(inputs, "textures-paved.json"),
                "--name", "sedan-showcase",
                "--water-source", WaterSource,
                "--bridge-source", BridgeSource,
                "--road-source", $"{RoadSource};{SidewalkSource}",
                "--road-template-attribute", TemplateAttribute,
                "--building-textures", SedanSidewalksProofFactAttribute.BuildingMaterials,
                "--building-kit",
                "--terrain-overlay-source", OverlaySourceArgument,
                "--terrain-overlay-attribute", OverlayAttribute,
            ],
            log);
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), log.ToString());

        Assert.DoesNotContain("GEO-PKG-034", package.Output, StringComparison.Ordinal);
        var emittedLine = EmittedLine(package.Output);
        var emitted = TemplateCounts(emittedLine);
        Assert.True(emitted.GetValueOrDefault(SidewalkTemplate) == inventory.EmittedSegments && emitted.ContainsKey(SidewalkTemplate),
            $"GEO-PKG-033 reports Sidewalk {emitted.GetValueOrDefault(SidewalkTemplate)}; the inventory emits {inventory.EmittedSegments}.");

        var delta = AssertPackageDelta(Members(before), Members(after));

        var beforeObjects = new PackageReader(before).Read().Objects!.Objects;
        var afterObjects = new PackageReader(after).Read().Objects!.Objects;
        var appended = AssertAppendedOnly(beforeObjects, afterObjects, inventory.EmittedSegments);

        var beforeSegments = Segments(beforeObjects);
        var afterSegments = Segments(afterObjects);
        var beforeCounts = CountByTemplate(beforeSegments);
        var afterCounts = CountByTemplate(afterSegments);
        AssertSegmentCounts(beforeCounts, afterCounts, inventory.EmittedSegments);

        var sidewalks = afterSegments.Where(segment => segment.Template == SidewalkTemplate).ToArray();
        var roadways = afterSegments.Where(segment => segment.Template != SidewalkTemplate).ToArray();
        var origin = ReadPayloadOrigin(payload);
        var agreement = Agreement(inventory, sidewalks, origin);
        AssertAgreement(agreement, inventory);

        var clearance = MinimumClearance(sidewalks, roadways);
        Assert.True(clearance.Minimum >= ClearanceFloor,
            $"Sidewalk {clearance.SidewalkStableId} comes within {clearance.Minimum} units of {clearance.RoadwayTemplate} (floor {ClearanceFloor}).");
        var footprints = FootprintCounts(sidewalks, origin, Path.Combine(inputs, "prepared", "sedan-proof-buildings.kml"), Path.Combine(inputs, "prepared", "sedan-proof-water.kml"));
        Assert.True(footprints.BuildingsInside == 0, $"{footprints.BuildingsInside} sidewalk samples lie inside a building footprint.");
        Assert.True(footprints.WaterInside == 0, $"{footprints.WaterInside} sidewalk samples lie inside a water footprint.");

        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = inputHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new { path = Path.Combine(inputs, pair.Key), sha256 = pair.Value }),
            commandSeconds = new { import = import.Seconds, package = package.Seconds },
            before = Path.GetFullPath(before),
            after = Path.GetFullPath(after),
            emittedLine,
            delta,
            objects = new { before = beforeObjects.Count, after = afterObjects.Count, appended = appended.Length },
            segments = new { before = beforeCounts, after = afterCounts },
            inventory = new
            {
                segments = inventory.EmittedSegments,
                matched = agreement.Matched,
                unmatched = agreement.Unmatched,
                matchedBySource = agreement.MatchedBySource,
            },
            geometry = new
            {
                samples = clearance.Samples,
                minimumClearance = clearance.Minimum,
                pair = new { roadwayTemplate = clearance.RoadwayTemplate, sidewalkStableId = clearance.SidewalkStableId },
                floor = ClearanceFloor,
                footprintSamples = footprints.Samples,
                buildingsInside = footprints.BuildingsInside,
                waterInside = footprints.WaterInside,
            },
        });

        var renders = CaptureInstalled(run, frames, before, after, sidewalks, intersection);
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

    private static Inventory ReadInventory(string root)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "sidewalk-inventory.json")));
        var rules = document.RootElement.GetProperty("rules");
        Assert.Equal(SidewalkTemplate, rules.GetProperty("sidewalkTemplate").GetString());
        var widths = rules.GetProperty("templateWidths");
        foreach (var name in MeasuredTemplates)
        {
            Assert.Equal(LegacyRoadWidths.Units[name], (float)widths.GetProperty(name).GetProperty("gameUnits").GetDouble());
        }

        var emitted = document.RootElement.GetProperty("counts").GetProperty("emitted");
        var bySource = emitted.GetProperty("bySource").EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetProperty("segments").GetInt32(), StringComparer.Ordinal);
        var polylines = document.RootElement.GetProperty("polylines").EnumerateArray().Select(ReadPolyline).ToArray();
        return new Inventory(polylines, emitted.GetProperty("segments").GetInt32(), bySource);
    }

    private static InventoryPolyline ReadPolyline(JsonElement polyline)
    {
        var points = polyline.GetProperty("points").EnumerateArray()
            .Select(point => new Vector2d(point[0].GetDouble(), point[1].GetDouble()))
            .ToArray();
        return new InventoryPolyline(polyline.GetProperty("id").GetString()!, polyline.GetProperty("source").GetString()!, points);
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

    /// <summary>Parses the <c>(name count, ...)</c> list of the GEO-PKG-033 line into a set keyed by template name.</summary>
    private static Dictionary<string, int> TemplateCounts(string line)
    {
        var open = line.LastIndexOf('(');
        var close = line.LastIndexOf(')');
        Assert.True(open >= 0 && close > open, $"GEO-PKG-033 line has no per-template counts: {line}");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in line[(open + 1)..close].Split(','))
        {
            var text = entry.Trim();
            var space = text.LastIndexOf(' ');
            Assert.True(space > 0, $"Unparsable GEO-PKG-033 entry: '{text}'.");
            counts[text[..space]] = int.Parse(text[(space + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        return counts;
    }

    private static string[] AssertPackageDelta(SortedDictionary<string, string> before, SortedDictionary<string, string> after)
    {
        Assert.Empty(after.Keys.Except(before.Keys, StringComparer.Ordinal));
        Assert.Empty(before.Keys.Except(after.Keys, StringComparer.Ordinal));
        var changed = Delta(before, after);
        Assert.NotEmpty(changed);
        foreach (var name in changed)
        {
            Assert.Contains(name, AllowedChangedMembers);
        }

        return changed;
    }

    /// <summary>The after object list must start with the before list unchanged, followed by exactly the sidewalk Start/End pairs.</summary>
    private static PlacedObject[] AssertAppendedOnly(IReadOnlyList<PlacedObject> before, IReadOnlyList<PlacedObject> after, int emitted)
    {
        Assert.Equal(before.Count + (2 * emitted), after.Count);
        for (var index = 0; index < before.Count; index++)
        {
            AssertSameObject(before[index], after[index], index);
        }

        var appended = after.Skip(before.Count).ToArray();
        Assert.All(appended, placed => Assert.Equal(SidewalkTemplate, placed.Type.Name));
        Assert.All(appended, placed => Assert.True((placed.RoadType & (uint)RoadType.PrimaryType) is (uint)RoadType.Start or (uint)RoadType.End));
        return appended;
    }

    private static void AssertSameObject(PlacedObject before, PlacedObject after, int index)
    {
        var same = before.StableId == after.StableId
            && before.Type.Name == after.Type.Name
            && before.X.Value == after.X.Value
            && before.Y.Value == after.Y.Value
            && before.Z.Value == after.Z.Value;
        Assert.True(same, $"Object {index} changed from {before.StableId} to {after.StableId}.");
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
            Assert.Equal(0d, start.Z.Value);
            Assert.Equal(0d, end.Z.Value);
            runs.Add((RoadLineKey(start.StableId), (start.RoadType & (uint)RoadType.EndCap) != 0, (end.RoadType & (uint)RoadType.EndCap) != 0));
            segments.Add(new Segment(
                start.Type.Name,
                start.StableId,
                new Vector2((float)start.X.Value, (float)start.Y.Value),
                new Vector2((float)end.X.Value, (float)end.Y.Value)));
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
        segments.GroupBy(segment => segment.Template, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    private static void AssertSegmentCounts(Dictionary<string, int> before, Dictionary<string, int> after, int emitted)
    {
        Assert.False(before.ContainsKey(SidewalkTemplate), "The before package already places sidewalks.");
        Assert.Equal(BeforeTemplates.Order(StringComparer.Ordinal), before.Keys.Order(StringComparer.Ordinal));
        foreach (var (template, count) in before)
        {
            Assert.Equal(count, after.GetValueOrDefault(template));
        }

        Assert.Equal(before.Count + 1, after.Count);
        Assert.Equal(emitted, after.GetValueOrDefault(SidewalkTemplate));
    }

    private static PayloadOrigin ReadPayloadOrigin(string payload)
    {
        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payload, diagnostics);
        Assert.NotNull(reader);
        Assert.False(diagnostics.HasErrors, string.Join(Environment.NewLine, diagnostics.Items.Select(item => item.Message)));
        var transform = reader!.Metadata.Grid.Transform;
        return new PayloadOrigin(transform.OriginEastingNorthing, transform.MetersPerGameUnit);
    }

    /// <summary>Each consecutive inventory point pair must match one unused placed sidewalk segment, in either orientation.</summary>
    private static InventoryAgreement Agreement(Inventory inventory, Segment[] sidewalks, PayloadOrigin origin)
    {
        var used = new bool[sidewalks.Length];
        var matchedBySource = new Dictionary<string, int>(StringComparer.Ordinal);
        var segments = 0;
        var unmatched = 0;
        foreach (var polyline in inventory.Polylines)
        {
            for (var index = 0; index + 1 < polyline.Points.Length; index++)
            {
                segments++;
                var start = ToGameUnits(polyline.Points[index], origin);
                var end = ToGameUnits(polyline.Points[index + 1], origin);
                var match = FindUnused(sidewalks, used, start, end);
                if (match < 0)
                {
                    unmatched++;
                    continue;
                }

                used[match] = true;
                matchedBySource[polyline.Source] = matchedBySource.GetValueOrDefault(polyline.Source) + 1;
            }
        }

        return new InventoryAgreement(segments - unmatched, unmatched, matchedBySource);
    }

    private static Vector2 ToGameUnits(Vector2d point, PayloadOrigin origin) =>
        new((float)((point.X - origin.Origin.X) / origin.MetersPerGameUnit), (float)((point.Y - origin.Origin.Y) / origin.MetersPerGameUnit));

    private static int FindUnused(Segment[] sidewalks, bool[] used, Vector2 start, Vector2 end)
    {
        for (var index = 0; index < sidewalks.Length; index++)
        {
            if (used[index])
            {
                continue;
            }

            var segment = sidewalks[index];
            var forward = Near(segment.Start, start) && Near(segment.End, end);
            var reversed = Near(segment.Start, end) && Near(segment.End, start);
            if (forward || reversed)
            {
                return index;
            }
        }

        return -1;
    }

    private static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) <= InventoryTolerance;

    private static void AssertAgreement(InventoryAgreement agreement, Inventory inventory)
    {
        Assert.True(agreement.Unmatched == 0, $"{agreement.Unmatched} inventory segment(s) match no placed Sidewalk segment.");
        Assert.Equal(inventory.EmittedSegments, agreement.Matched);
        var sources = inventory.EmittedBySource.Keys.Union(agreement.MatchedBySource.Keys, StringComparer.Ordinal);
        foreach (var source in sources)
        {
            Assert.Equal(inventory.EmittedBySource.GetValueOrDefault(source), agreement.MatchedBySource.GetValueOrDefault(source));
        }
    }

    /// <summary>Minimum clearance over every sidewalk sample and every roadway segment, with the pair that attains it.</summary>
    private static Clearance MinimumClearance(Segment[] sidewalks, Segment[] roadways)
    {
        var minimum = float.PositiveInfinity;
        var roadwayTemplate = string.Empty;
        var sidewalkStableId = string.Empty;
        long samples = 0;
        foreach (var sidewalk in sidewalks)
        {
            foreach (var point in SamplePoints(sidewalk))
            {
                samples++;
                foreach (var road in roadways)
                {
                    var halfWidths = (LegacyRoadWidths.Units[road.Template] + LegacyRoadWidths.Units[SidewalkTemplate]) / 2f;
                    var clearance = DistanceToSegment(point, road.Start, road.End) - halfWidths;
                    if (clearance < minimum)
                    {
                        minimum = clearance;
                        roadwayTemplate = road.Template;
                        sidewalkStableId = sidewalk.StableId;
                    }
                }
            }
        }

        return new Clearance(samples, minimum, roadwayTemplate, sidewalkStableId);
    }

    /// <summary>Samples every <see cref="SampleSpacing"/> units along the centreline, plus both end points.</summary>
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

    private static Footprints FootprintCounts(Segment[] sidewalks, PayloadOrigin origin, string buildingsKml, string waterKml)
    {
        var buildings = LoadPolygons(buildingsKml);
        var water = LoadPolygons(waterKml);
        long samples = 0;
        long buildingsInside = 0;
        long waterInside = 0;
        foreach (var sidewalk in sidewalks)
        {
            foreach (var point in SamplePoints(sidewalk))
            {
                samples++;
                var easting = origin.Origin.X + (point.X * origin.MetersPerGameUnit);
                var northing = origin.Origin.Y + (point.Y * origin.MetersPerGameUnit);
                if (ContainsAny(buildings, easting, northing))
                {
                    buildingsInside++;
                }

                if (ContainsAny(water, easting, northing))
                {
                    waterInside++;
                }
            }
        }

        return new Footprints(samples, buildingsInside, waterInside);
    }

    private static ProjectedPolygon[] LoadPolygons(string kmlPath)
    {
        var transformer = new WgsTransverseMercatorTransformer();
        var target = CoordinateSystemId.FromEpsg(ProjectedEpsg);
        var diagnostics = new GeoDiagnosticBag();
        var features = new KmlReader().Read(kmlPath, new GeospatialImportLimits(), diagnostics);
        Assert.False(diagnostics.HasErrors, string.Join(Environment.NewLine, diagnostics.Items.Select(item => item.Message)));
        var polygons = features.SelectMany(PolygonsOf).ToArray();
        Assert.NotEmpty(polygons);
        return polygons.Select(polygon => ProjectPolygon(polygon, transformer, target)).ToArray();
    }

    private static IEnumerable<GeoPolygon> PolygonsOf(GeospatialFeature feature) => feature.Geometry switch
    {
        GeoPolygon polygon => [polygon],
        GeoMultiGeometry multi => multi.Geometries.OfType<GeoPolygon>().ToArray(),
        _ => [],
    };

    private static ProjectedPolygon ProjectPolygon(GeoPolygon polygon, WgsTransverseMercatorTransformer transformer, CoordinateSystemId target) =>
        new(
            ProjectRing(polygon.OuterRing, transformer, target),
            polygon.InnerRings.Select(ring => ProjectRing(ring, transformer, target)).ToArray());

    private static ProjectedRing ProjectRing(GeoRing ring, WgsTransverseMercatorTransformer transformer, CoordinateSystemId target)
    {
        var points = ring.Positions
            .Select(position => transformer.Transform(position.Coordinate, CoordinateSystemId.Wgs84, target))
            .ToArray();
        double minX = double.MaxValue;
        double minY = double.MaxValue;
        double maxX = double.MinValue;
        double maxY = double.MinValue;
        foreach (var point in points)
        {
            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }

        return new ProjectedRing(points, minX, minY, maxX, maxY);
    }

    private static bool ContainsAny(ProjectedPolygon[] polygons, double x, double y) =>
        polygons.Any(polygon => InsidePolygon(polygon, x, y));

    /// <summary>Even-odd containment against the outer ring with holes excluded, bbox-guarded per ring.</summary>
    private static bool InsidePolygon(ProjectedPolygon polygon, double x, double y)
    {
        var outer = polygon.Outer;
        if (x < outer.MinX || x > outer.MaxX || y < outer.MinY || y > outer.MaxY || !EvenOddContains(outer.Points, x, y))
        {
            return false;
        }

        foreach (var hole in polygon.Holes)
        {
            if (x >= hole.MinX && x <= hole.MaxX && y >= hole.MinY && y <= hole.MaxY && EvenOddContains(hole.Points, x, y))
            {
                return false;
            }
        }

        return true;
    }

    private static bool EvenOddContains(Vector2d[] points, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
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

    private sealed record Inventory(InventoryPolyline[] Polylines, int EmittedSegments, Dictionary<string, int> EmittedBySource);

    private sealed record InventoryPolyline(string Id, string Source, Vector2d[] Points);

    private sealed record InventoryAgreement(int Matched, int Unmatched, Dictionary<string, int> MatchedBySource);

    private sealed record Segment(string Template, string StableId, Vector2 Start, Vector2 End);

    private sealed record Clearance(long Samples, float Minimum, string RoadwayTemplate, string SidewalkStableId);

    private sealed record Footprints(long Samples, long BuildingsInside, long WaterInside);

    private sealed record PayloadOrigin(Vector2d Origin, double MetersPerGameUnit);

    private sealed record CliRun(string Output, double Seconds);

    private sealed record ProjectedRing(Vector2d[] Points, double MinX, double MinY, double MaxX, double MaxY);

    private sealed record ProjectedPolygon(ProjectedRing Outer, ProjectedRing[] Holes);
}
