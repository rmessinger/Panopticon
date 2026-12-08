using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Panopticon.Graphics;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Terrain.Decals;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

public sealed class DecalShadowsCaptureTests
{
    private const int Size = 1600;
    private const string Showcase = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1/run-1/package";
    private const string RetailMap = "maps/Tournament Desert/Tournament Desert.map";

    [DecalShadowsCaptureFact, Trait("Category", "Interactive")]
    public void ShowcaseAndRetailMaps_RenderDarkeningShadowDecals()
    {
        var run = Environment.GetEnvironmentVariable(DecalShadowsCaptureFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(),
            $"Refusing to reuse a non-empty capture run directory: {run}");
        var frames = Path.Combine(run, "frames");
        var receipts = Path.Combine(run, "receipts");
        Directory.CreateDirectory(frames);
        Directory.CreateDirectory(receipts);
        var manifestHash = Hash(File.ReadAllBytes(Path.Combine(Showcase, "manifest.json")));
        var results = new object[2];
        var userRoot = Path.Combine(run, "user");
        Directory.CreateDirectory(userRoot);

        using var game = new Game(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals), preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot }, window: null);
        game.Panel.EnsureFrame(new Rectangle(0, 0, Size, Size));

        game.LoadMap(Showcase, [], GameType.SinglePlayer);
        game.EnableFixedRenderTimestep();
        var showcase = CapturePair(game, "showcase", frames, () => TreeFootprints(game), 2000, 0.90);
        results[0] = showcase;

        game.LoadMap(RetailMap, [], GameType.SinglePlayer);
        var retailTarget = game.Scene3D.GameObjects.Objects
            .Select(item => item.Client)
            .OfType<Panopticon.Client.Drawable>()
            .Where(drawable => drawable.EffectiveShadow(out _, out _, out _) == Panopticon.Logic.Object.ObjectShadowType.ShadowDecal)
            .Select(drawable => drawable.GameObject.Transform.Translation)
            .First(position => !IsWaterAt(game, new Vector2(position.X, position.Y)));
        var retail = CapturePair(game, "retail-tournament-desert", frames, () => TreeFootprints(game), 1, 0,
            new Vector2(retailTarget.X, retailTarget.Y));
        results[1] = retail;

        File.WriteAllText(Path.Combine(receipts, "capture.json"), JsonSerializer.Serialize(new
        {
            showcasePackage = Showcase,
            manifestSha256 = manifestHash,
            retailMap = RetailMap,
            frames,
            captures = results,
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static object CapturePair(Game game, string name, string frames, Func<bool[]> getFootprints, long minimumChanged, double minimumShare, Vector2? lookAt = null)
    {
        AimOnce(game, lookAt ?? new Vector2(1580, 500));
        game.GraphicsSettings = game.GraphicsSettings.WithShadowDecals(false);
        var off = Grab(game, Path.Combine(frames, $"{name}-off.png"));
        Console.WriteLine($"{name} off capture registrations: {game.Scene3D.Terrain.ShadowDecals.Count}, GameData gate: {game.AssetStore.GameData.Current.UseShadowDecals}");
        var footprints = getFootprints();
        game.GraphicsSettings = game.GraphicsSettings.WithShadowDecals(true);
        var on = Grab(game, Path.Combine(frames, $"{name}-on.png"));
        Assert.Equal(off.ViewProjection, on.ViewProjection);
        var difference = Compare(off.Pixels, on.Pixels, footprints, WaterMask(game));
        Console.WriteLine($"{name} differences: changed={difference.Changed}, darkening={difference.DarkeningViolations}, waterExcluded={difference.WaterExcluded}, treePixels={footprints.Count(value => value)}");
        Assert.True(difference.Changed >= minimumChanged, $"{name}: only {difference.Changed} pixels changed.");
        Assert.True(difference.Share >= minimumShare, $"{name}: only {difference.Share:P2} changed pixels lie in tree footprints.");
        Assert.Equal(0, difference.DarkeningViolations);
        return new
        {
            off = new { off.Path, off.Sha256 },
            on = new { on.Path, on.Sha256 },
            changedPixels = difference.Changed,
            treeFootprintShare = difference.Share,
            darkeningViolations = difference.DarkeningViolations,
            waterPixelsExcluded = difference.WaterExcluded,
        };
    }

    private static bool[] TreeFootprints(Game game)
    {
        var treeIds = game.Scene3D.GameObjects.Objects
            .Where(item => item.Client is Panopticon.Client.Drawable drawable
                && drawable.Definition.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase))
            .Select(item => ((Panopticon.Client.Drawable)item.Client).ID)
            .ToHashSet();
        var mask = new bool[Size * Size];
        foreach (var decal in game.Scene3D.Terrain.ShadowDecals.Entries.Where(entry => treeIds.Contains(entry.Id)))
        {
            var halfExtents = decal.HalfExtents + new Vector2(20);
            for (var x = decal.Center.X - halfExtents.X; x <= decal.Center.X + halfExtents.X; x += 2f)
            {
                for (var y = decal.Center.Y - halfExtents.Y; y <= decal.Center.Y + halfExtents.Y; y += 2f)
                {
                    var point = game.Scene3D.Camera.WorldToScreenPoint(new Vector3(x, y, game.TerrainLogic.GetGroundHeight(x, y)));
                    if (point.Z is >= 0 and <= 1)
                    {
                        Splat(mask, (int)MathF.Round(point.X), (int)MathF.Round(point.Y), 5);
                    }
                }
            }
        }

        return mask;
    }

    private static bool[] WaterMask(Game game)
    {
        var mask = new bool[Size * Size];
        var triggers = game.Scene3D.MapFile.PolygonTriggers?.Triggers ?? [];
        foreach (var trigger in triggers.Where(trigger => trigger.IsWater))
        {
            var points = trigger.Points;
            var minX = (float)points.Min(point => point.X);
            var maxX = (float)points.Max(point => point.X);
            var minY = (float)points.Min(point => point.Y);
            var maxY = (float)points.Max(point => point.Y);
            var z = points[0].Z;
            for (var x = minX; x <= maxX; x += 4)
            {
                for (var y = minY; y <= maxY; y += 4)
                {
                    var p = new Vector2(x, y);
                    if (!Inside(points, p))
                    {
                        continue;
                    }

                    var screen = game.Scene3D.Camera.WorldToScreenPoint(new Vector3(p, z));
                    if (screen.Z is >= 0 and <= 1)
                    {
                        Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), 10);
                    }
                }
            }
        }

        return mask;
    }

    private static bool IsWaterAt(Game game, Vector2 point) =>
        game.Scene3D.MapFile.PolygonTriggers?.Triggers
            .Where(trigger => trigger.IsWater)
            .Any(trigger => Inside(trigger.Points, point)) ?? false;

    private static bool Inside(Point3D[] points, Vector2 point)
    {
        var inside = false;
        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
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

    private static void AimOnce(Game game, Vector2 lookAt)
    {
        var view = game.Scene3D.TacticalView;
        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        view.SnapHeightAboveGround(700);
        view.LookAt(new Vector3(lookAt, 0));
        RenderFrames(game);
    }

    private static Capture Grab(Game game, string path)
    {
        game.Panel.EnsureFrame(new Rectangle(0, 0, Size, Size));
        game.Render();
        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, target).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, path);
        return new Capture(path, Hash(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection);
    }

    private static void RenderFrames(Game game)
    {
        for (var i = 0; i < 3; i++)
        {
            game.Panel.EnsureFrame(new Rectangle(0, 0, Size, Size));
            game.Render();
        }
    }

    private static (long Changed, double Share, long DarkeningViolations, long WaterExcluded) Compare(byte[] off, byte[] on, bool[] footprint, bool[] water)
    {
        long changed = 0;
        long within = 0;
        long violations = 0;
        long waterExcluded = 0;
        for (var pixel = 0; pixel < footprint.Length; pixel++)
        {
            var offset = pixel * 4;
            if (off[offset] == on[offset] && off[offset + 1] == on[offset + 1] && off[offset + 2] == on[offset + 2])
            {
                continue;
            }

            if (water[pixel])
            {
                waterExcluded++;
                continue;
            }

            changed++;
            if (footprint[pixel])
            {
                within++;
            }

            var offLum = off[offset] + off[offset + 1] + off[offset + 2];
            var onLum = on[offset] + on[offset + 1] + on[offset + 2];
            if (onLum > offLum)
            {
                violations++;
            }
        }

        return (changed, changed == 0 ? 0 : (double)within / changed, violations, waterExcluded);
    }

    private static void Splat(bool[] mask, int x, int y, int radius)
    {
        for (var row = Math.Max(0, y - radius); row <= Math.Min(Size - 1, y + radius); row++)
        {
            for (var column = Math.Max(0, x - radius); column <= Math.Min(Size - 1, x + radius); column++)
            {
                mask[row * Size + column] = true;
            }
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection);
}
