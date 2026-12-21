using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1096 installed proof. Imports the derived Sedan manifests with painted paved corridors and
/// with native roads, packages the painted payload and the native payload without and with the
/// road opt-in (water and bridges in all three), and loads them into the installed game. Gates
/// the package delta, the road segment pairs and templates, that road ends meet the bridge
/// endpoints, the engine road networks, and that showing the roads changes pixels only on the
/// projected road strips. Writes only into the fresh run directory.
/// </summary>
internal static class SedanNativeRoadsProofFlow
{
    private const string OutputManifestSha256 = "4f421330cf6d2406696228683e7494a7b8bc15f2170f1a6530e71c43fea52930";
    private const string RoadsSource = "sedan-proof-roads";
    private const string BridgesSource = "sedan-proof-bridges";
    private const string WaterSource = "sedan-proof-water";
    private const string TemplateAttribute = "roadTemplate";

    // Metric cutover scale: proof distances are authored in legacy game units.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const int FrameSize = 1600;

    /// <summary>Predeclared share of the roads-shown changes that must lie on the projected road strips.</summary>
    private const double StripShareFloor = 0.90;

    private const long MinimumChangedPixels = 2000;

    /// <summary>Margin added to each template's half width, in game units, for bends and end caps.</summary>
    private const float StripMargin = 8f;

    private const int StripSplatPixels = 2;

    /// <summary>A road end meets a bridge when one of its segment endpoints lies this close to the bridge endpoint, in game units.</summary>
    private const float BridgeJoinTolerance = 1f;

    private const int WaterSplatPixels = 2;

    private static readonly Dictionary<string, float> TemplateWidths = new(StringComparer.Ordinal)
    {
        ["TwoLaneDarkDotted"] = 35f,
        ["DirtPath1"] = 10f,
    };

    private static readonly CameraShot[] Shots =
    [
        new("aerial", 4500f, -0.6283f, new Vector2(1804.462f, 1804.4622f)),
        new("town-closeup", 700f, null, new Vector2(1580f, 500f)),
    ];

