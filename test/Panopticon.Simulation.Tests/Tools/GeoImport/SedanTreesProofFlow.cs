using System;
using System.Collections.Generic;
using System.Globalization;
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
/// WP1076 installed proof. Imports the trees-off manifest (the pinned R5 water manifest) and the
/// trees-on manifest (plus the reviewed WP1075 point set mapped to installed tree templates),
/// packages both with the water opt-in, and loads them into the installed game. Gates the placed
/// identities against the placement plan, the package delta, terrain contact, identical
/// placements after a fresh reload, and that tree-off/on frame differences fall on the projected
/// trees. Writes only into the fresh run directory.
/// </summary>
internal static class SedanTreesProofFlow
{
    private const string OutputManifestSha256 = "56fd03304582f624f38cd91543215f8a4ff4c4872b2c1daa017e8abac8c509cd";
    private const string WaterSource = "sedan-proof-water";
    private const int FrameSize = 1600;

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const float AerialHeight = 4500f;
    private const float AerialPitch = -0.6283f;
    private const float CloseupHeight = 700f;
    private static readonly Vector3 MapCentre = new(1804.462f, 1804.4622f, 0f);

    /// <summary>Largest allowed gap between a tree's engine height and the terrain under it, in game units.</summary>
    private const float GroundContactTolerance = 0.5f;

    /// <summary>Predeclared share of changed pixels that must lie on the projected trees.</summary>
    private const double TreeShareFloor = 0.90;

    private const long MinimumChangedPixels = 2000;

    /// <summary>Projected tree volume in game units: a cylinder from the ground up, splatted per sample.</summary>
    private const float TreeRadius = 30f;
    private const float TreeHeight = 90f;
    private const int TreeSplatPixels = 3;

    /// <summary>
    /// Water surfaces scroll their texture with wall-clock time, so two captures of the same
    /// map differ on every visible water pixel. The share gate excludes changes on the
    /// projected water surface outside the tree mask and reports the excluded count.
    /// </summary>
    private const int WaterSplatPixels = 2;

    private static readonly string[] Templates = ["TreeBirch01", "TreeMaple1", "TreeOak1"];

    /// <summary>Close-up targets (UTM 31N): review tiles for suburban gardens, roadside and plaza, and the tree-lined avenue.</summary>
    private static readonly (string Name, double Easting, double Northing)[] Closeups =
    [
        ("gardens", 640887.4, 5507593.2),
        ("plaza", 640687.4, 5506993.2),
        ("avenue", 639987.4, 5507093.2),
    ];

