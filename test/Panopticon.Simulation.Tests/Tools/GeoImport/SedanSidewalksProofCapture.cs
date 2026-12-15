using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Terrain.Roads;
using Panopticon.Tests.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Installed-capture half of <see cref="SedanSidewalksProofFlow"/>: renders before and after frames
/// with identical cameras, hides only the sidewalk networks for a third frame, and gates the changes
/// onto the projected sidewalk strips.
/// </summary>
internal static partial class SedanSidewalksProofFlow
{
    private const int FrameSize = 1600;

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const string SidewalkNetwork = "Road_Sidewalk";
    private const int ExpectedWaterTriggers = 9;

    /// <summary>Accepted polygon terrain overlays (parking and pedestrian) in each package.</summary>
    private const int ExpectedOverlayCount = 24;

    /// <summary>Predeclared share of changed pixels that must lie on the projected sidewalk strips.</summary>
    private const double StripShareFloor = 0.90;

    /// <summary>Margin added to the sidewalk half width for bends and end caps, in game units.</summary>
    private const float StripMargin = 8f;

    private const int StripSplatPixels = 2;

    private const int WaterSplatPixels = 2;

    /// <summary>Upper bound on any splat half size in pixels, so a degenerate projection cannot flood the mask.</summary>
    private const int MaximumSplatHalfSize = 32;

    /// <summary>Predeclared ceiling on the share of frame pixels the strip mask may cover.</summary>
    private const double MaximumStripShare = 0.40;

    /// <summary>Frames below this bright share are treated as a failed load.</summary>
    private const double MinimumBrightShare = 0.5;

    private static readonly CameraShot TownCloseup = new("town-closeup", 700f, null, new Vector2(1580f, 600f), 2000);

    private static readonly CameraShot DefaultIntersection = new("intersection", 320f, null, new Vector2(1569f, 347f), 1000);

    private static CaptureSetup ParseIntersection(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return new CaptureSetup(DefaultIntersection, true, null);
        }

        var parts = value.Split(',');
        Assert.True(parts.Length == 3, $"{SedanSidewalksProofFactAttribute.IntersectionVariable} must be 'x,y,height': {value}");
        var numbers = new float[3];
        for (var index = 0; index < 3; index++)
        {
            var parsed = float.TryParse(parts[index].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number);
            Assert.True(parsed && float.IsFinite(number), $"{SedanSidewalksProofFactAttribute.IntersectionVariable} component {index} is not a finite number: {value}");
            numbers[index] = number;
        }