    public static void Run()
    {
        var root = SedanNativeRoadsProofFactAttribute.ProofRoot;
        var run = Environment.GetEnvironmentVariable(SedanNativeRoadsProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(root);
        var textures = Path.Combine(root, "textures-roads.json");
        var paintedPayload = Path.Combine(run, "payload-painted");
        var nativePayload = Path.Combine(run, "payload-native");
        var cli = new List<string>
        {
            RunCli(["import", "--manifest", Path.Combine(root, "manifest-roads-painted.json"), "--out", paintedPayload]),
            RunCli(["import", "--manifest", Path.Combine(root, "manifest-roads-native.json"), "--out", nativePayload]),
        };
        var painted = Path.Combine(run, "package-painted");
        var nativeOff = Path.Combine(run, "package-native-off");
        var nativeOn = Path.Combine(run, "package-native-on");
        string[] common = ["--textures", textures, "--name", "sedan-roads", "--water-source", WaterSource, "--bridge-source", BridgesSource];
        cli.Add(RunCli(["package", "--payload", paintedPayload, "--out", painted, .. common]));
        cli.Add(RunCli(["package", "--payload", nativePayload, "--out", nativeOff, .. common]));
        var onOutput = RunCli(["package", "--payload", nativePayload, "--out", nativeOn, .. common, "--road-source", RoadsSource, "--road-template-attribute", TemplateAttribute]);
        cli.Add(onOutput);
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), string.Concat(cli));
        Assert.Contains("GEO-PKG-033", onOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("GEO-PKG-034", onOutput, StringComparison.Ordinal);

        var offMembers = Members(nativeOff);
        var onMembers = Members(nativeOn);
        var delta = offMembers.Keys.Union(onMembers.Keys, StringComparer.Ordinal)
            .Where(name => !offMembers.TryGetValue(name, out var a) || !onMembers.TryGetValue(name, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(delta);
        Assert.DoesNotContain(delta, name => name.StartsWith("layers/", StringComparison.Ordinal) || name.StartsWith("buildings/", StringComparison.Ordinal) || name.StartsWith("retained/", StringComparison.Ordinal));

        var offObjects = new PackageReader(nativeOff).Read().Objects?.Objects ?? [];
        var onInterchange = new PackageReader(nativeOn).Read();
        var onObjects = onInterchange.Objects!.Objects;
        Assert.DoesNotContain(offObjects, placed => (placed.RoadType & (uint)RoadType.PrimaryType) is (uint)RoadType.Start or (uint)RoadType.End);
        var roadObjects = onObjects.Where(placed => (placed.RoadType & (uint)RoadType.PrimaryType) is (uint)RoadType.Start or (uint)RoadType.End).ToArray();
        Assert.Equal(offObjects.Count + roadObjects.Length, onObjects.Count);
        var segments = Segments(onObjects);
        Assert.Equal(roadObjects.Length, segments.Length * 2);
        Assert.All(segments, segment => Assert.Contains(segment.Template, TemplateWidths.Keys));

        var bridgeEnds = onObjects
            .Where(placed => placed.RoadType is (uint)RoadType.BridgeStart or (uint)RoadType.BridgeEnd)
            .Select(placed => new { placed.StableId, point = new Vector2((float)placed.X.Value, (float)placed.Y.Value) })
            .ToArray();
        Assert.Equal(6, bridgeEnds.Length);
        var roadPoints = segments.SelectMany(segment => new[] { segment.Start, segment.End }).ToArray();
        var bridgeJoins = bridgeEnds
            .Select(end => new { end.StableId, x = end.point.X, y = end.point.Y, nearestRoadEnd = roadPoints.Min(point => Vector2.Distance(point, end.point)) })
            .ToArray();
        Assert.All(bridgeJoins, join => Assert.True(join.nearestRoadEnd <= BridgeJoinTolerance, $"{join.StableId}: nearest road end {join.nearestRoadEnd} units away."));

        var triggers = MapFile.FromInterchange(onInterchange).PolygonTriggers!.Triggers.Where(trigger => trigger.IsWater).ToArray();
        Assert.Equal(9, triggers.Length);

        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = new { root, outputManifestSha256 = OutputManifestSha256, files = inputHashes },
            delta,
            offObjects = offObjects.Count,
            onObjects = onObjects.Count,
            segments = segments.GroupBy(segment => segment.Template).OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => new { count = group.Count(), lengthGameUnits = group.Sum(segment => Vector2.Distance(segment.Start, segment.End)) }),
            bridgeJoins,
            members = new { painted = Members(painted), off = offMembers, on = onMembers },
        });

        var renders = Render(run, frames, painted, nativeOff, nativeOn, segments, triggers);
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

