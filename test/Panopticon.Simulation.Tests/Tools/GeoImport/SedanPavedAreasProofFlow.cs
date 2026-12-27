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
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1149 installed proof, version 2. Imports three Sedan variants (baseline, paved-off, paved-on),
/// gates package identity, the off-to-on delta, the terrain overlay layer, the clipped road set, and
/// the installed render (pixel gates in <see cref="SedanPavedAreasProofCapture"/>). Writes only into
/// the fresh run directory. PANOPTICON_SEDAN_PAVED_AREAS_BUILDING_MATERIALS optionally packages the
/// paved pair with the building kit; the baseline stays plain for the frozen-identity gate.
/// </summary>
internal static partial class SedanPavedAreasProofFlow
{
    private const string WaterSource = "sedan-proof-water";
    private const string BridgeSource = "sedan-proof-bridges";
    private const string RoadSource = "sedan-proof-roads";
    private const string RoadTemplateAttribute = "roadTemplate";
    private const string OverlaySourceArgument = "sedan-proof-parking;sedan-proof-pedestrian";
    private const string OverlayAttribute = "terrainOverlay";
    private const int FrameSize = 1600;
    private const int ExpectedOverlayCount = 24;
    private const int ExpectedParkingCount = 16;
    private const int ExpectedPedestrianCount = 8;
    private const double OverlayAreaRelativeTolerance = 0.01;

    private static readonly string[] Variants = ["baseline", "paved-off", "paved-on"];

    /// <summary>Members the paved rule may change on top of the off package: the manifest and the road vectors.</summary>
    private static readonly string[] AllowedPavedChanges = ["manifest.json", "vectors/vector-features.json"];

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

        // The frozen baseline predates building structures. Compare only explicitly scoped terrain and vector data.
        var frozenScopedMembers = SelectFrozenScopedMembers(Members(SedanPavedAreasProofFactAttribute.BaselinePackage));
        var omittedFootprints = DeriveOmittedFootprints(
            Path.Combine(run, "payload-baseline"),
            Path.Combine(receipts, "cli.txt"),
            packages);
        var normalizedBaselineBytes = SedanOmittedMaskProof.NormalizeMembers(
            MemberBytes(packages["baseline"]),
            omittedFootprints.Width,
            omittedFootprints.Height,
            omittedFootprints.ChunksX,
            omittedFootprints.ChunksY,
            omittedFootprints.FreedCells);
        var normalizedBaselineHashes = new SortedDictionary<string, string>(
            normalizedBaselineBytes.ToDictionary(pair => pair.Key, pair => Sha256(pair.Value), StringComparer.Ordinal),
            StringComparer.Ordinal);
        AssertScopedBaselineIdentity(frozenScopedMembers, SelectFrozenScopedMembers(normalizedBaselineHashes), "baseline with omitted building footprints normalized in memory");

        // Gate 2: the paved rule changes only the manifest and the road vectors.
        var offToOn = AssertPavedDelta(offMembers, onMembers);
        var baselineToOff = Delta(baselineMembers, offMembers);

        // Gate 3: overlay layer on the paved package only, with the inventory ids and areas.
        var geo = ReadGeo(Path.Combine(packages["paved-on"], "manifest.json"));
        var onModelOverlays = new PackageReader(packages["paved-on"]).Read().TerrainOverlays?.Overlays ?? [];
        var buildingOverlap = BuildingOverlapShares(packages["paved-on"], onModelOverlays);
        var overlays = AssertOverlayPackages(packages, verification, geo, buildingOverlap);