        return new CaptureSetup(new CameraShot("intersection", numbers[2], null, new Vector2(numbers[0], numbers[1]), DefaultIntersection.MinimumChangedPixels), false, value);
    }

    private static object CaptureInstalled(string run, string frames, string before, string after, Segment[] sidewalks, CaptureSetup intersection)
    {
        var user = Path.Combine(run, "user");
        Directory.CreateDirectory(user);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = user },
            window: null);
        var shots = new[] { TownCloseup, intersection.Shot };
        var beforeCaptures = new Dictionary<string, Capture>(StringComparer.Ordinal);

        game.LoadMap(before, [], GameType.SinglePlayer);
        var beforeRuntime = PrimeTerrain(game, "before");
        Assert.Equal(["Road_DirtPath1", "Road_TwoLaneDarkDotted"], NetworkNames(game).Distinct(StringComparer.Ordinal));
        foreach (var shot in shots)
        {
            beforeCaptures[shot.Name] = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-before.png"));
        }

        game.LoadMap(after, [], GameType.SinglePlayer);
        var afterRuntime = PrimeTerrain(game, "after");
        var roads = game.Scene3D.Roads.ToArray();
        Assert.Equal(["Road_DirtPath1", "Road_Sidewalk", "Road_TwoLaneDarkDotted"], NetworkNames(game).Distinct(StringComparer.Ordinal));
        var triggers = WaterTriggers(after);
        Assert.Equal(ExpectedWaterTriggers, triggers.Length);

        var bucket = game.Scene3D.RenderScene.GetRenderBucket("Roads");
        var results = new List<object>();
        foreach (var shot in shots)
        {
            var beforeCapture = beforeCaptures[shot.Name];
            Aim(game, shot);
            var afterCapture = Grab(game, Path.Combine(frames, $"{shot.Name}-after.png"));
            AssertSameCamera(beforeCapture.ViewProjection, afterCapture.ViewProjection, shot.Name, "before", "after");
            HideSidewalks(bucket, roads);
            var hidden = Grab(game, Path.Combine(frames, $"{shot.Name}-sidewalks-hidden.png"));
            RestoreRoads(bucket, roads);
            AssertSameCamera(afterCapture.ViewProjection, hidden.ViewProjection, shot.Name, "after", "sidewalks-hidden");

            var strips = Strips(game, sidewalks);
            var stripShare = strips.Count(value => value) / (double)(FrameSize * FrameSize);
            Assert.True(stripShare <= MaximumStripShare, $"{shot.Name}: the strip mask covers {stripShare:P2} of the frame (ceiling {MaximumStripShare:P0}).");
            var water = WaterSurface(game, triggers);
            var sidewalkDifference = Compare(hidden.Pixels, afterCapture.Pixels, strips, water);
            var crossDifference = Compare(beforeCapture.Pixels, afterCapture.Pixels, strips, water);
            var masks = WriteGateDiagnostic(Path.Combine(frames, $"{shot.Name}-gate-masks.png"), afterCapture.Pixels, hidden.Pixels, strips, water);
            AssertChangesOnStrips(sidewalkDifference, shot, "sidewalks-hidden versus after");
            AssertChangesOnStrips(crossDifference, shot, "before versus after");

            results.Add(new
            {
                shot = shot.Name,
                height = shot.Height,
                pitch = shot.Pitch,
                lookAt = new[] { shot.LookAt.X, shot.LookAt.Y },
                minimumChangedPixels = shot.MinimumChangedPixels,
                frames = new
                {
                    before = new { path = beforeCapture.Path, sha256 = beforeCapture.Sha256 },
                    after = new { path = afterCapture.Path, sha256 = afterCapture.Sha256 },
                    sidewalksHidden = new { path = hidden.Path, sha256 = hidden.Sha256 },
                    gateMasks = new { path = masks.Path, sha256 = masks.Sha256 },
                },
                brightShares = new { before = beforeCapture.BrightShare, after = afterCapture.BrightShare, sidewalksHidden = hidden.BrightShare },
                stripPixels = strips.Count(value => value),
                stripShare,
                maximumStripShare = MaximumStripShare,
                waterSurfacePixels = water.Count(value => value),
                sidewalksVersusHidden = sidewalkDifference,
                beforeVersusAfter = crossDifference,
            });
        }

        return new
        {
            frameSize = FrameSize,
            packages = new { before = Path.GetFullPath(before), after = Path.GetFullPath(after) },
            networks = new
            {
                names = NetworkNames(game).Distinct(StringComparer.Ordinal).ToArray(),
                sidewalk = roads.Count(road => road.DebugName == SidewalkNetwork),
                total = roads.Length,
            },
            gates = new
            {
                stripShareFloor = StripShareFloor,
                minimumBrightShare = MinimumBrightShare,
                stripSplatPixels = StripSplatPixels,
                stripMarginUnits = StripMargin,
                sidewalkHalfWidthUnits = (LegacyRoadWidths.Units[SidewalkTemplate] / 2f) + StripMargin,
                waterSplatPixels = WaterSplatPixels,
                waterTriggers = triggers.Length,
            },
            intersection = new
            {
                pinned = intersection.Pinned,
                lookAt = new[] { intersection.Shot.LookAt.X, intersection.Shot.LookAt.Y },
                height = intersection.Shot.Height,
                @override = intersection.Override,
            },
            terrainOverlays = new
            {
                before = RuntimeReceipt(beforeRuntime),
                after = RuntimeReceipt(afterRuntime),
            },
            shots = results,
        };
    }

    /// <summary>Terrain update once per load, mirroring Scene3D's logic tick with a zero delta, then one render.</summary>
    private static RuntimeCounters PrimeTerrain(Game game, string label)
    {
        game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
        var terrain = game.Scene3D.Terrain ?? throw new InvalidOperationException($"{label}: the loaded map has no terrain.");
        terrain.Update(
            game.Scene3D.Waters,
            TimeInterval.Zero,
            game.EffectiveGraphicsSettings,
            game.Scene3D.Camera,
            game.AssetStore.GameData.Current.UseShadowDecals);
        game.Render();
        var counters = new RuntimeCounters(terrain.TerrainOverlayCount, terrain.TerrainOverlayMeshBuildCount, terrain.RenderedTerrainOverlayCount);
        Assert.True(counters.OverlayCount == ExpectedOverlayCount,
            $"{label}: TerrainOverlayCount {counters.OverlayCount}, expected {ExpectedOverlayCount}.");
        Assert.True(counters.RenderedCount == ExpectedOverlayCount,
            $"{label}: RenderedTerrainOverlayCount {counters.RenderedCount}, expected {ExpectedOverlayCount}.");
        Assert.True(counters.MeshBuildCount >= 1, $"{label}: no terrain overlay mesh was built.");
        return counters;
    }

    private static object RuntimeReceipt(RuntimeCounters counters) => new
    {
        TerrainOverlayCount = counters.OverlayCount,
        TerrainOverlayMeshBuildCount = counters.MeshBuildCount,
        RenderedTerrainOverlayCount = counters.RenderedCount,
    };

    private static string[] NetworkNames(Game game) =>
        game.Scene3D.Roads.Select(road => road.DebugName).Order(StringComparer.Ordinal).ToArray();

    private static PolygonTrigger[] WaterTriggers(string package)
    {
        var model = new PackageReader(package).Read();
        return MapFile.FromInterchange(model).PolygonTriggers!.Triggers
            .Where(trigger => trigger.IsWater)
            .ToArray();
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
            game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
            game.Render();
        }
    }

    private static Capture Grab(Game game, string path)
    {
        RenderFrames(game);
        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, target).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, path);
        var bright = BrightShare(pixels);
        Assert.True(bright >= MinimumBrightShare, $"{path} is mostly black: bright share {bright:F4}.");
        return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection, bright);
    }

    /// <summary>Removes only the sidewalk networks from the Roads bucket; the other roads stay drawn.</summary>
    private static void HideSidewalks(RenderBucket bucket, Road[] roads)
    {
        foreach (var sidewalk in roads.Where(candidate => candidate.DebugName == SidewalkNetwork))
        {
            bucket.RemoveObject(sidewalk);
        }
    }

    /// <summary>
    /// Restores the Roads bucket draw order to Scene3D.Roads order. Sidewalks are already out of the
    /// bucket, and RenderList.RemoveObject throws on an absent entry, so only the remaining roads are removed.
    /// </summary>
    private static void RestoreRoads(RenderBucket bucket, Road[] roads)
    {
        foreach (var road in roads.Where(candidate => candidate.DebugName != SidewalkNetwork))
        {
            bucket.RemoveObject(road);
        }

        foreach (var road in roads)
        {
            bucket.AddObject(road);
        }
    }

    /// <summary>Projects each sidewalk strip (half width plus margin) and a disc at each end onto the ground.</summary>
    private static bool[] Strips(Game game, Segment[] sidewalks)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        var half = (LegacyRoadWidths.Units[SidewalkTemplate] / 2f) + StripMargin;

        float GroundHeight(Vector2 ground) => game.TerrainLogic.GetGroundHeight(ground.X, ground.Y);

        void Mark(Vector2 point)
        {
            // Segment geometry is in legacy game units; the camera and the terrain are in meters.
            var ground = point * S;
            var screen = camera.WorldToScreenPoint(new Vector3(ground, GroundHeight(ground)));
            if (screen.Z is >= 0 and <= 1)
            {
                var half = SplatHalfSize(game, ground, GroundHeight, 2f * S, StripSplatPixels);
                Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), half);
            }
        }

        foreach (var segment in sidewalks)
        {
            var length = Vector2.Distance(segment.Start, segment.End);
            var along = length == 0f ? Vector2.Zero : (segment.End - segment.Start) / length;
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
    /// visible water pixel. Changes on the projected water planes outside the strips are excluded
    /// from the share gate and reported.
    /// </summary>
    private static bool[] WaterSurface(Game game, PolygonTrigger[] triggers)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        foreach (var trigger in triggers)
        {
            var z = trigger.Points.Select(point => point.Z).Distinct().Single();

            // Trigger points are runtime meters; the sampling step is one legacy game unit.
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
                        var half = SplatHalfSize(game, point, _ => z, 1f * S, WaterSplatPixels);
                        Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), half);
                    }
                }
            }
        }

        return mask;
    }

    private static bool Contains(PolygonTrigger trigger, Vector2 point)
    {
        var inside = false;
        var points = trigger.Points;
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

    /// <summary>
    /// Splat half size in pixels for a runtime ground point in meters: the larger of the minimum and half the projected
    /// pixel step of an <paramref name="offset"/>-meter move east or north, so samples stay joined at low cameras.
    /// </summary>
    private static int SplatHalfSize(Game game, Vector2 point, Func<Vector2, float> height, float offset, int minimum)
    {
        var camera = game.Scene3D.Camera;
        Vector2 Screen(Vector2 ground)
        {
            var screen = camera.WorldToScreenPoint(new Vector3(ground, height(ground)));
            return new Vector2(screen.X, screen.Y);
        }

        var centre = Screen(point);
        var east = Screen(point + new Vector2(offset, 0f));
        var north = Screen(point + new Vector2(0f, offset));
        if (!IsFinite(centre) || !IsFinite(east) || !IsFinite(north))
        {
            return minimum;
        }

        var reach = MathF.Max(Vector2.Distance(centre, east), Vector2.Distance(centre, north));
        return Math.Min(MaximumSplatHalfSize, Math.Max(minimum, (int)MathF.Min(MathF.Ceiling(reach / 2f), MaximumSplatHalfSize)));
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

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

    private static bool Differs(byte[] before, byte[] after, int pixel)
    {
        var offset = pixel * 4;
        return before[offset] != after[offset] || before[offset + 1] != after[offset + 1] || before[offset + 2] != after[offset + 2];
    }

    private static Difference Compare(byte[] before, byte[] after, bool[] strips, bool[] water)
    {
        Assert.Equal(before.Length, after.Length);
        long changed = 0;
        long onStrip = 0;
        long waterExcluded = 0;
        for (var pixel = 0; pixel < strips.Length; pixel++)
        {
            if (!Differs(before, after, pixel))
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

    /// <summary>Shares of the dimmed after frame: changes on strips green, water-excluded changes cyan, other changes red.</summary>
    private static (string Path, string Sha256) WriteGateDiagnostic(string path, byte[] after, byte[] hidden, bool[] strips, bool[] water)
    {
        using var image = Image.LoadPixelData<Bgra32>(after, FrameSize, FrameSize);
        image.Mutate(context => context.Brightness(0.35f));
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < FrameSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < FrameSize; x++)
                {
                    var pixel = (y * FrameSize) + x;
                    if (!Differs(hidden, after, pixel))
                    {
                        continue;
                    }

                    if (strips[pixel])
                    {
                        row[x] = new Bgra32(60, 220, 60, 255);
                    }
                    else if (water[pixel])
                    {
                        row[x] = new Bgra32(0, 220, 220, 255);
                    }
                    else
                    {
                        row[x] = new Bgra32(255, 40, 40, 255);
                    }
                }
            }
        });
        image.SaveAsPng(path);
        return (path, Sha256(File.ReadAllBytes(path)));
    }

    private static void AssertChangesOnStrips(Difference difference, CameraShot shot, string comparison)
    {
        Assert.True(difference.Changed >= shot.MinimumChangedPixels,
            $"{shot.Name} ({comparison}): changed only {difference.Changed} counted pixels (minimum {shot.MinimumChangedPixels}).");
        Assert.True(difference.OnStripShare >= StripShareFloor,
            $"{shot.Name} ({comparison}): only {difference.OnStripShare:P2} of the changes lie on the projected sidewalk strips (floor {StripShareFloor:P0}).");
    }

    /// <summary>The terrain-following camera settles to within float noise between captures; a relative error of 1e-4 is far below one pixel.</summary>
    private static void AssertSameCamera(Matrix4x4 expected, Matrix4x4 actual, string shot, string left, string right)
    {
        float[] leftElements = [expected.M11, expected.M12, expected.M13, expected.M14, expected.M21, expected.M22, expected.M23, expected.M24, expected.M31, expected.M32, expected.M33, expected.M34, expected.M41, expected.M42, expected.M43, expected.M44];
        float[] rightElements = [actual.M11, actual.M12, actual.M13, actual.M14, actual.M21, actual.M22, actual.M23, actual.M24, actual.M31, actual.M32, actual.M33, actual.M34, actual.M41, actual.M42, actual.M43, actual.M44];
        for (var index = 0; index < leftElements.Length; index++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(leftElements[index]));
            Assert.True(MathF.Abs(leftElements[index] - rightElements[index]) <= tolerance,
                $"{shot}: camera element {index} moved from {leftElements[index]} ({left}) to {rightElements[index]} ({right}).");
        }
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

    private sealed record CameraShot(string Name, float Height, float? Pitch, Vector2 LookAt, long MinimumChangedPixels);

    /// <summary>The intersection shot, with whether it is the pinned default or a raw <c>x,y,height</c> override.</summary>
    private sealed record CaptureSetup(CameraShot Shot, bool Pinned, string? Override);

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection, double BrightShare);

    private sealed record Difference(long Changed, long OnStrip, long WaterExcluded, double OnStripShare);

    private sealed record RuntimeCounters(int OverlayCount, int MeshBuildCount, int RenderedCount);
}