    private static object Render(string run, string frames, string painted, string nativeOff, string nativeOn, Segment[] segments, PolygonTrigger[] triggers)
    {
        var userRoot = Path.Combine(run, "user");
        Directory.CreateDirectory(userRoot);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        game.LoadMap(painted, [], GameType.SinglePlayer);
        Assert.Empty(game.Scene3D.Roads);
        var paintedFrames = Shots.Select(shot => Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-painted.png"))).ToArray();

        game.LoadMap(nativeOff, [], GameType.SinglePlayer);
        Assert.Empty(game.Scene3D.Roads);

        game.LoadMap(nativeOn, [], GameType.SinglePlayer);
        var networks = game.Scene3D.Roads.Select(road => road.DebugName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["Road_DirtPath1", "Road_TwoLaneDarkDotted"], networks.Distinct(StringComparer.Ordinal));

        var results = new List<object>();
        for (var index = 0; index < Shots.Length; index++)
        {
            var shot = Shots[index];
            // One camera setup for both captures: re-aiming lets the terrain-following camera settle a fraction
            // of a unit differently, which shimmers the whole frame.
            Aim(game, shot);
            game.Scene3D.ShowRoads = false;
            var hidden = Grab(game, Path.Combine(frames, $"{shot.Name}-native-hidden.png"));
            game.Scene3D.ShowRoads = true;
            var shown = Grab(game, Path.Combine(frames, $"{shot.Name}-native.png"));
            AssertSameCamera(hidden.ViewProjection, shown.ViewProjection, shot.Name);
            var strips = Strips(game, segments);
            var water = WaterSurface(game, triggers);
            var difference = Compare(hidden.Pixels, shown.Pixels, strips, water);
            var masks = WriteMaskDiagnostic(Path.Combine(frames, $"{shot.Name}-gate-masks.png"), hidden.Pixels, shown.Pixels, strips, water);
            Assert.True(difference.Changed >= MinimumChangedPixels, $"{shot.Name}: the roads changed only {difference.Changed} pixels.");
            Assert.True(difference.OnStripShare >= StripShareFloor, $"{shot.Name}: only {difference.OnStripShare:P2} of the changes lie on the projected road strips.");

            results.Add(new
            {
                shot = shot.Name,
                height = shot.Height,
                pitch = shot.Pitch,
                lookAt = new[] { shot.LookAt.X, shot.LookAt.Y },
                frames = new
                {
                    painted = paintedFrames[index].Path,
                    paintedSha256 = paintedFrames[index].Sha256,
                    hidden = hidden.Path,
                    hiddenSha256 = hidden.Sha256,
                    native = shown.Path,
                    nativeSha256 = shown.Sha256,
                    masks = masks.Path,
                    masksSha256 = masks.Sha256,
                },
                stripPixels = strips.Count(value => value),
                waterSurfacePixels = water.Count(value => value),
                difference,
            });
        }

        return new { networks, stripShareFloor = StripShareFloor, minimumChangedPixels = MinimumChangedPixels, shots = results };
    }

    /// <summary>The terrain-following camera settles to within float noise between captures; a relative error of 1e-4 is far below one pixel.</summary>
    private static void AssertSameCamera(Matrix4x4 expected, Matrix4x4 actual, string shot)
    {
        float[] left = [expected.M11, expected.M12, expected.M13, expected.M14, expected.M21, expected.M22, expected.M23, expected.M24, expected.M31, expected.M32, expected.M33, expected.M34, expected.M41, expected.M42, expected.M43, expected.M44];
        float[] right = [actual.M11, actual.M12, actual.M13, actual.M14, actual.M21, actual.M22, actual.M23, actual.M24, actual.M31, actual.M32, actual.M33, actual.M34, actual.M41, actual.M42, actual.M43, actual.M44];
        for (var index = 0; index < left.Length; index++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(left[index]));
            Assert.True(MathF.Abs(left[index] - right[index]) <= tolerance, $"{shot}: camera element {index} moved from {left[index]} to {right[index]} between the hidden and shown captures.");
        }
    }

    private static Capture Shoot(Game game, CameraShot shot, string path)
    {
        Aim(game, shot);
        return Grab(game, path);
    }

