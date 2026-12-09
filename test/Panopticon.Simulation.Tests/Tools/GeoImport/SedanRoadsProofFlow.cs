using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Payload;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1072 and WP1080 installed proof. Imports three derived Sedan manifests (buildings only, road
/// corridors painted dirt, road corridors painted asphalt), packages them with one texture map,
/// and renders each at two fixed cameras. Gates the building and road partitions, the material
/// census, the package member deltas, and that the frame differences fall on the projected
/// corridor cells. Writes only into the fresh run directory.
/// </summary>
internal static partial class SedanRoadsProofFlow
{
    private const string OutputManifestSha256 = "1366e8c8e41adc3711cd6403b8d1636370c188b6540c83738d1f7b7380f1c26c";
    private const string BuildingsSource = "sedan-proof-buildings";
    private const string RoadsSource = "sedan-proof-roads";
    private const string AsphaltTexture = "AsphaltType2";
    private const int BuildingPolygons = 1789;
    private const int BuildingParts = 1679;
    private const int GeneratedBuildings = 1676;
    private const int SourceHeights = 1662;
    private const int UsageMedianFallbacks = 14;
    private const int RoadLines = 595;
    private const int FrameSize = 1600;

    /// <summary>Predeclared share of changed pixels that must lie on the dilated projected corridor.</summary>
    private const double CorridorShareFloor = 0.90;

    /// <summary>Pixels of dilation around each projected corridor cell for terrain blending and filtering.</summary>
    private const int CorridorDilationPixels = 3;

    // Metric cutover scale: proof distances are authored in legacy game units.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private static readonly string[] Variants = ["roads-off", "roads-dirt", "roads-paved"];

    private static readonly CameraShot[] Shots =
    [
        new("aerial", 4500f, -0.6283f, new Vector2(1804.462f, 1804.4622f)),
        new("town-closeup", 700f, null, new Vector2(1580f, 500f)),
    ];

    public static void Run()
    {
        var root = SedanRoadsProofFactAttribute.ProofRoot;
        var run = Environment.GetEnvironmentVariable(SedanRoadsProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(root);
        var sources = new
        {
            buildingPolygons = CountPlacemarks(Path.Combine(root, "prepared", "sedan-proof-buildings.kml")),
            roadLines = CountPlacemarks(Path.Combine(root, "prepared", "sedan-proof-roads.kml")),
        };
        Assert.Equal(BuildingPolygons, sources.buildingPolygons);
        Assert.Equal(RoadLines, sources.roadLines);

        var results = new Dictionary<string, VariantResult>(StringComparer.Ordinal);
        foreach (var variant in Variants)
        {
            results[variant] = ImportAndPackage(root, run, variant);
        }

        var off = results["roads-off"];
        var dirt = results["roads-dirt"];
        var paved = results["roads-paved"];

        foreach (var result in results.Values)
        {
            Assert.Equal(BuildingParts, result.BuildingParts);
            Assert.Equal(GeneratedBuildings, result.Buildings.Generated);
            Assert.Equal(BuildingParts, result.Buildings.Parts);
            Assert.Equal(SourceHeights, result.Buildings.SourceHeights);
            Assert.Equal(UsageMedianFallbacks, result.Buildings.UsageMedianFallbacks);
            Assert.Equal(0, result.Buildings.GlobalMedianFallbacks);
            Assert.Equal(off.TotalCells, result.TotalCells);
        }

        Assert.Empty(off.RoadIdentities);
        Assert.Equal(0L, off.CellsByMaterial.GetValueOrDefault("dirt"));
        // One shared palette keeps the terrain texture array identical across variants; see sedan_roads_inputs.py.
        foreach (var result in results.Values)
        {
            Assert.Equal(new[] { "grass", "dirt", "asphalt" }, result.Palette);
        }

        Assert.Equal(0L, off.CellsByMaterial.GetValueOrDefault("asphalt"));
        Assert.Equal(0L, dirt.CellsByMaterial.GetValueOrDefault("asphalt"));
        Assert.Equal(0L, paved.CellsByMaterial.GetValueOrDefault("dirt"));
        Assert.True(dirt.CellsByMaterial["dirt"] > 0, "The dirt variant paints no corridor cells.");
        Assert.Equal(dirt.CellsByMaterial["dirt"], paved.CellsByMaterial["asphalt"]);
        var dirtIndex = (byte)Array.IndexOf(dirt.Palette, "dirt");
        var asphaltIndex = (byte)Array.IndexOf(paved.Palette, "asphalt");
        Assert.True(
            dirt.Indices.Select(index => index == dirtIndex ? asphaltIndex : index).SequenceEqual(paved.Indices),
            "The paved corridor cells differ from the dirt corridor cells.");
        Assert.Equal(dirt.RoadIdentities, paved.RoadIdentities);
        Assert.Equal(RoadLines, dirt.RoadIdentities.Count + dirt.DroppedRoads.Count);
        Assert.Empty(dirt.RoadIdentities.Intersect(dirt.DroppedRoads));

        var buildingMembers = new[] { off, dirt, paved }.Select(result => Hash(result.Members.Where(pair => pair.Key.StartsWith("buildings/", StringComparison.Ordinal)))).Distinct().Count();
        Assert.Equal(1, buildingMembers);
        var dirtToPaved = Delta(dirt.Members, paved.Members);
        var offToDirt = Delta(off.Members, dirt.Members);
        Assert.Contains(dirtToPaved, name => name.StartsWith("layers/materials_", StringComparison.Ordinal));
        Assert.DoesNotContain(dirtToPaved, name => name.StartsWith("buildings/", StringComparison.Ordinal) || name.StartsWith("layers/heights_", StringComparison.Ordinal));
        Assert.Contains(offToDirt, name => name.StartsWith("layers/materials_", StringComparison.Ordinal));
        Assert.DoesNotContain(offToDirt, name => name.StartsWith("buildings/", StringComparison.Ordinal) || name.StartsWith("layers/heights_", StringComparison.Ordinal));

        WriteJson(Path.Combine(receipts, "census.json"), new
        {
            inputs = new { root, outputManifestSha256 = OutputManifestSha256, files = inputHashes },
            sources,
            variants = results.ToDictionary(pair => pair.Key, pair => pair.Value.Receipt()),
            packageDeltas = new { offToDirt, dirtToPaved },
            asphaltTexture = AsphaltTexture,
        });

        var renders = Render(run, frames, results);
        WriteJson(Path.Combine(receipts, "renders.json"), renders);
    }

    private static Dictionary<string, string> VerifyInputs(string root)
    {
        var outputManifest = Path.Combine(root, "output-manifest.json");
        Assert.Equal(OutputManifestSha256, Sha256(File.ReadAllBytes(outputManifest)));
        using var document = JsonDocument.Parse(File.ReadAllBytes(outputManifest));
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in document.RootElement.GetProperty("files").EnumerateObject())
        {
            var actual = Sha256(File.ReadAllBytes(Path.Combine(root, file.Name)));
            Assert.True(file.Value.GetString() == actual, $"Pinned input changed: {file.Name}");
            hashes[file.Name] = actual;
        }

        using var textures = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "textures-roads.json")));
        Assert.Equal(AsphaltTexture, textures.RootElement.GetProperty("asphalt").GetString());
        return hashes;
    }

    private static int CountPlacemarks(string kmlPath) =>
        PlacemarkPattern().Matches(File.ReadAllText(kmlPath)).Count;

    private static VariantResult ImportAndPackage(string root, string run, string variant)
    {
        var payload = Path.Combine(run, "payload-" + variant);
        var package = Path.Combine(run, "package-" + variant);
        var importOutput = RunCli(["import", "--manifest", Path.Combine(root, $"manifest-{variant}.json"), "--out", payload]);
        var packageOutput = RunCli(["package", "--payload", payload, "--textures", Path.Combine(root, "textures-roads.json"), "--out", package, "--name", "sedan-" + variant]);
        File.WriteAllText(Path.Combine(run, "receipts", $"cli-{variant}.txt"), importOutput + packageOutput);

        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payload, diagnostics);
        Assert.NotNull(reader);
        Assert.False(diagnostics.HasErrors, string.Join(Environment.NewLine, diagnostics.Items.Select(item => item.Message)));
        var grid = reader!.Metadata.Grid;
        var palette = reader.Metadata.Palette.Names.ToArray();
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
        var features = reader.Metadata.Features;
        var buildingParts = features.Count(feature => feature.SourceId == BuildingsSource && feature.Kind == GeneratedFeatureKind.Passability);
        var roadIdentities = features.Where(feature => feature.SourceId == RoadsSource).Select(feature => feature.FeatureId).ToHashSet(StringComparer.Ordinal);
        var dropped = DroppedPattern().Matches(importOutput).Select(match => match.Groups["id"].Value).ToArray();
        var droppedRoads = dropped.Where(id => id.StartsWith("TRONROUT", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var buildingsMatch = BuildingsPattern().Match(packageOutput);
        Assert.True(buildingsMatch.Success, $"Package output lacks the building summary: {packageOutput}");

        return new VariantResult(
            variant,
            palette,
            indices.ToArray(),
            cells,
            buildingParts,
            dropped.Count(id => id.StartsWith("BATIMENT", StringComparison.Ordinal)),
            roadIdentities,
            droppedRoads,
            new BuildingSummary(
                Int(buildingsMatch, "generated"),
                Int(buildingsMatch, "parts"),
                Int(buildingsMatch, "source"),
                Int(buildingsMatch, "usage"),
                Int(buildingsMatch, "global"),
                buildingsMatch.Value),
            new SortedDictionary<string, string>(
                Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
                    .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), path => Sha256(File.ReadAllBytes(path))),
                StringComparer.Ordinal),
            package,
            (grid.ChunksX, grid.ChunksY));

        static int Int(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    private static object Render(string run, string frames, Dictionary<string, VariantResult> results)
    {
        var userRoot = Path.Combine(run, "user");
        Directory.CreateDirectory(userRoot);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        var captures = new Dictionary<string, Dictionary<string, Capture>>(StringComparer.Ordinal);
        var masks = new Dictionary<string, bool[]>(StringComparer.Ordinal);
        foreach (var variant in Variants)
        {
            var result = results[variant];
            game.LoadMap(result.Package, [], GameType.SinglePlayer);
            foreach (var shot in Shots)
            {
                var view = game.Scene3D.TacticalView;
                view.InitHeightForMap();
                view.SetAngleAndPitchToDefault();
                if (shot.Pitch is { } pitch)
                {
                    view.SetPitch(pitch);
                }

                view.SnapHeightAboveGround(shot.Height * S);
                view.LookAt(new Vector3(shot.LookAt * S, 0f));
                for (var i = 0; i < 3; i++)
                {
                    game.Panel.EnsureFrame(new Rectangle(0, 0, FrameSize, FrameSize));
                    game.Render();
                }

                var target = game.Panel.Framebuffer.ColorTargets[0].Target;
                var pixels = FrameCapturer.Capture(game.GraphicsDevice, target).PixelData;
                var framePath = Path.Combine(frames, $"{shot.Name}-{variant}.png");
                FrameCapturer.CaptureToPng(game.GraphicsDevice, target, framePath);
                var camera = game.Scene3D.Camera;
                var bright = BrightShare(pixels);
                Assert.True(bright >= 0.5, $"{framePath} is mostly black: bright share {bright:F4}.");
                if (!captures.TryGetValue(shot.Name, out var byVariant))
                {
                    captures[shot.Name] = byVariant = new Dictionary<string, Capture>(StringComparer.Ordinal);
                }

                byVariant[variant] = new Capture(framePath, Sha256(File.ReadAllBytes(framePath)), pixels, camera.ViewProjection, camera.Position, bright);
                if (variant == "roads-dirt")
                {
                    masks[shot.Name] = CorridorMask(game, result);
                }
            }
        }

        var shots = new List<object>();
        foreach (var shot in Shots)
        {
            var byVariant = captures[shot.Name];
            Assert.Equal(byVariant["roads-off"].ViewProjection, byVariant["roads-dirt"].ViewProjection);
            Assert.Equal(byVariant["roads-off"].ViewProjection, byVariant["roads-paved"].ViewProjection);
            var mask = masks[shot.Name];
            var offToDirt = Compare(byVariant["roads-off"].Pixels, byVariant["roads-dirt"].Pixels, mask);
            var dirtToPaved = Compare(byVariant["roads-dirt"].Pixels, byVariant["roads-paved"].Pixels, mask);
            Assert.True(offToDirt.Changed > 0, $"{shot.Name}: painting the corridors changed no pixel.");
            Assert.True(dirtToPaved.Changed > 0, $"{shot.Name}: paving the corridors changed no pixel.");
            Assert.True(offToDirt.OnCorridorShare >= CorridorShareFloor, $"{shot.Name}: only {offToDirt.OnCorridorShare:P2} of the dirt changes lie on the projected corridor.");
            Assert.True(dirtToPaved.OnCorridorShare >= CorridorShareFloor, $"{shot.Name}: only {dirtToPaved.OnCorridorShare:P2} of the paving changes lie on the projected corridor.");
            shots.Add(new
            {
                shot = shot.Name,
                height = shot.Height,
                pitch = shot.Pitch,
                lookAt = new[] { shot.LookAt.X, shot.LookAt.Y },
                size = FrameSize,
                viewProjection = Rows(byVariant["roads-off"].ViewProjection),
                cameraPosition = new[] { UnitConversionPolicy.UnscaleLength(byVariant["roads-off"].Position.X), UnitConversionPolicy.UnscaleLength(byVariant["roads-off"].Position.Y), UnitConversionPolicy.UnscaleLength(byVariant["roads-off"].Position.Z) },
                frames = byVariant.ToDictionary(pair => pair.Key, pair => new { pair.Value.Path, pair.Value.Sha256, pair.Value.BrightShare }),
                corridorMaskPixels = mask.Count(value => value),
                corridorDilationPixels = CorridorDilationPixels,
                corridorShareFloor = CorridorShareFloor,
                offToDirt,
                dirtToPaved,
            });
        }

        return new { shots };
    }

    /// <summary>Projects every corridor cell of the dirt variant at its ground height and splats a dilated square.</summary>
    private static bool[] CorridorMask(Game game, VariantResult result)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        var points = ChunkLayout.PointsPerChunkAxis;
        var corridor = (byte)Array.IndexOf(result.Palette, "dirt");
        var offset = 0;
        for (var cy = 0; cy < result.Chunks.Y; cy++)
        {
            for (var cx = 0; cx < result.Chunks.X; cx++)
            {
                for (var y = 0; y < points; y++)
                {
                    for (var x = 0; x < points; x++)
                    {
                        if (result.Indices[offset + (y * points) + x] != corridor)
                        {
                            continue;
                        }

                        var gameX = (cx * ChunkLayout.ChunkSpanGameUnits) + (x * ChunkLayout.SampleSpacingGameUnits);
                        var gameY = (cy * ChunkLayout.ChunkSpanGameUnits) + (y * ChunkLayout.SampleSpacingGameUnits);
                        var centre = Project(camera, game, gameX, gameY);
                        var east = Project(camera, game, gameX + ChunkLayout.SampleSpacingGameUnits, gameY);
                        var north = Project(camera, game, gameX, gameY + ChunkLayout.SampleSpacingGameUnits);
                        if (centre is null || east is null || north is null)
                        {
                            continue;
                        }

                        var half = (int)MathF.Ceiling(MathF.Max(Vector2.Distance(centre.Value, east.Value), Vector2.Distance(centre.Value, north.Value))) + CorridorDilationPixels;
                        Splat(mask, (int)MathF.Round(centre.Value.X), (int)MathF.Round(centre.Value.Y), half);
                    }
                }

                offset += points * points;
            }
        }

        return mask;
    }

    private static Vector2? Project(Panopticon.Graphics.Cameras.Camera camera, Game game, float x, float y)
    {
        var screen = camera.WorldToScreenPoint(new Vector3(x * S, y * S, game.TerrainLogic.GetGroundHeight(x * S, y * S)));
        return screen.Z is < 0 or > 1 ? null : new Vector2(screen.X, screen.Y);
    }

    private static void Splat(bool[] mask, int x, int y, int half)
    {
        for (var row = Math.Max(0, y - half); row <= Math.Min(FrameSize - 1, y + half); row++)
        {
            for (var column = Math.Max(0, x - half); column <= Math.Min(FrameSize - 1, x + half); column++)
            {
                mask[(row * FrameSize) + column] = true;
            }
        }
    }

    private static FrameDifference Compare(byte[] before, byte[] after, bool[] mask)
    {
        Assert.Equal(before.Length, after.Length);
        long changed = 0;
        long onCorridor = 0;
        for (var pixel = 0; pixel < mask.Length; pixel++)
        {
            var offset = pixel * 4;
            if (before[offset] == after[offset] && before[offset + 1] == after[offset + 1] && before[offset + 2] == after[offset + 2])
            {
                continue;
            }

            changed++;
            if (mask[pixel])
            {
                onCorridor++;
            }
        }

        return new FrameDifference(changed, onCorridor, changed == 0 ? 0d : (double)onCorridor / changed);
    }

    /// <summary>Share of pixels whose BGRA luminance exceeds 8.</summary>
    private static double BrightShare(byte[] pixels)
    {
        long bright = 0;
        for (var offset = 0; offset + 3 < pixels.Length; offset += 4)
        {
            if ((0.2126d * pixels[offset + 2]) + (0.7152d * pixels[offset + 1]) + (0.0722d * pixels[offset]) > 8d)
            {
                bright++;
            }
        }

        return (double)bright / (pixels.Length / 4);
    }

    private static string[] Delta(SortedDictionary<string, string> before, SortedDictionary<string, string> after) =>
        before.Keys.Union(after.Keys, StringComparer.Ordinal)
            .Where(name => !before.TryGetValue(name, out var a) || !after.TryGetValue(name, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string Hash(IEnumerable<KeyValuePair<string, string>> members) =>
        Sha256(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", members.Select(pair => pair.Key + " " + pair.Value))));

    private static float[][] Rows(Matrix4x4 matrix) =>
    [
        [matrix.M11, matrix.M12, matrix.M13, matrix.M14],
        [matrix.M21, matrix.M22, matrix.M23, matrix.M24],
        [matrix.M31, matrix.M32, matrix.M33, matrix.M34],
        [matrix.M41, matrix.M42, matrix.M43, matrix.M44],
    ];

    private static string RunCli(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = GeoImportCli.Run(arguments, output, error, CancellationToken.None);
        Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {error}\n{output}");
        return output.ToString() + error;
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    [GeneratedRegex("<Placemark[ >]")]
    private static partial Regex PlacemarkPattern();

    [GeneratedRegex("Feature '(?<id>[^']+)' lies entirely outside the map rectangle")]
    private static partial Regex DroppedPattern();

    [GeneratedRegex(@"Generated (?<generated>\d+) buildings from (?<parts>\d+) source parts \((?<source>\d+) source heights, (?<usage>\d+) usage-median fallbacks, (?<global>\d+) global-median fallbacks")]
    private static partial Regex BuildingsPattern();

    private sealed record CameraShot(string Name, float Height, float? Pitch, Vector2 LookAt);

    private sealed record BuildingSummary(int Generated, int Parts, int SourceHeights, int UsageMedianFallbacks, int GlobalMedianFallbacks, string Message);

    private sealed record FrameDifference(long Changed, long OnCorridor, double OnCorridorShare);

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection, Vector3 Position, double BrightShare);

    private sealed record VariantResult(
        string Name,
        string[] Palette,
        byte[] Indices,
        Dictionary<string, long> CellsByMaterial,
        int BuildingParts,
        int DroppedBuildings,
        HashSet<string> RoadIdentities,
        HashSet<string> DroppedRoads,
        BuildingSummary Buildings,
        SortedDictionary<string, string> Members,
        string Package,
        (int X, int Y) Chunks)
    {
        public long TotalCells => Indices.Length;

        public object Receipt() => new
        {
            palette = Palette,
            cellsByMaterial = CellsByMaterial,
            totalCells = TotalCells,
            buildingParts = BuildingParts,
            droppedBuildings = DroppedBuildings,
            buildings = Buildings,
            roadIdentities = RoadIdentities.Count,
            droppedRoads = DroppedRoads.Order(StringComparer.Ordinal).ToArray(),
            members = Members,
        };
    }
}
