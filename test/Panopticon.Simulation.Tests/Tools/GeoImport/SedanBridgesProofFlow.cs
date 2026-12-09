using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1081 installed proof. Imports the derived Sedan manifest once (buildings, roads, water,
/// and the three BD TOPO bridge segments), packages it with the water opt-in alone (OFF) and
/// with the water and bridge opt-ins (ON), loads both into the installed game, and renders a
/// close-up of each bridge. Gates the bridge inventory, the package delta, the engine bridges
/// and towers, the deck height above the water plane under each span, and that the frame
/// differences fall on the projected bridge envelope. Writes only into the fresh run directory.
/// </summary>
internal static class SedanBridgesProofFlow
{
    private const string OutputManifestSha256 = "81cf26468525a9529c988bf3daec08440c132ba86186e092c59cebedf3bf4aa4";
    private const string BridgesSource = "sedan-proof-bridges";
    private const string WaterSource = "sedan-proof-water";
    private const int FrameSize = 1600;

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const float CloseupHeight = 350f;

    /// <summary>Predeclared share of changed pixels that must lie on the projected bridge envelope.</summary>
    private const double EnvelopeShareFloor = 0.90;

    /// <summary>Minimum changed pixels per close-up; a bridge must visibly change its frame.</summary>
    private const long MinimumChangedPixels = 2000;

    /// <summary>Envelope around each span in game units: lateral half-width, longitudinal overhang, and height above the higher endpoint.</summary>
    private const float EnvelopeHalfWidth = 40f;
    private const float EnvelopeOverhang = 60f;
    private const float EnvelopeHeight = 60f;
    private const int EnvelopeSplatPixels = 4;

    /// <summary>
    /// Water surfaces scroll their texture with wall-clock time, so two captures of the same
    /// map differ on every visible water pixel. The share gate excludes changes on the
    /// projected water surface outside the bridge envelope and reports the excluded count.
    /// </summary>
    private const float WaterMaskRadius = 1200f;
    private const int WaterSplatPixels = 2;

    private static readonly string[] BridgeIds =
    [
        "TRONROUT0000000026975205",
        "TRONROUT0000000026976784",
        "TRONROUT0000000246261613",
    ];

    public static void Run()
    {
        var root = SedanBridgesProofFactAttribute.ProofRoot;
        var run = Environment.GetEnvironmentVariable(SedanBridgesProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(root);
        var payload = Path.Combine(run, "payload");
        var importOutput = RunCli(["import", "--manifest", Path.Combine(root, "manifest-bridges.json"), "--out", payload]);
        var off = Path.Combine(run, "package-bridges-off");
        var on = Path.Combine(run, "package-bridges-on");
        var textures = Path.Combine(root, "textures-water.json");
        var offOutput = RunCli(["package", "--payload", payload, "--textures", textures, "--out", off, "--name", "sedan-bridges", "--water-source", WaterSource]);
        var onOutput = RunCli(["package", "--payload", payload, "--textures", textures, "--out", on, "--name", "sedan-bridges", "--water-source", WaterSource, "--bridge-source", BridgesSource]);
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), importOutput + offOutput + onOutput);
        Assert.Contains("Emitted 3 bridge pair(s) (6 placed objects)", onOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("GEO-PKG-020", onOutput, StringComparison.Ordinal);

        var spans = ReadSpans(payload);
        var offMembers = Members(off);
        var onMembers = Members(on);
        var delta = offMembers.Keys.Union(onMembers.Keys, StringComparer.Ordinal)
            .Where(name => !offMembers.TryGetValue(name, out var a) || !onMembers.TryGetValue(name, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(delta);
        Assert.DoesNotContain(delta, name => name.StartsWith("layers/", StringComparison.Ordinal) || name.StartsWith("buildings/", StringComparison.Ordinal) || name.StartsWith("retained/PolygonTriggers", StringComparison.Ordinal));

        var offObjects = new PackageReader(off).Read().Objects?.Objects ?? [];
        var onInterchange = new PackageReader(on).Read();
        var onObjects = onInterchange.Objects!.Objects;
        Assert.DoesNotContain(offObjects, placed => placed.RoadType is (uint)RoadType.BridgeStart or (uint)RoadType.BridgeEnd);
        var bridgeObjects = onObjects.Where(placed => placed.RoadType is (uint)RoadType.BridgeStart or (uint)RoadType.BridgeEnd).ToArray();
        Assert.Equal(6, bridgeObjects.Length);
        Assert.Equal(offObjects.Count + 6, onObjects.Count);
        Assert.All(bridgeObjects, placed => Assert.Equal("Concrete", placed.Type.Name));

        var triggers = MapFile.FromInterchange(onInterchange).PolygonTriggers!.Triggers.Where(trigger => trigger.IsWater).ToArray();
        Assert.Equal(9, triggers.Length);

        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = new { root, outputManifestSha256 = OutputManifestSha256, files = inputHashes },
            spans = spans.Select(span => new { span.Id, span.Kind, start = new[] { span.Start.X, span.Start.Y }, end = new[] { span.End.X, span.End.Y }, lengthGameUnits = Vector2.Distance(span.Start, span.End) }),
            delta,
            offObjects = offObjects.Count,
            onObjects = onObjects.Count,
            bridgeObjects = bridgeObjects.Select(placed => new { placed.StableId, placed.Type.Name, placed.RoadType, x = placed.X.Value, y = placed.Y.Value, z = placed.Z.Value }),
            members = new { off = offMembers, on = onMembers },
        });

        var renders = Render(run, frames, off, on, spans, triggers);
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

        return hashes;
    }

    private static Span[] ReadSpans(string payload)
    {
        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payload, diagnostics);
        Assert.NotNull(reader);
        var features = reader!.Metadata.Features.Where(feature => feature.SourceId == BridgesSource).ToArray();
        Assert.Equal(BridgeIds.Length, features.Length);
        return BridgeIds.Select(id =>
        {
            var feature = Assert.Single(features, candidate => candidate.FeatureId.Contains(id, StringComparison.Ordinal));
            var line = Assert.IsType<GeoLineString>(feature.Geometry);
            Assert.Equal(2, line.Positions.Count);
            var start = line.Positions[0].Coordinate;
            var end = line.Positions[1].Coordinate;
            return new Span(id, feature.Kind.ToString(), new Vector2((float)start.X, (float)start.Y), new Vector2((float)end.X, (float)end.Y));
        }).ToArray();
    }

    private static object Render(string run, string frames, string off, string on, Span[] spans, PolygonTrigger[] triggers)
    {
        var userRoot = Path.Combine(run, "user");
        Directory.CreateDirectory(userRoot);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        game.LoadMap(off, [], GameType.SinglePlayer);
        Assert.Empty(game.Scene3D.Bridges);
        Assert.DoesNotContain(game.Scene3D.GameObjects.Objects, gameObject => gameObject.Definition.Name.StartsWith("BridgeTower", StringComparison.Ordinal));
        var offFrames = spans.Select(span => Shoot(game, span, Path.Combine(frames, $"bridge-{span.Id}-off.png"))).ToArray();

        game.LoadMap(on, [], GameType.SinglePlayer);
        var bridges = game.Scene3D.Bridges;
        Assert.Equal(spans.Length, bridges.Length);
        var towers = game.Scene3D.GameObjects.Objects.Where(gameObject => gameObject.Definition.Name.StartsWith("BridgeTower", StringComparison.Ordinal)).ToArray();
        Assert.True(towers.Length >= 4 * spans.Length, $"Bridge tower objects: {towers.Length}; three bridges must spawn twelve.");

        var results = new List<object>();
        for (var index = 0; index < spans.Length; index++)
        {
            var span = spans[index];
            var bridge = bridges.Single(candidate => Vector2.Distance(candidate.LegacyStartPoint, span.Start) < 1f && Vector2.Distance(candidate.LegacyEndPoint, span.End) < 1f);
            var nearestTowers = new[] { span.Start, span.End }
                .Select(endpoint => UnitConversionPolicy.UnscaleLength(towers.Min(tower => Vector2.Distance(new Vector2(tower.Translation.X, tower.Translation.Y), endpoint * S))))
                .ToArray();
            Assert.All(nearestTowers, distance => Assert.True(distance < 120f, $"{span.Id}: nearest tower {distance} units from an endpoint."));

            var middle = (span.Start + span.End) / 2f;
            var water = triggers.Where(trigger => Contains(trigger, middle * S)).ToArray();
            Assert.True(water.Length == 1, $"{span.Id}: the span midpoint lies in {water.Length} water triggers.");
            var waterZ = water[0].Points.Select(point => point.Z).Distinct().Single();
            var deckZ = Math.Min(bridge.StartPositionWithHeight.Z, bridge.EndPositionWithHeight.Z);
            Assert.True(deckZ > waterZ, $"{span.Id}: deck {UnitConversionPolicy.UnscaleLength(deckZ)} is not above the water plane {UnitConversionPolicy.UnscaleLength(waterZ)}.");

            var onFrame = Shoot(game, span, Path.Combine(frames, $"bridge-{span.Id}-on.png"));
            Assert.Equal(offFrames[index].ViewProjection, onFrame.ViewProjection);
            var mask = Envelope(game, span, Math.Max(bridge.StartPositionWithHeight.Z, bridge.EndPositionWithHeight.Z));
            var waterMask = WaterSurface(game, span, triggers);
            var difference = Compare(offFrames[index].Pixels, onFrame.Pixels, mask, waterMask);
            Assert.True(difference.Changed >= MinimumChangedPixels, $"{span.Id}: the bridge changed only {difference.Changed} pixels.");
            Assert.True(difference.OnEnvelopeShare >= EnvelopeShareFloor, $"{span.Id}: only {difference.OnEnvelopeShare:P2} of the changes lie on the bridge envelope.");

            results.Add(new
            {
                span.Id,
                trigger = water[0].Name,
                waterZ = UnitConversionPolicy.UnscaleLength(waterZ),
                deck = new[] { UnitConversionPolicy.UnscaleLength(bridge.StartPositionWithHeight.Z), UnitConversionPolicy.UnscaleLength(bridge.EndPositionWithHeight.Z) },
                clearance = UnitConversionPolicy.UnscaleLength(deckZ - waterZ),
                nearestTowers,
                frames = new { off = offFrames[index].Path, offSha256 = offFrames[index].Sha256, on = onFrame.Path, onSha256 = onFrame.Sha256 },
                envelopePixels = mask.Count(value => value),
                waterSurfacePixels = waterMask.Count(value => value),
                difference,
            });
        }

        return new { bridges = bridges.Length, towers = towers.Length, envelopeShareFloor = EnvelopeShareFloor, minimumChangedPixels = MinimumChangedPixels, spans = results };
    }

    private static Capture Shoot(Game game, Span span, string path)
    {
        var view = game.Scene3D.TacticalView;
        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        view.SnapHeightAboveGround(CloseupHeight * S);
        var middle = (span.Start + span.End) / 2f;
        view.LookAt(new Vector3(middle * S, 0f));
        for (var i = 0; i < 3; i++)
        {
            game.Panel.EnsureFrame(new Rectangle(0, 0, FrameSize, FrameSize));
            game.Render();
        }

        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, target).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, path);
        return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection);
    }

    /// <summary>Projects a box around the span (ground to above the higher deck end) and splats each sample.</summary>
    private static bool[] Envelope(Game game, Span span, float deckTop)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        var along = Vector2.Normalize(span.End - span.Start);
        var across = new Vector2(-along.Y, along.X);
        var length = Vector2.Distance(span.Start, span.End);
        for (var s = -EnvelopeOverhang; s <= length + EnvelopeOverhang; s += 2f)
        {
            for (var t = -EnvelopeHalfWidth; t <= EnvelopeHalfWidth; t += 2f)
            {
                var point = span.Start + (along * s) + (across * t);
                var ground = game.TerrainLogic.GetGroundHeight(point.X * S, point.Y * S);
                var top = Math.Max(ground, deckTop) + (EnvelopeHeight * S);
                for (var z = Math.Min(ground, deckTop) - (10f * S); z <= top; z += 4f * S)
                {
                    var screen = camera.WorldToScreenPoint(new Vector3(point.X * S, point.Y * S, z));
                    if (screen.Z is < 0 or > 1)
                    {
                        continue;
                    }

                    Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), EnvelopeSplatPixels);
                }
            }
        }

        return mask;
    }

    /// <summary>Projects every water trigger surface within the mask radius of the span midpoint at its plane height.</summary>
    private static bool[] WaterSurface(Game game, Span span, PolygonTrigger[] triggers)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        var middle = ((span.Start + span.End) / 2f) * S;
        foreach (var trigger in triggers)
        {
            var z = trigger.Points.Select(point => point.Z).Distinct().Single();
            var minX = Math.Max(trigger.Points.Min(point => point.X), middle.X - (WaterMaskRadius * S));
            var maxX = Math.Min(trigger.Points.Max(point => point.X), middle.X + (WaterMaskRadius * S));
            var minY = Math.Max(trigger.Points.Min(point => point.Y), middle.Y - (WaterMaskRadius * S));
            var maxY = Math.Min(trigger.Points.Max(point => point.Y), middle.Y + (WaterMaskRadius * S));
            for (var x = (float)minX; x <= maxX; x += 1f * S)
            {
                for (var y = (float)minY; y <= maxY; y += 1f * S)
                {
                    var point = new Vector2(x, y);
                    if (!Contains(trigger, point))
                    {
                        continue;
                    }

                    var screen = camera.WorldToScreenPoint(new Vector3(point, z));
                    if (screen.Z is < 0 or > 1)
                    {
                        continue;
                    }

                    Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), WaterSplatPixels);
                }
            }
        }

        return mask;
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

    private static bool Contains(PolygonTrigger trigger, Vector2 point)
    {
        var inside = false;
        var points = trigger.Points;
        var count = points.Length;
        for (int i = 0, j = count - 1; i < count; j = i++)
        {
            var a = points[i];
            var b = points[j];
            if ((a.Y > point.Y) != (b.Y > point.Y)
                && point.X < ((float)(b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static Difference Compare(byte[] before, byte[] after, bool[] mask, bool[] waterMask)
    {
        Assert.Equal(before.Length, after.Length);
        long changed = 0;
        long onEnvelope = 0;
        long waterExcluded = 0;
        for (var pixel = 0; pixel < mask.Length; pixel++)
        {
            var offset = pixel * 4;
            if (before[offset] == after[offset] && before[offset + 1] == after[offset + 1] && before[offset + 2] == after[offset + 2])
            {
                continue;
            }

            if (!mask[pixel] && waterMask[pixel])
            {
                waterExcluded++;
                continue;
            }

            changed++;
            if (mask[pixel])
            {
                onEnvelope++;
            }
        }

        return new Difference(changed, onEnvelope, waterExcluded, changed == 0 ? 0d : (double)onEnvelope / changed);
    }

    private static SortedDictionary<string, string> Members(string package) =>
        new(
            Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
                .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), path => Sha256(File.ReadAllBytes(path))),
            StringComparer.Ordinal);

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

    private sealed record Span(string Id, string Kind, Vector2 Start, Vector2 End);

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection);

    private sealed record Difference(long Changed, long OnEnvelope, long WaterSurfaceExcluded, double OnEnvelopeShare);
}