    public static void Run()
    {
        var root = SedanTreesProofFactAttribute.ProofRoot;
        var run = Environment.GetEnvironmentVariable(SedanTreesProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);

        var inputHashes = VerifyInputs(root);
        var plan = ReadPlan(root);
        var textures = Path.Combine(root, "textures-water.json");
        var cli = new List<string>();
        string Package(string variant)
        {
            var payload = Path.Combine(run, $"payload-{variant}");
            var package = Path.Combine(run, $"package-{variant}");
            cli.Add(RunCli(["import", "--manifest", Path.Combine(root, $"manifest-{variant}.json"), "--out", payload]));
            cli.Add(RunCli(["package", "--payload", payload, "--textures", textures, "--out", package, "--name", "sedan-trees", "--water-source", WaterSource]));
            return package;
        }

        var off = Package("trees-off");
        var on = Package("trees-on");
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), string.Concat(cli));

        var offMembers = Members(off);
        var onMembers = Members(on);
        var delta = offMembers.Keys.Union(onMembers.Keys, StringComparer.Ordinal)
            .Where(name => !offMembers.TryGetValue(name, out var a) || !onMembers.TryGetValue(name, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(delta);
        Assert.DoesNotContain(delta, name => name.StartsWith("layers/", StringComparison.Ordinal)
            || name.StartsWith("buildings/", StringComparison.Ordinal)
            || name.StartsWith("retained/", StringComparison.Ordinal));

        var offObjects = new PackageReader(off).Read().Objects?.Objects ?? [];
        var onInterchange = new PackageReader(on).Read();
        var onObjects = onInterchange.Objects!.Objects;
        Assert.DoesNotContain(offObjects, placed => IsTree(placed.Type.Name));
        var trees = onObjects.Where(placed => IsTree(placed.Type.Name)).ToArray();
        Assert.Equal(offObjects.Count + trees.Length, onObjects.Count);
        Assert.Equal(
            offObjects.Select(Describe).Order(StringComparer.Ordinal),
            onObjects.Where(placed => !IsTree(placed.Type.Name)).Select(Describe).Order(StringComparer.Ordinal));
        Assert.Equal(plan.Keys.Order(StringComparer.Ordinal), trees.Select(placed => placed.StableId).Order(StringComparer.Ordinal));
        Assert.All(trees, placed =>
        {
            var (template, heading) = plan[placed.StableId];
            Assert.Equal(template, placed.Type.Name);
            Assert.Equal(heading * Math.PI / 180d, placed.OrientationRadians, 6);
        });

        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = new { root, outputManifestSha256 = OutputManifestSha256, files = inputHashes },
            delta,
            offObjects = offObjects.Count,
            onObjects = onObjects.Count,
            trees = trees.Length,
            byTemplate = trees.GroupBy(placed => placed.Type.Name).OrderBy(group => group.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count()),
            members = new { off = offMembers, on = onMembers },
        });

        var triggers = MapFile.FromInterchange(onInterchange).PolygonTriggers!.Triggers.Where(trigger => trigger.IsWater).ToArray();
        Assert.Equal(9, triggers.Length);

        var renders = Render(run, frames, off, on, trees, triggers);
        WriteJson(Path.Combine(receipts, "renders.json"), renders);
    }

    private static bool IsTree(string name) => Templates.Contains(name, StringComparer.Ordinal);

    private static string Describe(PlacedObject placed) =>
        string.Create(CultureInfo.InvariantCulture, $"{placed.StableId}|{placed.Type.Name}|{placed.X.Value}|{placed.Y.Value}|{placed.Z.Value}|{placed.RoadType}");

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

    /// <summary>Tree ID to (template, heading degrees) from the placement KML written by sedan_trees_inputs.py.</summary>
    private static Dictionary<string, (string Template, int Heading)> ReadPlan(string root)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "tree-placement.json")));
        var placed = document.RootElement.GetProperty("placedIds").EnumerateArray().Select(id => id.GetString()!).ToHashSet(StringComparer.Ordinal);
        var kml = File.ReadAllText(Path.Combine(root, "prepared", "sedan-proof-trees.kml"));
        var plan = new Dictionary<string, (string, int)>(StringComparer.Ordinal);
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
            kml, "<Placemark id=\"(?<id>[^\"]+)\">.*?<Data name=\"placement\"><value>(?<template>[^@<]+)@(?<heading>\\d+)</value>", System.Text.RegularExpressions.RegexOptions.Singleline))
        {
            plan.Add(match.Groups["id"].Value, (match.Groups["template"].Value, int.Parse(match.Groups["heading"].Value, CultureInfo.InvariantCulture)));
        }

        Assert.Equal(placed.Order(StringComparer.Ordinal), plan.Keys.Order(StringComparer.Ordinal));
        return plan;
    }

    private static object Render(string run, string frames, string off, string on, PlacedObject[] trees, PolygonTrigger[] triggers)
    {
        var userRoot = Path.Combine(run, "user");
        Directory.CreateDirectory(userRoot);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);

        var targets = Closeups.Select(closeup => (closeup.Name, Target: Nearest(trees, closeup.Easting, closeup.Northing))).ToArray();

        game.LoadMap(off, [], GameType.SinglePlayer);
        var offNonTrees = EngineObjects(game, tree: false);
        Assert.Empty(EngineObjects(game, tree: true));
        var offFrames = new List<Capture> { Shoot(game, null, Path.Combine(frames, "trees-aerial-off.png")) };
        offFrames.AddRange(targets.Select(target => Shoot(game, target.Target, Path.Combine(frames, $"trees-{target.Name}-off.png"))));

        game.LoadMap(on, [], GameType.SinglePlayer);
        var first = EngineObjects(game, tree: true);
        Assert.Equal(trees.Length, first.Length);
        Assert.Equal(offNonTrees, EngineObjects(game, tree: false));
        var contact = game.Scene3D.GameObjects.Objects
            .Where(gameObject => IsTree(gameObject.Definition.Name))
            .Select(gameObject => UnitConversionPolicy.UnscaleLength(Math.Abs(gameObject.Translation.Z - game.TerrainLogic.GetGroundHeight(gameObject.Translation.X, gameObject.Translation.Y))))
            .ToArray();
        Assert.True(contact.Max() <= GroundContactTolerance, $"A tree stands {contact.Max()} units off the terrain.");
        Assert.All(trees, placed => Assert.Equal(0d, placed.Z.Value));

        // Masks are projected with the camera of the frame they gate, so each is built right after its capture.
        var onFrames = new List<Capture>();
        var masks = new List<(bool[] Trees, bool[] Water)>();
        foreach (var (target, path) in targets
            .Select(target => ((PlacedObject?)target.Target, Path.Combine(frames, $"trees-{target.Name}-on.png")))
            .Prepend(((PlacedObject?)null, Path.Combine(frames, "trees-aerial-on.png"))))
        {
            onFrames.Add(Shoot(game, target, path));
            masks.Add((TreeMask(game, trees), WaterSurface(game, triggers)));
        }

        var differences = new List<object>();
        for (var index = 0; index < onFrames.Count; index++)
        {
            var name = index == 0 ? "aerial" : targets[index - 1].Name;
            Assert.Equal(offFrames[index].ViewProjection, onFrames[index].ViewProjection);
            var (mask, waterMask) = masks[index];
            var difference = Compare(offFrames[index].Pixels, onFrames[index].Pixels, mask, waterMask);
            Assert.True(difference.Changed >= MinimumChangedPixels, $"{name}: the trees changed only {difference.Changed} pixels.");
            Assert.True(difference.OnTreeShare >= TreeShareFloor, $"{name}: only {difference.OnTreeShare:P2} of the changes lie on the projected trees.");
            differences.Add(new
            {
                name,
                off = offFrames[index].Path,
                offSha256 = offFrames[index].Sha256,
                on = onFrames[index].Path,
                onSha256 = onFrames[index].Sha256,
                maskShare = (double)mask.Count(value => value) / mask.Length,
                waterSurfacePixels = waterMask.Count(value => value),
                difference,
            });
        }

        game.LoadMap(off, [], GameType.SinglePlayer);
        game.LoadMap(on, [], GameType.SinglePlayer);
        var reloaded = EngineObjects(game, tree: true);
        Assert.Equal(first, reloaded);

        return new
        {
            engineTrees = first.Length,
            groundContact = new { tolerance = GroundContactTolerance, max = contact.Max(), mean = contact.Average() },
            packageZAboveGround = 0d,
            reloadIdentical = true,
            closeups = targets.Select(target => new { target.Name, target.Target.StableId, x = target.Target.X.Value, y = target.Target.Y.Value }),
            treeShareFloor = TreeShareFloor,
            minimumChangedPixels = MinimumChangedPixels,
            frames = differences,
        };
    }

    private static string[] EngineObjects(Game game, bool tree) =>
        game.Scene3D.GameObjects.Objects
            .Where(gameObject => IsTree(gameObject.Definition.Name) == tree)
            .Select(gameObject => string.Create(CultureInfo.InvariantCulture, $"{gameObject.Definition.Name}|{gameObject.Translation.X:F3}|{gameObject.Translation.Y:F3}|{gameObject.Translation.Z:F3}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>The placed tree whose ID-encoded crown centre (0.2 m lattice) is nearest the UTM target.</summary>
    private static PlacedObject Nearest(PlacedObject[] trees, double easting, double northing) =>
        trees.MinBy(placed =>
        {
            var parts = placed.StableId.Split('-');
            var e = long.Parse(parts[2][1..], CultureInfo.InvariantCulture) / 5d;
            var n = long.Parse(parts[3][1..], CultureInfo.InvariantCulture) / 5d;
            return ((e - easting) * (e - easting)) + ((n - northing) * (n - northing));
        })!;

    private static Capture Shoot(Game game, PlacedObject? target, string path)
    {
        var view = game.Scene3D.TacticalView;
        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        if (target is null)
        {
            view.SnapHeightAboveGround(AerialHeight * S);
            view.SetPitch(AerialPitch);
            view.LookAt(MapCentre * S);
        }
        else
        {
            view.SnapHeightAboveGround(CloseupHeight * S);
            view.LookAt(new Vector3((float)target.X.Value * S, (float)target.Y.Value * S, 0f));
        }

        for (var i = 0; i < 3; i++)
        {
            game.Panel.EnsureFrame(new Rectangle(0, 0, FrameSize, FrameSize));
            game.Render();
        }

        var framebuffer = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, framebuffer).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, framebuffer, path);
        return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection);
    }

    /// <summary>Projects a vertical cylinder at every placed tree and splats each sample.</summary>
    private static bool[] TreeMask(Game game, PlacedObject[] trees)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        foreach (var placed in trees)
        {
            var centre = new Vector2((float)placed.X.Value, (float)placed.Y.Value);
            var ground = game.TerrainLogic.GetGroundHeight(centre.X * S, centre.Y * S);
            for (var dx = -TreeRadius; dx <= TreeRadius; dx += 6f)
            {
                for (var dy = -TreeRadius; dy <= TreeRadius; dy += 6f)
                {
                    if ((dx * dx) + (dy * dy) > TreeRadius * TreeRadius)
                    {
                        continue;
                    }

                    for (var z = ground - (5f * S); z <= ground + (TreeHeight * S); z += 10f * S)
                    {
                        var screen = camera.WorldToScreenPoint(new Vector3((centre.X + dx) * S, (centre.Y + dy) * S, z));
                        if (screen.Z is < 0 or > 1)
                        {
                            continue;
                        }

                        Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), TreeSplatPixels);
                    }
                }
            }
        }

        return mask;
    }

    private static void Splat(bool[] mask, int x, int y, int half)
    {
        if (x < -half || y < -half || x >= FrameSize + half || y >= FrameSize + half)
        {
            return;
        }

        for (var row = Math.Max(0, y - half); row <= Math.Min(FrameSize - 1, y + half); row++)
        {
            for (var column = Math.Max(0, x - half); column <= Math.Min(FrameSize - 1, x + half); column++)
            {
                mask[(row * FrameSize) + column] = true;
            }
        }
    }

    /// <summary>Projects every water trigger surface at its plane height.</summary>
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
        long onTrees = 0;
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
                onTrees++;
            }
        }

        return new Difference(changed, onTrees, waterExcluded, changed == 0 ? 0d : (double)onTrees / changed);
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

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection);

    private sealed record Difference(long Changed, long OnTrees, long WaterSurfaceExcluded, double OnTreeShare);
}