    /// <summary>Sets the shot up twice: the camera height follows the terrain under the previous view.</summary>
    private static void Aim(Game game, CameraShot shot)
    {
        for (var pass = 0; pass < 2; pass++)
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
            RenderFrames(game);
        }
    }

    private static void RenderFrames(Game game)
    {
        for (var i = 0; i < 3; i++)
        {
            game.Panel.EnsureFrame(new Rectangle(0, 0, FrameSize, FrameSize));
            game.Render();
        }
    }

    private static Capture Grab(Game game, string path)
    {
        RenderFrames(game);
        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, target).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, path);
        return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection);
    }

    /// <summary>Projects each segment's strip (template half width plus margin) and a disc at each end onto the ground.</summary>
    private static bool[] Strips(Game game, Segment[] segments)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];

        void Mark(Vector2 point)
        {
            var screen = camera.WorldToScreenPoint(new Vector3(point * S, game.TerrainLogic.GetGroundHeight(point.X * S, point.Y * S)));
            if (screen.Z is >= 0 and <= 1)
            {
                Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), StripSplatPixels);
            }
        }

        foreach (var segment in segments)
        {
            var half = (TemplateWidths[segment.Template] / 2f) + StripMargin;
            var length = Vector2.Distance(segment.Start, segment.End);
            var along = (segment.End - segment.Start) / length;
            var across = new Vector2(-along.Y, along.X);
            for (var s = 0f; s <= length; s += 2f)
            {
                for (var t = -half; t <= half; t += 2f)
                {
                    Mark(segment.Start + (along * s) + (across * t));
                }
            }

            foreach (var end in new[] { segment.Start, segment.End })
            {
                for (var x = -half; x <= half; x += 2f)
                {
                    for (var y = -half; y <= half; y += 2f)
                    {
                        if ((x * x) + (y * y) <= half * half)
                        {
                            Mark(end + new Vector2(x, y));
                        }
                    }
                }
            }
        }

        return mask;
    }

    /// <summary>
    /// Water surfaces scroll their texture with wall-clock time, so two captures differ on every
    /// visible water pixel. Changes on the projected water planes outside the road strips are
    /// excluded from the share gate and reported.
    /// </summary>
    private static bool[] WaterSurface(Game game, PolygonTrigger[] triggers)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        foreach (var trigger in triggers)
        {
            var z = trigger.Points.Select(point => point.Z).Distinct().Single();
            for (var x = (float)trigger.Points.Min(point => point.X); x <= trigger.Points.Max(point => point.X); x += 1f * S)
            {
                for (var y = (float)trigger.Points.Min(point => point.Y); y <= trigger.Points.Max(point => point.Y); y += 1f * S)
                {
                    var point = new Vector2(x, y);
                    if (!Contains(trigger, point))
                    {
                        continue;
                    }

                    var screen = camera.WorldToScreenPoint(new Vector3(point, z));
                    if (screen.Z is >= 0 and <= 1)
                    {
                        Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), WaterSplatPixels);
                    }
                }
            }
        }

        return mask;
    }

    /// <summary>Strips blue, water green, changes on strips yellow, water-excluded changes cyan, counted off-strip changes red.</summary>
    private static (string Path, string Sha256) WriteMaskDiagnostic(string path, byte[] before, byte[] after, bool[] strips, bool[] water)
    {
        using var image = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(FrameSize, FrameSize);
        for (var pixel = 0; pixel < strips.Length; pixel++)
        {
            var offset = pixel * 4;
            var changed = before[offset] != after[offset] || before[offset + 1] != after[offset + 1] || before[offset + 2] != after[offset + 2];
            var grey = (byte)(after[offset + 1] / 3);
            image[pixel % FrameSize, pixel / FrameSize] = (changed, strips[pixel], water[pixel]) switch
            {
                (true, true, _) => new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 255, 0),
                (true, false, true) => new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 255, 255),
                (true, false, false) => new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 0, 0),
                (false, true, _) => new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 0, 160),
                (false, false, true) => new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 100, 0),
                _ => new SixLabors.ImageSharp.PixelFormats.Rgba32(grey, grey, grey),
            };
        }

        SixLabors.ImageSharp.ImageExtensions.SaveAsPng(image, path);
        return (path, Sha256(File.ReadAllBytes(path)));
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

    private static Difference Compare(byte[] before, byte[] after, bool[] strips, bool[] water)
    {
        Assert.Equal(before.Length, after.Length);
        long changed = 0;
        long onStrip = 0;
        long waterExcluded = 0;
        for (var pixel = 0; pixel < strips.Length; pixel++)
        {
            var offset = pixel * 4;
            if (before[offset] == after[offset] && before[offset + 1] == after[offset + 1] && before[offset + 2] == after[offset + 2])
            {
                continue;
            }

            if (!strips[pixel] && water[pixel])
            {
                waterExcluded++;
                continue;
            }

            changed++;
            if (strips[pixel])
            {
                onStrip++;
            }
        }

        return new Difference(changed, onStrip, waterExcluded, changed == 0 ? 0d : (double)onStrip / changed);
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

    private sealed record CameraShot(string Name, float Height, float? Pitch, Vector2 LookAt);

    private sealed record Segment(string Template, Vector2 Start, Vector2 End);

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection);

    private sealed record Difference(long Changed, long OnStrip, long WaterSurfaceExcluded, double OnStripShare);
}
