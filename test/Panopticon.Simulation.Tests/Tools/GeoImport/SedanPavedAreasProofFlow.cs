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
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Projection;
using Panopticon.Geospatial.Readers;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1149 installed proof. Imports three Sedan variants (baseline without the paved-areas
/// rule, control with the rule off, paved with the rule on), gates byte identity of the
/// baseline package against the frozen r5 showcase package and gates the rule-only member
/// delta, censuses the material lattice against the parking and pedestrian polygon sources,
/// then captures before/after frames in the installed game. Writes only into the fresh run
/// directory. The optional PANOPTICON_SEDAN_PAVED_AREAS_BUILDING_MATERIALS variable packages
/// the paved pair with the building kit so the published frames show the full branch look;
/// the baseline stays plain for the frozen-identity gate.
/// </summary>
internal static partial class SedanPavedAreasProofFlow
{
    private const string WaterSource = "sedan-proof-water";
    private const string BridgeSource = "sedan-proof-bridges";
    private const string RoadSource = "sedan-proof-roads";
    private const string RoadTemplateAttribute = "roadTemplate";
    private const int FrameSize = 1600;

    /// <summary>UTM zone 31N: the projected CRS of the Sedan payloads and polygon sources.</summary>
    private const int ProjectedEpsg = 32631;

    /// <summary>Share of in-polygon lattice samples that must carry the polygon's material.</summary>
    private const double CoverageFloor = 0.99;

    private static readonly string[] Variants = ["baseline", "paved-off", "paved-on"];

    /// <summary>The palette prefix shared by every variant; the paved rule only appends to it.</summary>
    private static readonly string[] BasePalette = ["grass", "dirt", "asphalt"];

    private static readonly CameraShot[] Shots =
    [
        new("aerial", 4500f, -0.6283f, new Vector2(1804.462f, 1804.4622f)),
        new("parking-closeup", 700f, null, new Vector2(1580f, 600f)),
        new("pedestrian-closeup", 700f, null, new Vector2(1805f, 1306f)),
    ];

    public static void Run()
    {
        var inputs = SedanPavedAreasProofFactAttribute.InputsRoot;
        var run = Environment.GetEnvironmentVariable(SedanPavedAreasProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var buildingMaterials = Environment.GetEnvironmentVariable(SedanPavedAreasProofFactAttribute.BuildingMaterialsVariable)?.Trim();
        if (!string.IsNullOrEmpty(buildingMaterials))
        {
            Assert.True(Directory.Exists(buildingMaterials), $"Building materials directory not found: {buildingMaterials}");
            Assert.True(File.Exists(Path.Combine(buildingMaterials, "materials.json")), $"Building materials directory lacks materials.json: {buildingMaterials}");
        }

        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var verification = VerifyInputs(inputs);
        var (packages, members, commandSeconds) = BuildPackages(run, receipts, buildingMaterials);
        var baselineMembers = members["baseline"];
        var offMembers = members["paved-off"];
        var onMembers = members["paved-on"];
        AssertBaselineIdentity(Members(SedanPavedAreasProofFactAttribute.BaselinePackage), baselineMembers, 52, "baseline");
        var offToOn = AssertPavedDelta(offMembers, onMembers);
        var baselineToOff = Delta(baselineMembers, offMembers);

        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = verification.FileHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new { path = pair.Key, sha256 = pair.Value }),
            commandSeconds,
            baselineIdentical = true,
            baselineFileCount = baselineMembers.Count,
            buildingMaterials = BuildingMaterialsReceipt(buildingMaterials),
            deltas = new { baselineToOff, offToOn },
        });

        var censuses = new Dictionary<string, VariantCensus>(StringComparer.Ordinal);
        foreach (var variant in Variants)
        {
            censuses[variant] = Census(variant, Path.Combine(run, "payload-" + variant));
        }

        AssertBaselinePalette(censuses["baseline"]);
        Assert.Equal(censuses["baseline"].Indices.Length, censuses["paved-off"].Indices.Length);
        Assert.Equal(censuses["baseline"].Chunks, censuses["paved-on"].Chunks);
        var parking = LoadPolygons(Path.Combine(inputs, "prepared", "sedan-proof-parking.kml"));
        var pedestrian = LoadPolygons(Path.Combine(inputs, "prepared", "sedan-proof-pedestrian.kml"));
        var containment = AssertCensus(censuses["paved-off"], censuses["paved-on"], parking, pedestrian);

        WriteJson(Path.Combine(receipts, "census.json"), new
        {
            inputs = new
            {
                root = inputs,
                files = verification.FileHashes,
                textures = new
                {
                    parking = verification.ParkingTexture,
                    pedestrian = verification.PedestrianTexture,
                },
            },
            inventory = verification.Inventory.ToDictionary(pair => pair.Key, pair => pair.Value.Receipt(), StringComparer.Ordinal),
            origin = new
            {
                easting = censuses["paved-on"].Origin.X,
                northing = censuses["paved-on"].Origin.Y,
                metersPerGameUnit = censuses["paved-on"].MetersPerGameUnit,
            },
            variants = Variants.ToDictionary(variant => variant, variant => censuses[variant].Receipt(), StringComparer.Ordinal),
            containment,
        });

        var renders = CaptureInstalled(run, frames, packages, censuses["paved-on"]);
        WriteJson(Path.Combine(receipts, "renders.json"), renders);
    }

    private static InputsVerification VerifyInputs(string root)
    {
        var outputManifest = Path.Combine(root, "output-manifest.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(outputManifest));
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in document.RootElement.GetProperty("files").EnumerateObject())
        {
            var actual = Sha256(File.ReadAllBytes(Path.Combine(root, file.Name)));
            Assert.True(file.Value.GetString() == actual, $"Pinned input changed: {file.Name}");
            hashes[file.Name] = actual;
        }

        using var textures = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "textures-paved.json")));
        var parking = RequireTexture(textures.RootElement, SedanPavedAreasProofFactAttribute.ParkingMaterial);
        var pedestrian = RequireTexture(textures.RootElement, SedanPavedAreasProofFactAttribute.PedestrianMaterial);

        using var inventory = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "paved-inventory.json")));
        var classes = new Dictionary<string, InventoryClass>(StringComparer.Ordinal);
        foreach (var property in inventory.RootElement.GetProperty("classes").EnumerateObject())
        {
            var counts = property.Value.GetProperty("counts");
            classes[property.Name] = new InventoryClass(
                counts.GetProperty("candidates").GetInt32(),
                counts.GetProperty("kept").GetInt32(),
                counts.GetProperty("clipped").GetInt32(),
                counts.GetProperty("dropped").GetInt32(),
                property.Value.GetProperty("placemarks").GetInt32());
        }

        Assert.True(classes.ContainsKey(SedanPavedAreasProofFactAttribute.ParkingMaterial), "paved-inventory.json lacks the parking class.");
        Assert.True(classes.ContainsKey(SedanPavedAreasProofFactAttribute.PedestrianMaterial), "paved-inventory.json lacks the pedestrian class.");
        return new InputsVerification(hashes, classes, parking, pedestrian);
    }

    private static string RequireTexture(JsonElement textures, string material)
    {
        var name = textures.GetProperty(material).GetString();
        Assert.False(string.IsNullOrWhiteSpace(name), $"textures-paved.json binds '{material}' to no texture name.");
        return name!;
    }

    private static (Dictionary<string, string> Packages, Dictionary<string, SortedDictionary<string, string>> Members, Dictionary<string, double> CommandSeconds) BuildPackages(
        string run, string receipts, string? buildingMaterials)
    {
        var packages = Variants.ToDictionary(variant => variant, variant => Path.Combine(run, "package-" + variant), StringComparer.Ordinal);
        var commands = new List<(string Name, string[] Arguments)>();
        foreach (var variant in Variants)
        {
            var baseline = variant == "baseline";
            var manifest = Path.Combine(
                baseline ? SedanPavedAreasProofFactAttribute.ShowcaseRoot : SedanPavedAreasProofFactAttribute.InputsRoot,
                baseline ? "manifest-showcase.json" : $"manifest-{variant}.json");
            var textures = Path.Combine(
                baseline ? SedanPavedAreasProofFactAttribute.ShowcaseRoot : SedanPavedAreasProofFactAttribute.InputsRoot,
                baseline ? "textures-roads.json" : "textures-paved.json");
            commands.Add(("import-" + variant,
            [
                "import",
                "--manifest",
                manifest,
                "--out",
                Path.Combine(run, "payload-" + variant),
                "--imagery-cache",
                SedanPavedAreasProofFactAttribute.ImageryCache,
            ]));
            commands.Add(("package-" + variant, PackageArguments(Path.Combine(run, "payload-" + variant), packages[variant], textures, variant == "baseline" ? null : buildingMaterials)));
        }

        var seconds = new Dictionary<string, double>(StringComparer.Ordinal);
        var log = new StringBuilder();
        foreach (var (name, arguments) in commands)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            var start = Stopwatch.GetTimestamp();
            var exit = GeoImportCli.Run(arguments, output, error, CancellationToken.None);
            var wallSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
            Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {error}\n{output}");
            seconds[name] = wallSeconds;
            log.AppendLine($"### {Timestamp()} geoimport {string.Join(' ', arguments)} ({wallSeconds.ToString("F2", CultureInfo.InvariantCulture)} s)");
            log.AppendLine(output.ToString());
            log.AppendLine(error.ToString());
        }

        File.WriteAllText(Path.Combine(receipts, "cli.txt"), log.ToString());
        var members = Variants.ToDictionary(variant => variant, variant => Members(packages[variant]), StringComparer.Ordinal);
        return (packages, members, seconds);
    }

    private static string[] PackageArguments(string payload, string package, string textures, string? buildingMaterials)
    {
        var extras = buildingMaterials is null
            ? Array.Empty<string>()
            : ["--building-textures", buildingMaterials, "--building-kit"];
        return
        [
            "package",
            "--payload",
            payload,
            "--textures",
            textures,
            "--out",
            package,
            "--name",
            "sedan-showcase",
            "--water-source",
            WaterSource,
            "--bridge-source",
            BridgeSource,
            "--road-source",
            RoadSource,
            "--road-template-attribute",
            RoadTemplateAttribute,
            .. extras,
        ];
    }

    private static object? BuildingMaterialsReceipt(string? buildingMaterials) =>
        buildingMaterials is null
            ? null
            : new
            {
                directory = buildingMaterials,
                materialsJsonSha256 = Sha256(File.ReadAllBytes(Path.Combine(buildingMaterials, "materials.json"))),
            };

    private static string Timestamp() =>
        DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    private static void AssertBaselineIdentity(SortedDictionary<string, string> baseline, SortedDictionary<string, string> members, int expectedCount, string name)
    {
        var differences = baseline.Keys.Union(members.Keys, StringComparer.Ordinal)
            .Where(path => !baseline.TryGetValue(path, out var a) || !members.TryGetValue(path, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .Take(10)
            .ToArray();
        Assert.True(differences.Length == 0, $"{name} package differs from frozen baseline: {string.Join(", ", differences)}");
        Assert.Equal(expectedCount, baseline.Count);
    }

    /// <summary>
    /// The only package members turning the paved rule on may rewrite: the material chunks
    /// that carry the painted cells, the blend tiles derived from them (retained terrain
    /// texture tiles per lattice sample), and the package manifest.
    /// </summary>
    private static bool IsAllowedPavedChange(string name) =>
        name == "manifest.json"
        || name.StartsWith("layers/materials_", StringComparison.Ordinal)
        || name == "retained/BlendTileData.bin";

    private static string[] AssertPavedDelta(SortedDictionary<string, string> off, SortedDictionary<string, string> on)
    {
        var added = on.Keys.Except(off.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var removed = off.Keys.Except(on.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var changed = off.Keys.Intersect(on.Keys, StringComparer.Ordinal)
            .Where(name => off[name] != on[name])
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Empty(added);
        Assert.Empty(removed);
        Assert.Contains(changed, name => name.StartsWith("layers/materials_", StringComparison.Ordinal));
        foreach (var name in changed)
        {
            Assert.True(IsAllowedPavedChange(name), $"Turning the material rule on also changed '{name}'.");
        }

        return Delta(off, on);
    }

    private static void AssertBaselinePalette(VariantCensus baseline)
    {
        Assert.DoesNotContain(SedanPavedAreasProofFactAttribute.ParkingMaterial, baseline.Palette);
        Assert.DoesNotContain(SedanPavedAreasProofFactAttribute.PedestrianMaterial, baseline.Palette);
    }

    private static VariantCensus Census(string variant, string payload)
    {
        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payload, diagnostics);
        Assert.NotNull(reader);
        Assert.False(diagnostics.HasErrors, string.Join(Environment.NewLine, diagnostics.Items.Select(item => item.Message)));
        var grid = reader!.Metadata.Grid;
        var palette = reader.Metadata.Palette.Names.ToArray();
        var features = reader.Metadata.Features
            .Select(feature => (feature.SourceId, feature.FeatureId, feature.Kind))
            .ToArray();
        var indices = new List<byte>();
        for (var cy = 0; cy < grid.ChunksY; cy++)
        {
            for (var cx = 0; cx < grid.ChunksX; cx++)
            {
                var chunk = reader.ReadMaterial(cx, cy, diagnostics);
                Assert.NotNull(chunk);
                indices.AddRange(chunk!.Indices.ToArray());
            }
        }

        var cells = indices.GroupBy(index => palette[index]).ToDictionary(group => group.Key, group => (long)group.Count(), StringComparer.Ordinal);
        return new VariantCensus(
            variant,
            palette,
            indices.ToArray(),
            cells,
            (grid.ChunksX, grid.ChunksY),
            grid.Transform.OriginEastingNorthing,
            grid.Transform.MetersPerGameUnit,
            features);
    }

    private static object AssertCensus(VariantCensus off, VariantCensus on, ProjectedPolygon[] parking, ProjectedPolygon[] pedestrian)
    {
        Assert.Equal(off.Palette, on.Palette);
        Assert.Equal(BasePalette, on.Palette.Take(BasePalette.Length).ToArray());
        Assert.Contains(SedanPavedAreasProofFactAttribute.ParkingMaterial, on.Palette);
        Assert.Contains(SedanPavedAreasProofFactAttribute.PedestrianMaterial, on.Palette);
        Assert.Equal(off.Features, on.Features);
        Assert.Equal(0L, off.CellsByMaterial.GetValueOrDefault(SedanPavedAreasProofFactAttribute.ParkingMaterial));
        Assert.Equal(0L, off.CellsByMaterial.GetValueOrDefault(SedanPavedAreasProofFactAttribute.PedestrianMaterial));
        Assert.True(on.CellsByMaterial.GetValueOrDefault(SedanPavedAreasProofFactAttribute.ParkingMaterial) > 0, "The paved variant paints no parking cells.");
        Assert.True(on.CellsByMaterial.GetValueOrDefault(SedanPavedAreasProofFactAttribute.PedestrianMaterial) > 0, "The paved variant paints no pedestrian cells.");

        var parkingIndex = (byte)Array.IndexOf(on.Palette, SedanPavedAreasProofFactAttribute.ParkingMaterial);
        var pedestrianIndex = (byte)Array.IndexOf(on.Palette, SedanPavedAreasProofFactAttribute.PedestrianMaterial);
        long parkingSamples = 0;
        long parkingViolations = 0;
        long pedestrianSamples = 0;
        long pedestrianViolations = 0;
        long insideParking = 0;
        long parkingMaterialInside = 0;
        long insidePedestrianOnly = 0;
        long pedestrianMaterialInside = 0;
        long unchangedElsewhere = 0;
        long changedElsewhere = 0;
        var points = ChunkLayout.PointsPerChunkAxis;
        var origin = on.Origin;
        var metersPerGameUnit = on.MetersPerGameUnit;
        var offset = 0;
        for (var cy = 0; cy < on.Chunks.Y; cy++)
        {
            for (var cx = 0; cx < on.Chunks.X; cx++)
            {
                for (var y = 0; y < points; y++)
                {
                    for (var x = 0; x < points; x++)
                    {
                        var sample = offset + (y * points) + x;
                        var onIndex = on.Indices[sample];
                        var offIndex = off.Indices[sample];
                        var gx = (cx * ChunkLayout.IntervalsPerChunk) + x;
                        var gy = (cy * ChunkLayout.IntervalsPerChunk) + y;
                        var easting = origin.X + ((gx * ChunkLayout.SampleSpacingGameUnits) * metersPerGameUnit);
                        var northing = origin.Y + ((gy * ChunkLayout.SampleSpacingGameUnits) * metersPerGameUnit);
                        var inParking = ContainsAny(parking, easting, northing);
                        var inPedestrian = ContainsAny(pedestrian, easting, northing);
                        if (inParking)
                        {
                            insideParking++;
                            if (onIndex == parkingIndex)
                            {
                                parkingMaterialInside++;
                            }
                        }

                        if (inPedestrian && !inParking)
                        {
                            insidePedestrianOnly++;
                            if (onIndex == pedestrianIndex)
                            {
                                pedestrianMaterialInside++;
                            }
                        }

                        if (onIndex != parkingIndex && onIndex != pedestrianIndex)
                        {
                            if (onIndex == offIndex)
                            {
                                unchangedElsewhere++;
                            }
                            else
                            {
                                changedElsewhere++;
                            }

                            continue;
                        }

                        if (onIndex == parkingIndex)
                        {
                            parkingSamples++;
                            if (!inParking)
                            {
                                parkingViolations++;
                            }
                        }
                        else
                        {
                            pedestrianSamples++;
                            if (!inPedestrian || inParking)
                            {
                                pedestrianViolations++;
                            }
                        }
                    }
                }

                offset += points * points;
            }
        }

        Assert.Equal(0L, changedElsewhere);
        Assert.Equal(0L, parkingViolations);
        Assert.Equal(0L, pedestrianViolations);
        var parkingCoverage = insideParking == 0 ? 0d : (double)parkingMaterialInside / insideParking;
        var pedestrianCoverage = insidePedestrianOnly == 0 ? 0d : (double)pedestrianMaterialInside / insidePedestrianOnly;
        Assert.True(parkingCoverage >= CoverageFloor, $"Only {parkingCoverage:P4} of the samples inside parking polygons carry the parking material (floor {CoverageFloor:P0}).");
        Assert.True(pedestrianCoverage >= CoverageFloor, $"Only {pedestrianCoverage:P4} of the samples inside pedestrian-only polygons carry the pedestrian material (floor {CoverageFloor:P0}).");

        return new
        {
            parkingSamples,
            parkingViolations,
            parkingInside = parkingSamples - parkingViolations,
            parkingCoverage,
            pedestrianSamples,
            pedestrianViolations,
            pedestrianInside = pedestrianSamples - pedestrianViolations,
            pedestrianCoverage,
            unchangedElsewhere,
            changedElsewhere,
        };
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
            .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), path => Sha256(File.ReadAllBytes(path))),
            StringComparer.Ordinal);

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    private sealed record CameraShot(string Name, float Height, float? Pitch, Vector2 LookAt);

    private sealed record InputsVerification(
        Dictionary<string, string> FileHashes,
        Dictionary<string, InventoryClass> Inventory,
        string ParkingTexture,
        string PedestrianTexture);

    private sealed record InventoryClass(int Candidates, int Kept, int Clipped, int Dropped, int Placemarks)
    {
        public object Receipt() => new
        {
            counts = new { candidates = Candidates, kept = Kept, clipped = Clipped, dropped = Dropped },
            placemarks = Placemarks,
        };
    }

    private sealed record ProjectedRing(Vector2d[] Points, double MinX, double MinY, double MaxX, double MaxY);

    private sealed record ProjectedPolygon(ProjectedRing Outer, ProjectedRing[] Holes);

    private sealed record VariantCensus(
        string Name,
        string[] Palette,
        byte[] Indices,
        Dictionary<string, long> CellsByMaterial,
        (int X, int Y) Chunks,
        Vector2d Origin,
        double MetersPerGameUnit,
        (string SourceId, string FeatureId, GeneratedFeatureKind Kind)[] Features)
    {
        public object Receipt() => new
        {
            name = Name,
            palette = Palette,
            cellsByMaterial = CellsByMaterial,
            totalSamples = Indices.Length,
        };
    }
}
