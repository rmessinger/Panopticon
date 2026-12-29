using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Graphics;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Terrain.Decals;
using Panopticon.Tests.Data;
using SixLabors.ImageSharp.Processing;
using Xunit;
using ImageSharpImage = SixLabors.ImageSharp.Image;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class DecalShadowsCaptureTests
{
    private const int Size = 1600;
    private const string Showcase = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1/run-1/package";
    private const string RetailMap = "maps/Tournament Desert/Tournament Desert.map";

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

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
            .Where(drawable => drawable.EffectiveShadow(out _, out _, out _, out _) == Panopticon.Logic.Object.ObjectShadowType.ShadowDecal
                && drawable.HasRenderableModelForShadowDecal)
            .Select(drawable => Vector3.Transform(Vector3.Zero,
                drawable.InstanceMatrix * drawable.GameObject.ModelTransform.Matrix * drawable.GameObject.Transform.Matrix))
            .First(position => !IsWaterAt(game, new Vector2(position.X, position.Y)));
        var retail = CapturePair(game, "retail-tournament-desert", frames, () => RegisteredDecalFootprints(game), 1, 0.90,
            new Vector2(retailTarget.X, retailTarget.Y));
        results[1] = retail;

        File.WriteAllText(Path.Combine(receipts, "capture.json"), JsonSerializer.Serialize(new
        {
            showcasePackage = Showcase,
            manifestSha256 = manifestHash,
            retailMap = RetailMap,
            frames,
            retailCrops = new[]
            {
                Path.Combine(frames, "retail-tournament-desert-off-crop.png"),
                Path.Combine(frames, "retail-tournament-desert-on-crop.png"),
            },
            referenceEvidence = new
            {
                source = "https://github.com/TheSuperHackers/GeneralsGameCode/blob/81a76ad43d47ba861426dd53eaca88e199d4d02d/Generals/Code/GameEngine/Include/Common/ThingTemplate.h",
                size = "ShadowSizeX/Y are documented as world-space extents; W3DProjectedShadow.cpp uses each size with 0.5f to construct either side, so each value is a full width/height.",
                offset = "ShadowOffsetX/Y are documented as world-space offsets of the decal shadow texture; registration applies them to the model origin in world XY.",
                meshCorrection = "Terrain GetPosition already includes sampled elevation. Shadow mesh vertices use sampled height plus the terrain epsilon and retain the exact requested decal rectangle rather than rounding outward to heightmap grid boundaries.",
            },
            captures = results,
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static object CapturePair(Game game, string name, string frames, Func<bool[]> getFootprints, long minimumChanged, double minimumShare, Vector2? lookAt = null)
    {
        AimOnce(game, lookAt ?? new Vector2(1580f * S, 500f * S));
        game.GraphicsSettings = game.GraphicsSettings.WithShadowDecals(false);
        var off = Grab(game, Path.Combine(frames, $"{name}-off.png"));
        Console.WriteLine($"{name} off capture registrations: {game.Scene3D.Terrain.ShadowDecals.Count}, GameData gate: {game.AssetStore.GameData.Current.UseShadowDecals}");
        var footprints = getFootprints();
        game.GraphicsSettings = game.GraphicsSettings.WithShadowDecals(true);
        var on = Grab(game, Path.Combine(frames, $"{name}-on.png"));
        if (name == "retail-tournament-desert")
        {
            WriteRetailDiagnostics(game, Path.Combine(frames, "..", "receipts"));
            WriteRetailCrops(frames);
        }

        Assert.Equal(off.ViewProjection, on.ViewProjection);
        var difference = Compare(off.Pixels, on.Pixels, footprints, WaterMask(game));
        Console.WriteLine($"{name} differences: changed={difference.Changed}, darkening={difference.DarkeningViolations}, waterExcluded={difference.WaterExcluded}, footprintPixels={footprints.Count(value => value)}");
        Assert.True(difference.Changed >= minimumChanged, $"{name}: only {difference.Changed} pixels changed.");
        Assert.True(difference.Share >= minimumShare, $"{name}: only {difference.Share:P2} changed pixels lie within the registered decal footprint mask.");
        Assert.Equal(0, difference.DarkeningViolations);
        return new
        {
            off = new { off.Path, off.Sha256 },
            on = new { on.Path, on.Sha256 },
            changedPixels = difference.Changed,
            footprintShare = difference.Share,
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
            var halfExtents = decal.HalfExtents + new Vector2(20f * S);
            for (var x = decal.Center.X - halfExtents.X; x <= decal.Center.X + halfExtents.X; x += 2f * S)
            {
                for (var y = decal.Center.Y - halfExtents.Y; y <= decal.Center.Y + halfExtents.Y; y += 2f * S)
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

    private static bool[] RegisteredDecalFootprints(Game game)
    {
        var mask = new bool[Size * Size];
        foreach (var decal in game.Scene3D.Terrain.ShadowDecals.Entries)
        {
            var halfExtents = decal.HalfExtents;
            for (var x = decal.Center.X - halfExtents.X; x <= decal.Center.X + halfExtents.X; x += 2f * S)
            {
                for (var y = decal.Center.Y - halfExtents.Y; y <= decal.Center.Y + halfExtents.Y; y += 2f * S)
                {
                    var point = game.Scene3D.Camera.WorldToScreenPoint(new Vector3(x, y, game.TerrainLogic.GetGroundHeight(x, y)));
                    if (point.Z is >= 0 and <= 1)
                    {
                        Splat(mask, (int)MathF.Round(point.X), (int)MathF.Round(point.Y), 2);
                    }
                }
            }
        }

        return mask;
    }

    private static void WriteRetailDiagnostics(Game game, string receipts)
    {
        var entries = game.Scene3D.GameObjects.Objects
            .Select(item => item.Client)
            .OfType<Panopticon.Client.Drawable>()
            .Select(drawable =>
            {
                var shadow = drawable.EffectiveShadow(out var texture, out var sizeX, out var sizeY, out var offset);
                var position = Vector3.Transform(Vector3.Zero,
                    drawable.InstanceMatrix * drawable.GameObject.ModelTransform.Matrix * drawable.GameObject.Transform.Matrix);
                var screen = game.Scene3D.Camera.WorldToScreenPoint(position);
                var hasBounds = drawable.TryGetModelSpaceBounds(out var bounds);
                var decal = game.Scene3D.Terrain.ShadowDecals.Entries.FirstOrDefault(entry => entry.Id == drawable.ID);
                var modelDraw = drawable.DrawModules.ToArray().OfType<Panopticon.Logic.Object.W3dModelDraw>()
                    .FirstOrDefault(module => module.ActiveModelInstanceOrNull != null);
                var modelInstance = modelDraw?.ActiveModelInstanceOrNull;
                // Runtime values are meters; this receipt records game units.
                return new
                {
                    drawable.ID,
                    template = drawable.Definition.Name,
                    shadow = shadow.ToString(),
                    shadowTexture = texture,
                    shadowSizeX = (float)UnitConversionPolicy.UnscaleLength(sizeX),
                    shadowSizeY = (float)UnitConversionPolicy.UnscaleLength(sizeY),
                    shadowOffsetX = (float)UnitConversionPolicy.UnscaleLength(offset.X),
                    shadowOffsetY = (float)UnitConversionPolicy.UnscaleLength(offset.Y),
                    visible = drawable.HasRenderableModelForShadowDecal
                        && (!game.Scene3D.FrustumCulling
                            || drawable.GameObject.Definition.KindOf.Get(Panopticon.Logic.Object.ObjectKinds.NoCollide)
                            || drawable.GameObject.RoughCollider.Intersects(game.Scene3D.Camera.BoundingFrustum)),
                    conditionState = modelDraw?.ActiveConditionState?.StateName,
                    activeModelName = modelInstance?.Model.Name,
                    hasVisibleMesh = drawable.HasRenderableModelForShadowDecal,
                    modelBounds = hasBounds ? new
                    {
                        minX = (float)UnitConversionPolicy.UnscaleLength(bounds.Min.X),
                        minY = (float)UnitConversionPolicy.UnscaleLength(bounds.Min.Y),
                        minZ = (float)UnitConversionPolicy.UnscaleLength(bounds.Min.Z),
                        maxX = (float)UnitConversionPolicy.UnscaleLength(bounds.Max.X),
                        maxY = (float)UnitConversionPolicy.UnscaleLength(bounds.Max.Y),
                        maxZ = (float)UnitConversionPolicy.UnscaleLength(bounds.Max.Z),
                    } : null,
                    decalCenterX = decal is { } d ? (float?)UnitConversionPolicy.UnscaleLength(d.Center.X) : null,
                    decalCenterY = decal is { } dY ? (float?)UnitConversionPolicy.UnscaleLength(dY.Center.Y) : null,
                    decalHalfExtentX = decal is { } dHalfX ? (float?)UnitConversionPolicy.UnscaleLength(dHalfX.HalfExtents.X) : null,
                    decalHalfExtentY = decal is { } dHalfY ? (float?)UnitConversionPolicy.UnscaleLength(dHalfY.HalfExtents.Y) : null,
                    registeredTexture = decal?.Texture,
                    screenX = screen.X,
                    screenY = screen.Y,
                    overlapsReviewedRegion = screen.X is >= 200 and <= 1150 && screen.Y is >= 550 and <= 1000,
                };
            })
            .Where(item => item.overlapsReviewedRegion)
            .ToArray();
        File.WriteAllText(Path.Combine(receipts, "retail-objects.json"),
            JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void WriteRetailCrops(string frames)
    {
        var crop = new SixLabors.ImageSharp.Rectangle(0, 450, Size, 650);
        foreach (var suffix in new[] { "off", "on" })
        {
            var path = Path.Combine(frames, $"retail-tournament-desert-{suffix}.png");
            using var image = ImageSharpImage.Load(path);
            image.Mutate(context => context.Crop(crop));
            using var stream = File.Create(Path.Combine(frames, $"retail-tournament-desert-{suffix}-crop.png"));
            image.Save(stream, new SixLabors.ImageSharp.Formats.Png.PngEncoder());
        }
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
            for (var x = minX; x <= maxX; x += 4f * S)
            {
                for (var y = minY; y <= maxY; y += 4f * S)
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
        view.SnapHeightAboveGround(700f * S);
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