        // Gate 4: road clipping, checked on the package manifests against the receipt.
        var lots = overlays.OnOverlays.Where(overlay => overlay.Material == SedanPavedAreasProofFactAttribute.ParkingMaterial)
            .Select(ToPlanar)
            .ToArray();
        var roadsOff = ReadRoadFeatures(packages["paved-off"]);
        var roadsOn = ReadRoadFeatures(packages["paved-on"]);
        var roadGate = AssertRoadGate(roadsOff, roadsOn, verification.Decisions, lots, geo.MetersPerGameUnit);

        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = verification.FileHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new { path = pair.Key, sha256 = pair.Value }),
            commandSeconds,
            frozenScopedBaselineIdentical = true,
            frozenScopedBaselineMemberCount = frozenScopedMembers.Count,
            frozenScopedBaselineScope = FrozenBaselineScopeDescription,
            omittedBuildingMaskNormalization = new
            {
                omittedBuildingCount = omittedFootprints.BuildingIds.Length,
                omittedBuildingIds = omittedFootprints.BuildingIds,
                rasterizedOmittedFootprintCells = omittedFootprints.FootprintCells.Count,
                freedCellCount = omittedFootprints.Transitions.FreedCells,
                transitions = omittedFootprints.Transitions,
                normalization = "in-memory scratch copies only; validated freed cells set to mask value 3 and BlendTileData impassability bit set",
            },
            buildingMaterials = BuildingMaterialsReceipt(buildingMaterials),
            packageVersions = new
            {
                baseline = ReadPackageVersion(packages["baseline"]),
                off = ReadPackageVersion(packages["paved-off"]),
                on = ReadPackageVersion(packages["paved-on"]),
            },
            deltas = new { baselineToOff, offToOn },
        });

        var decisionLabels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var decision in verification.Decisions)
        {
            decisionLabels[decision.Id] = decision.Decision;
            foreach (var output in decision.OutputIds)
            {
                decisionLabels[output] = $"{decision.Decision}-output of {decision.Id}";
            }
        }

        var nearbyStreets = overlays.OnOverlays.ToDictionary(
            overlay => overlay.Id,
            overlay => (IReadOnlyList<NearbyStreet>)NearbyStreetsOf(overlay, roadsOn, decisionLabels, geo.MetersPerGameUnit),
            StringComparer.Ordinal);
        var capture = CaptureInstalled(
            run,
            frames,
            packages,
            new CaptureInputs(
                overlays.OnOverlays,
                roadsOff,
                roadsOn,
                geo,
                roadGate.Kept.Select(keep => keep.Id).ToArray(),
                roadGate.InsideAfterMeters,
                roadGate.CheckedRoadFeatures,
                buildingOverlap,
                nearbyStreets));
        var fillResults = CaptureOverlayFill(Path.Combine(run, "overlay-fill"), packages, overlays.OnOverlays, geo, BuildFillShots());
        var fillFailures = fillResults.SelectMany(result => result.Failures).ToArray();
        WriteOverlayFillReceipt(Path.Combine(receipts, "overlay-fill.json"), packages, fillResults);
        WriteJson(Path.Combine(receipts, "overlays.json"), new
        {
            overlays = overlays.Records,
            assessment = capture.Assessments,
            exceptions = capture.Exceptions,
            overlayCount = overlays.OnOverlays.Count,
            roads = new
            {
                keptIds = roadGate.Kept.Select(keep => keep.Id),
                kept = roadGate.Kept.Select(keep => new
                {
                    id = keep.Id,
                    decision = keep.Decision,
                    insideMeters = keep.InsideMeters,
                    receiptInsideMeters = keep.ReceiptInsideMeters,
                }),
                insideAfterMeters = roadGate.InsideAfterMeters,
                checkedRoadFeatures = roadGate.CheckedRoadFeatures,
                decisionCount = roadGate.DecisionCount,
            },
        });

        WriteJson(Path.Combine(receipts, "renders.json"), capture.Receipt);
        Assert.True(capture.Failures.Count == 0 && fillFailures.Length == 0,
            "Pixel, runtime, or local-fill gates failed:" + Environment.NewLine + string.Join(Environment.NewLine, capture.Failures.Concat(fillFailures)));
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
        var overlays = new List<InventoryOverlay>();
        foreach (var property in inventory.RootElement.GetProperty("classes").EnumerateObject())
        {
            var material = property.Value.GetProperty("material").GetString() ?? string.Empty;
            foreach (var polygon in property.Value.GetProperty("polygons").EnumerateArray())
            {
                if (polygon.GetProperty("status").GetString() != "kept")
                {
                    continue;
                }

                overlays.Add(new InventoryOverlay(
                    polygon.GetProperty("id").GetString()!,
                    material,
                    polygon.GetProperty("areaSquareMeters").GetDouble()));
            }
        }

        Assert.Equal(ExpectedOverlayCount, overlays.Count);
        Assert.Equal(ExpectedParkingCount, overlays.Count(overlay => overlay.Material == SedanPavedAreasProofFactAttribute.ParkingMaterial));
        Assert.Equal(ExpectedPedestrianCount, overlays.Count(overlay => overlay.Material == SedanPavedAreasProofFactAttribute.PedestrianMaterial));

        using var clipping = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "road-clipping.json")));
        var decisions = clipping.RootElement.GetProperty("decisions").EnumerateArray()
            .Select(decision => new RoadDecision(
                decision.GetProperty("id").GetString()!,
                decision.GetProperty("decision").GetString()!,
                decision.GetProperty("outputIds").EnumerateArray().Select(id => id.GetString()!).ToArray(),
                decision.GetProperty("insideMeters").GetDouble()))
            .ToArray();

        return new InputsVerification(hashes, overlays, decisions, parking, pedestrian);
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
            commands.Add(("package-" + variant, PackageArguments(
                Path.Combine(run, "payload-" + variant),
                packages[variant],
                textures,
                baseline ? null : buildingMaterials,
                variant == "paved-on")));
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

    private static string[] PackageArguments(string payload, string package, string textures, string? buildingMaterials, bool terrainOverlays)
    {
        var extras = buildingMaterials is null
            ? Array.Empty<string>()
            : ["--building-textures", buildingMaterials, "--building-kit"];
        var overlays = terrainOverlays
            ? ["--terrain-overlay-source", OverlaySourceArgument, "--terrain-overlay-attribute", OverlayAttribute]
            : Array.Empty<string>();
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
            .. overlays,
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

    internal const string FrozenBaselineScopeDescription = "layers/heights_*, layers/imagery_*, layers/masks_*, layers/materials_*, retained/BlendTileData.bin, vectors/**";

    internal static SortedDictionary<string, string> SelectFrozenScopedMembers(SortedDictionary<string, string> members)
    {
        var selected = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, hash) in members)
        {
            if (path.StartsWith("layers/heights_", StringComparison.Ordinal)
                || path.StartsWith("layers/imagery_", StringComparison.Ordinal)
                || path.StartsWith("layers/masks_", StringComparison.Ordinal)
                || path.StartsWith("layers/materials_", StringComparison.Ordinal)
                || path == "retained/BlendTileData.bin"
                || path.StartsWith("vectors/", StringComparison.Ordinal))
            {
                selected.Add(path, hash);
            }
        }

        Assert.NotEmpty(selected);
        return selected;
    }

    internal static void AssertScopedBaselineIdentity(SortedDictionary<string, string> baseline, SortedDictionary<string, string> members, string name)
    {
        Assert.NotEmpty(baseline);
        Assert.NotEmpty(members);
        var differences = baseline.Keys.Union(members.Keys, StringComparer.Ordinal)
            .Where(path => !baseline.TryGetValue(path, out var a) || !members.TryGetValue(path, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .Take(10)
            .ToArray();
        Assert.True(differences.Length == 0, $"{name} scoped package members differ from frozen baseline: {string.Join(", ", differences)}");
    }

    /// <summary>
    /// Gate 2. Nothing is added or removed, and the only changed members are the manifest and the road
    /// vectors. The material chunks and BlendTileData are therefore identical: no per-cell painting.
    /// </summary>
    internal static string[] AssertPavedDelta(SortedDictionary<string, string> off, SortedDictionary<string, string> on)
    {
        var added = on.Keys.Except(off.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var removed = off.Keys.Except(on.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(added.Length == 0, $"Turning the overlay on added members: {string.Join(", ", added)}.");
        Assert.True(removed.Length == 0, $"Turning the overlay on removed members: {string.Join(", ", removed)}.");
        var changed = Delta(off, on);
        foreach (var name in changed)
        {
            Assert.True(AllowedPavedChanges.Contains(name, StringComparer.Ordinal),
                $"Turning the overlay on also changed '{name}', which is not allowed.");
        }

        Assert.Contains("manifest.json", changed, StringComparer.Ordinal);
        Assert.Contains("vectors/vector-features.json", changed, StringComparer.Ordinal);
        return changed;
    }

    internal sealed record Geo(double OriginEasting, double OriginNorthing, double MetersPerGameUnit);

    private sealed record OverlayFacts(IReadOnlyList<TerrainOverlay> OnOverlays, IReadOnlyList<object> Records);

    private static Geo ReadGeo(string manifestPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        var transform = document.RootElement.GetProperty("layout").GetProperty("geospatialTransform");
        return new Geo(
            transform.GetProperty("originEasting").GetProperty("value").GetDouble(),
            transform.GetProperty("originNorthing").GetProperty("value").GetDouble(),
            transform.GetProperty("metersPerGameUnit").GetDouble());
    }

    private static int ReadPackageVersion(string package)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "manifest.json")));
        return document.RootElement.GetProperty("packageVersion").GetInt32();
    }

    internal static void AssertCurrentPackageVersion(int version, string packageName)
    {
        Assert.True(version == MapPackageFormat.BaselineMaskPackageVersion,
            $"{packageName} package version {version}; baseline masks require version {MapPackageFormat.BaselineMaskPackageVersion}.");
    }

    /// <summary>Gate 3: overlay presence, versions, ids, materials, and areas against the inventory.</summary>
    private static OverlayFacts AssertOverlayPackages(IReadOnlyDictionary<string, string> packages, InputsVerification verification, Geo geo, IReadOnlyDictionary<string, double> buildingOverlap)
    {
        AssertCurrentPackageVersion(ReadPackageVersion(packages["baseline"]), "baseline");
        Assert.Null(new PackageReader(packages["baseline"]).Read().TerrainOverlays);
        Assert.Null(new PackageReader(packages["paved-off"]).Read().TerrainOverlays);
        AssertCurrentPackageVersion(ReadPackageVersion(packages["paved-off"]), "paved-off");

        var on = new PackageReader(packages["paved-on"]).Read().TerrainOverlays?.Overlays
            ?? throw new InvalidDataException("paved-on package carries no terrain overlays.");
        AssertCurrentPackageVersion(ReadPackageVersion(packages["paved-on"]), "paved-on");
        Assert.Equal(ExpectedOverlayCount, on.Count);

        var inventory = verification.Overlays.ToDictionary(overlay => overlay.Id, StringComparer.Ordinal);
        var onIds = on.Select(overlay => overlay.Id).Order(StringComparer.Ordinal).ToArray();
        var inventoryIds = inventory.Keys.Order(StringComparer.Ordinal).ToArray();
        var idDifference = onIds.Except(inventoryIds, StringComparer.Ordinal).Concat(inventoryIds.Except(onIds, StringComparer.Ordinal)).ToArray();
        Assert.True(idDifference.Length == 0, $"Overlay ids differ from the inventory kept ids: {string.Join(", ", idDifference)}.");

        var records = new List<object>();
        foreach (var overlay in on.OrderBy(overlay => overlay.Id, StringComparer.Ordinal))
        {
            var expected = inventory[overlay.Id];
            Assert.True(overlay.Material == expected.Material,
                $"Overlay {overlay.Id} has material {overlay.Material}; the inventory says {expected.Material}.");
            var expectedTexture = overlay.Material == SedanPavedAreasProofFactAttribute.ParkingMaterial
                ? verification.ParkingTexture
                : verification.PedestrianTexture;
            Assert.True(overlay.Texture == expectedTexture,
                $"Overlay {overlay.Id} is bound to texture {overlay.Texture ?? "(none)"}; textures-paved.json says {expectedTexture}.");
            var packageArea = PolygonArea(ToPlanar(overlay)) * geo.MetersPerGameUnit * geo.MetersPerGameUnit;
            var relative = Math.Abs(packageArea - expected.AreaSquareMeters) / expected.AreaSquareMeters;
            Assert.True(relative <= OverlayAreaRelativeTolerance,
                $"Overlay {overlay.Id} area {packageArea:F3} m^2 differs from inventory {expected.AreaSquareMeters:F3} m^2 by {relative:P2}.");
            records.Add(new
            {
                id = overlay.Id,
                material = overlay.Material,
                packageAreaSquareMeters = packageArea,
                inventoryAreaSquareMeters = expected.AreaSquareMeters,
                relativeError = relative,
                buildingOverlapShare = buildingOverlap[overlay.Id],
            });
        }

        Assert.Equal(ExpectedParkingCount, on.Count(overlay => overlay.Material == SedanPavedAreasProofFactAttribute.ParkingMaterial));
        Assert.Equal(ExpectedPedestrianCount, on.Count(overlay => overlay.Material == SedanPavedAreasProofFactAttribute.PedestrianMaterial));
        return new OverlayFacts(on, records);
    }

    /// <summary>
    /// Share of each lot's area under a generated building footprint: lot samples on a 1 game unit grid
    /// (cell centres) that lie inside the lot and inside any footprint ring, outer ring minus holes.
    /// </summary>
    internal static Dictionary<string, double> BuildingOverlapShares(string package, IReadOnlyList<TerrainOverlay> overlays)
    {
        var footprints = new List<(double MinX, double MinY, double MaxX, double MaxY, PlanarPolygon Polygon)>();
        using (var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "buildings", "buildings.json"))))
        {
            foreach (var building in document.RootElement.GetProperty("buildings").EnumerateArray())
            {
                foreach (var part in building.GetProperty("parts").EnumerateArray())
                {
                    var rings = part.GetProperty("footprint").GetProperty("rings").EnumerateArray()
                        .Select(ring => ring.EnumerateArray().Select(point => new Vector2d(point.GetProperty("x").GetDouble(), point.GetProperty("y").GetDouble())).ToArray())
                        .ToArray();
                    if (rings.Length == 0)
                    {
                        continue;
                    }

                    var polygon = new PlanarPolygon(rings[0], rings.Skip(1).Cast<IReadOnlyList<Vector2d>>().ToArray());
                    var (minX, minY, maxX, maxY) = Extent(rings[0]);
                    footprints.Add((minX, minY, maxX, maxY, polygon));
                }
            }
        }

        var shares = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var overlay in overlays)
        {
            var lot = ToPlanar(overlay);
            var (minX, minY, maxX, maxY) = Extent(lot.Outer);
            long lotSamples = 0;
            long overlapSamples = 0;
            for (var x = Math.Floor(minX) + 0.5; x < maxX; x += 1)
            {
                for (var y = Math.Floor(minY) + 0.5; y < maxY; y += 1)
                {
                    var point = new Vector2d(x, y);
                    if (!PointInPolygon(lot, point))
                    {
                        continue;
                    }

                    lotSamples++;
                    foreach (var (fMinX, fMinY, fMaxX, fMaxY, polygon) in footprints)
                    {
                        if (x >= fMinX && x <= fMaxX && y >= fMinY && y <= fMaxY && PointInPolygon(polygon, point))
                        {
                            overlapSamples++;
                            break;
                        }
                    }
                }
            }

            shares[overlay.Id] = lotSamples == 0 ? 0d : (double)overlapSamples / lotSamples;
        }

        return shares;
    }

    private static (double MinX, double MinY, double MaxX, double MaxY) Extent(IReadOnlyList<Vector2d> ring)
    {
        var minX = ring.Min(point => point.X);
        var minY = ring.Min(point => point.Y);
        var maxX = ring.Max(point => point.X);
        var maxY = ring.Max(point => point.Y);
        return (minX, minY, maxX, maxY);
    }

    internal static PlanarPolygon ToPlanar(TerrainOverlay overlay)
    {
        var outer = overlay.OuterRing.Select(position => new Vector2d(position.X, position.Y)).ToArray();
        var holes = new List<IReadOnlyList<Vector2d>>();
        foreach (var ring in overlay.InnerRings ?? [])
        {
            holes.Add(ring.Select(position => new Vector2d(position.X, position.Y)).ToArray());
        }

        return new PlanarPolygon(outer, holes);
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

    private static SortedDictionary<string, byte[]> MemberBytes(string package) =>
        new(Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal),
            StringComparer.Ordinal);

    private static OmittedFootprints DeriveOmittedFootprints(string payload, string cliLog, IReadOnlyDictionary<string, string> packages)
    {
        using var reader = GeneratedMapPayloadReader.Open(payload, new GeoDiagnosticBag())
            ?? throw new InvalidDataException($"Could not open generated payload '{payload}'.");
        var grid = reader.Metadata.Grid;
        var omissionInvocations = SedanOmittedMaskProof.ParseOmissionInvocations(
            File.ReadAllText(cliLog),
            Variants.Select(variant => packages[variant]).ToArray());
        var package = packages["baseline"];
        var omissionIds = omissionInvocations[package];

        var buildingFeatures = reader.Metadata.Features
            .Where(feature => feature.Geometry is GeoPolygon or GeoMultiGeometry
                && feature.Attributes.TryGetValue("cleabs", out var cleabs)
                && !string.IsNullOrEmpty(cleabs))
            .GroupBy(feature => $"{feature.SourceId}/{feature.FeatureId}", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var expectedOmissions = buildingFeatures
            .Where(pair => pair.Value.Any(feature => feature.EdgeCut)
                && !pair.Value.Any(feature => feature.RetainClipped))
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedOmissions, omissionIds);

        var packageModel = new PackageReader(package).Read();
        var drawnIds = (packageModel.Buildings?.Buildings ?? [])
            .Select(building => $"{building.SourceId}/{building.FeatureId}")
            .ToHashSet(StringComparer.Ordinal);
        Assert.Empty(omissionIds.Intersect(drawnIds, StringComparer.Ordinal));
        Assert.Equal(buildingFeatures.Keys.Except(omissionIds, StringComparer.Ordinal).Order(StringComparer.Ordinal), drawnIds.Order(StringComparer.Ordinal));

        var footprintCells = new HashSet<int>();
        foreach (var id in omissionIds)
        {
            foreach (var feature in buildingFeatures[id])
            {
                foreach (var polygon in Polygons(feature.Geometry))
                {
                    foreach (var (x, y) in TerrainMaskGenerator.FootprintSampleCells(polygon, grid.LatticeWidth, grid.LatticeHeight))
                    {
                        footprintCells.Add((y * grid.LatticeWidth) + x);
                    }
                }
            }
        }

        Assert.NotEmpty(footprintCells);
        var (oldMasks, payloadBaselineMasks) = PayloadMasks(reader, grid.LatticeWidth, grid.LatticeHeight, grid.ChunksX, grid.ChunksY);
        var actualMasks = PackageMasks(packageModel, grid.LatticeWidth, grid.LatticeHeight, grid.ChunksX, grid.ChunksY, baseline: false);
        var baselineMasks = PackageMasks(packageModel, grid.LatticeWidth, grid.LatticeHeight, grid.ChunksX, grid.ChunksY, baseline: true);
        SedanOmittedMaskProof.AssertBaselineMatches(payloadBaselineMasks, baselineMasks);
        var drawnClaims = (packageModel.Buildings?.Buildings ?? [])
            .SelectMany(building => building.ClaimedCells ?? [])
            .Select(cell => (cell.Y * grid.LatticeWidth) + cell.X)
            .ToHashSet();
        var freedCells = SedanOmittedMaskProof.EligibleFreedCells(footprintCells, drawnClaims, oldMasks, baselineMasks);
        var blend = packageModel.RetainedSections.Single(section => section.SectionName == "BlendTileData").Bytes.ToArray();
        var transitions = SedanOmittedMaskProof.ValidateTransitions(
            grid.LatticeWidth,
            grid.LatticeHeight,
            freedCells,
            drawnClaims,
            oldMasks,
            actualMasks,
            baselineMasks,
            blend,
            drawnClaims.Where(index => oldMasks[index] == 3).ToHashSet());
        return new OmittedFootprints(omissionIds, footprintCells, freedCells, grid.LatticeWidth, grid.LatticeHeight, grid.ChunksX, grid.ChunksY, transitions);
    }

    private static (byte[] Final, byte[] Baseline) PayloadMasks(GeneratedMapPayloadReader reader, int width, int height, int chunksX, int chunksY)
    {
        var final = new byte[checked(width * height)];
        var baseline = new byte[final.Length];
        var assigned = new bool[final.Length];
        for (var cy = 0; cy < chunksY; cy++)
        {
            for (var cx = 0; cx < chunksX; cx++)
            {
                var chunk = reader.ReadMask(cx, cy, new GeoDiagnosticBag())
                    ?? throw new InvalidDataException($"Payload mask chunk ({cx}, {cy}) could not be read.");
                CopyChunkMask(chunk.Flags.ToArray(), cx, cy, width, height, final, baseline, assigned, $"payload ({cx}, {cy})");
            }
        }

        Assert.All(assigned, Assert.True);
        return (final, baseline);
    }

    private static byte[] PackageMasks(MapInterchange model, int width, int height, int chunksX, int chunksY, bool baseline)
    {
        var flags = new byte[checked(width * height)];
        var assigned = new bool[flags.Length];
        Assert.Equal(chunksX * chunksY, model.Layout.Chunks.Count);
        foreach (var chunk in model.Layout.Chunks)
        {
            var layer = baseline ? chunk.BaselineMasks : chunk.Masks;
            Assert.NotNull(layer);
            CopyChunkMask(layer!.Flags.ToArray(), chunk.Key.Cx, chunk.Key.Cy, width, height, flags, null, assigned, $"package ({chunk.Key.Cx}, {chunk.Key.Cy})");
        }

        Assert.All(assigned, Assert.True);
        return flags;
    }

    private static void CopyChunkMask(
        byte[] chunk,
        int cx,
        int cy,
        int width,
        int height,
        byte[] output,
        byte[]? baselineOutput,
        bool[] assigned,
        string label)
    {
        var chunkWidth = Math.Min(129, width - (cx * 128));
        var chunkHeight = Math.Min(129, height - (cy * 128));
        Assert.Equal(chunkWidth * chunkHeight, chunk.Length);
        for (var y = 0; y < chunkHeight; y++)
        {
            for (var x = 0; x < chunkWidth; x++)
            {
                var globalX = (cx * 128) + x;
                var globalY = (cy * 128) + y;
                var index = (globalY * width) + globalX;
                var packed = chunk[(y * chunkWidth) + x];
                var value = baselineOutput is null ? packed : (byte)(packed & 3);
                var baseline = (byte)((packed >> 2) & 3);
                if (assigned[index])
                {
                    Assert.True(output[index] == value, $"Duplicate seam mask copies disagree at ({globalX}, {globalY}) in {label}.");
                    if (baselineOutput is not null)
                    {
                        Assert.True(baselineOutput[index] == baseline, $"Duplicate seam baseline mask copies disagree at ({globalX}, {globalY}) in {label}.");
                    }
                }
                else
                {
                    output[index] = value;
                    if (baselineOutput is not null)
                    {
                        baselineOutput[index] = baseline;
                    }

                    assigned[index] = true;
                }
            }
        }
    }

    private static IEnumerable<GeoPolygon> Polygons(GeoGeometry geometry)
    {
        if (geometry is GeoPolygon polygon)
        {
            yield return polygon;
            yield break;
        }

        if (geometry is not GeoMultiGeometry multi)
        {
            throw new InvalidDataException($"Building footprint geometry '{geometry.GetType().Name}' is not polygonal.");
        }

        foreach (var child in multi.Geometries)
        {
            foreach (var childPolygon in Polygons(child))
            {
                yield return childPolygon;
            }
        }
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    internal sealed record InventoryOverlay(string Id, string Material, double AreaSquareMeters);

    internal sealed record InputsVerification(
        Dictionary<string, string> FileHashes,
        IReadOnlyList<InventoryOverlay> Overlays,
        IReadOnlyList<RoadDecision> Decisions,
        string ParkingTexture,
        string PedestrianTexture);

    private sealed record OmittedFootprints(
        string[] BuildingIds,
        HashSet<int> FootprintCells,
        HashSet<int> FreedCells,
        int Width,
        int Height,
        int ChunksX,
        int ChunksY,
        SedanOmittedMaskProof.TransitionResult Transitions);
}
