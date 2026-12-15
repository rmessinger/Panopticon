using System;
using System.Collections.Generic;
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
/// Installed-capture half of <see cref="SedanRoadWidthsProofFlow"/>: renders the opt-out and opt-in
/// packages with identical cameras, hides only the paved networks for a third frame, and gates the
/// paved road pixels onto strips of their band width and the old-versus-new changes onto the old and
/// new road and sidewalk strips.
/// </summary>
internal static partial class SedanRoadWidthsProofFlow
{
    private const int FrameSize = 1600;
    private const int ExpectedWaterTriggers = 9;

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>Accepted polygon terrain overlays (parking and pedestrian) in each package.</summary>
    private const int ExpectedOverlayCount = 24;

    /// <summary>Predeclared share of changed pixels that must lie on the projected strips.</summary>
    private const double StripShareFloor = 0.90;

    /// <summary>
    /// Margin added to each road half width (RoadWidth x scale / 2) for bends, joins and end caps, in game
    /// units. It is below half the narrow-to-medium band step (2.3 units), so a paved road drawn one band
    /// wider than mapped spills outside its strip.
    /// </summary>
    private const float StripMargin = 2f;

    private const int StripSplatPixels = 2;

    private const int WaterSplatPixels = 2;

    private const int MaximumSplatHalfSize = 32;

    /// <summary>Predeclared ceiling on the share of frame pixels a strip mask may cover.</summary>
    private const double MaximumStripShare = 0.60;

    private const double MinimumBrightShare = 0.5;

    /// <summary>Tolerance on each network's rendered width against its band, in metres.</summary>
    private const double RenderedWidthTolerance = 0.005;

    private static readonly CameraShot TownCloseup = new("town-closeup", 700f, null, new Vector2(1580f, 600f), 2000);

    /// <summary>The old-town squares (osm-way-564753832 and its neighbours) that WP1149 found ribbon-covered.</summary>
    private static readonly CameraShot Squares = new("squares", 450f, null, new Vector2(1805f, 1306f), 2000);

    private static object CaptureInstalled(
        string run,
        string frames,
        string off,
        string on,
        WidthTable widths,
        Segment[] offSegments,
        Segment[] onSegments)
    {
        var user = Path.Combine(run, "user");
        Directory.CreateDirectory(user);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = user },
            window: null);
        var shots = new[] { TownCloseup, Squares };
        var offCaptures = new Dictionary<string, Capture>(StringComparer.Ordinal);

        game.LoadMap(off, [], GameType.SinglePlayer);
        var offRuntime = PrimeTerrain(game, "off");
        Assert.Equal(["Road_DirtPath1", "Road_Sidewalk", "Road_TwoLaneDarkDotted"], NetworkNames(game).Distinct(StringComparer.Ordinal));
        foreach (var shot in shots)
        {
            offCaptures[shot.Name] = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-off.png"));
        }

        game.LoadMap(on, [], GameType.SinglePlayer);
        var onRuntime = PrimeTerrain(game, "on");
        var roads = game.Scene3D.Roads.ToArray();
        var networkWidths = AssertNetworkWidths(roads, widths);
        var triggers = WaterTriggers(on);
        Assert.Equal(ExpectedWaterTriggers, triggers.Length);

        var oldPaved = offSegments.Where(segment => segment.Template == PavedTemplate).ToArray();
        var newPaved = onSegments.Where(segment => segment.Template == PavedTemplate).ToArray();
        var oldChanged = offSegments.Where(segment => segment.Template is PavedTemplate or SidewalkTemplate).ToArray();
        var newChanged = onSegments.Where(segment => segment.Template is PavedTemplate or SidewalkTemplate).ToArray();

        var bucket = game.Scene3D.RenderScene.GetRenderBucket("Roads");
        var results = new List<object>();
        foreach (var shot in shots)
        {
            var offCapture = offCaptures[shot.Name];
            Aim(game, shot);
            var onCapture = Grab(game, Path.Combine(frames, $"{shot.Name}-on.png"));
            AssertSameCamera(offCapture.ViewProjection, onCapture.ViewProjection, shot.Name, "off", "on");
            HidePaved(bucket, roads);
            var hidden = Grab(game, Path.Combine(frames, $"{shot.Name}-paved-hidden.png"));
            RestoreRoads(bucket, roads);
            AssertSameCamera(onCapture.ViewProjection, hidden.ViewProjection, shot.Name, "on", "paved-hidden");

            var pavedStrips = Strips(game, newPaved);
            var changeStrips = Strips(game, [.. oldChanged, .. newChanged]);
            var oldPavedStrips = Strips(game, oldPaved);
            AssertStripShare(pavedStrips, shot, "paved");
            AssertStripShare(changeStrips, shot, "old and new roads and sidewalks");
            var water = WaterSurface(game, triggers);

            var pavedDifference = Compare(hidden.Pixels, onCapture.Pixels, pavedStrips, water);
            var oldBandDifference = Compare(hidden.Pixels, onCapture.Pixels, oldPavedStrips, water);
            var crossDifference = Compare(offCapture.Pixels, onCapture.Pixels, changeStrips, water);
            var pavedMasks = WriteGateDiagnostic(Path.Combine(frames, $"{shot.Name}-paved-gate-masks.png"), onCapture.Pixels, hidden.Pixels, pavedStrips, water);
            var crossMasks = WriteGateDiagnostic(Path.Combine(frames, $"{shot.Name}-off-on-gate-masks.png"), onCapture.Pixels, offCapture.Pixels, changeStrips, water);
            AssertChangesOnStrips(pavedDifference, shot, "paved-hidden versus on");
            AssertChangesOnStrips(crossDifference, shot, "off versus on");

            results.Add(new
            {
                shot = shot.Name,
                height = shot.Height,
                lookAt = new[] { shot.LookAt.X, shot.LookAt.Y },
                minimumChangedPixels = shot.MinimumChangedPixels,
                frames = new
                {
                    off = new { path = offCapture.Path, sha256 = offCapture.Sha256 },
                    on = new { path = onCapture.Path, sha256 = onCapture.Sha256 },
                    pavedHidden = new { path = hidden.Path, sha256 = hidden.Sha256 },
                    pavedGateMasks = new { path = pavedMasks.Path, sha256 = pavedMasks.Sha256 },
                    offOnGateMasks = new { path = crossMasks.Path, sha256 = crossMasks.Sha256 },
                },
                brightShares = new { off = offCapture.BrightShare, on = onCapture.BrightShare, pavedHidden = hidden.BrightShare },
                stripPixels = new
                {
                    paved = pavedStrips.Count(value => value),
                    oldPaved = oldPavedStrips.Count(value => value),
                    changed = changeStrips.Count(value => value),
                },
                waterSurfacePixels = water.Count(value => value),
                pavedVersusHidden = pavedDifference,
                pavedVersusHiddenOnOldTemplateStrips = oldBandDifference,
                offVersusOn = crossDifference,
            });
        }

        return new
        {
            frameSize = FrameSize,
            packages = new { off = Path.GetFullPath(off), on = Path.GetFullPath(on) },
            networks = networkWidths,
            gates = new
            {
                stripShareFloor = StripShareFloor,
                stripMarginUnits = StripMargin,
                stripSplatPixels = StripSplatPixels,
                maximumStripShare = MaximumStripShare,
                renderedWidthToleranceMeters = RenderedWidthTolerance,
                minimumBrightShare = MinimumBrightShare,
                waterSplatPixels = WaterSplatPixels,
                waterTriggers = triggers.Length,
            },
            terrainOverlays = new { off = offRuntime, on = onRuntime },
            shots = results,
        };
    }

    /// <summary>
    /// Every paved network renders with a width-scaled TwoLaneDarkDotted whose rendered width
    /// (RoadWidth x RoadWidthInTexture) is its band's width; DirtPath1 and Sidewalk stay installed and
    /// draw at the fractions the sidewalk clearance gate assumes.
    /// </summary>
    private static object AssertNetworkWidths(Road[] roads, WidthTable widths)
    {
        var rows = new List<object>();
        foreach (var group in roads.GroupBy(road => road.Template).OrderBy(group => group.Key.Name, StringComparer.Ordinal))
        {
            var template = group.Key;
            // Runtime templates carry RoadWidth in meters.
            var renderedMeters = template.RoadWidth * template.RoadWidthInTexture;
            string band;
            if (template.BaseTemplate is { } baseTemplate)
            {
                Assert.Equal(PavedTemplate, baseTemplate.Name);
                Assert.Equal(widths.RoadWidthInTexture, template.RoadWidthInTexture);
                var match = widths.Bands.SingleOrDefault(candidate => Math.Abs(candidate.RenderedWidthMeters - renderedMeters) <= RenderedWidthTolerance);
                Assert.True(match is not null, $"{template.Name} renders {renderedMeters:F4} m, matching no band.");
                // The installed RoadWidth converts to meters at parse time, exactly as ScaleLength does, then scales like the legacy width did.
                Assert.Equal((float)UnitConversionPolicy.ScaleLength(LegacyRoadWidths.Units[PavedTemplate]) * match!.Scale, template.RoadWidth);
                band = match.Name;
            }
            else
            {
                Assert.Contains(template.Name, new[] { "DirtPath1", SidewalkTemplate });
                Assert.Equal(DrawnFraction[template.Name], template.RoadWidthInTexture);
                band = "installed";
            }

            // The receipt records widths in legacy game units.
            rows.Add(new { template = template.Name, band, networks = group.Count(), roadWidth = (float)UnitConversionPolicy.UnscaleLength(template.RoadWidth), renderedWidthMeters = renderedMeters });
        }

        Assert.DoesNotContain(roads, road => road.Template.Name == PavedTemplate);
        Assert.Equal(widths.Bands.Length, roads.Select(road => road.Template).Where(template => template.BaseTemplate is not null).Distinct().Count());
        return rows;
    }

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
        Assert.True(counters.OverlayCount == ExpectedOverlayCount, $"{label}: TerrainOverlayCount {counters.OverlayCount}, expected {ExpectedOverlayCount}.");
        Assert.True(counters.RenderedCount == ExpectedOverlayCount, $"{label}: RenderedTerrainOverlayCount {counters.RenderedCount}, expected {ExpectedOverlayCount}.");
        return counters;
    }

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

    private static bool IsPaved(Road road) => road.Template.BaseTemplate?.Name == PavedTemplate || road.Template.Name == PavedTemplate;

    private static void HidePaved(RenderBucket bucket, Road[] roads)
    {
        foreach (var road in roads.Where(IsPaved))
        {
            bucket.RemoveObject(road);
        }
    }

    /// <summary>Restores the Roads bucket draw order to Scene3D.Roads order; RemoveObject throws on an absent entry.</summary>
    private static void RestoreRoads(RenderBucket bucket, Road[] roads)
    {
        foreach (var road in roads.Where(candidate => !IsPaved(candidate)))
        {
            bucket.RemoveObject(road);
        }

        foreach (var road in roads)
        {
            bucket.AddObject(road);
        }
    }

    /// <summary>Projects each segment's strip (RoadWidth / 2 plus margin) and a disc at each end onto the ground.</summary>
    private static bool[] Strips(Game game, Segment[] segments)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];

        float GroundHeight(Vector2 ground) => game.TerrainLogic.GetGroundHeight(ground.X, ground.Y);

        void Mark(Vector2 point)
        {
            // Segment geometry is in legacy game units; the camera and the terrain are in meters.
            var ground = point * S;
            var screen = camera.WorldToScreenPoint(new Vector3(ground, GroundHeight(ground)));
            if (screen.Z is >= 0 and <= 1 && screen.X is >= -64 and <= FrameSize + 64 && screen.Y is >= -64 and <= FrameSize + 64)
            {
                var half = SplatHalfSize(game, ground, GroundHeight, 1f * S, StripSplatPixels);
                Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), half);
            }
        }

        foreach (var segment in segments)
        {
            var half = (segment.RoadWidth / 2f) + StripMargin;
            var length = Vector2.Distance(segment.Start, segment.End);
            var along = length == 0f ? Vector2.Zero : (segment.End - segment.Start) / length;
            var across = new Vector2(-along.Y, along.X);
            for (var s = 0f; s <= length; s += 1f)
            {
                for (var t = -half; t <= half; t += 1f)
                {
                    Mark(segment.Start + (along * s) + (across * t));
                }
            }

            foreach (var end in new[] { segment.Start, segment.End })
            {
                for (var x = -half; x <= half; x += 1f)
                {
                    for (var y = -half; y <= half; y += 1f)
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
    /// Water surfaces scroll their texture with wall-clock time, so two captures differ on every visible
    /// water pixel. Changes on the projected water planes outside the strips are excluded and reported.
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

    /// <summary>Splat radius from the projected size of a move of <paramref name="offset"/> meters about a runtime ground point in meters.</summary>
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

    /// <summary>Dimmed frame with changes on strips green, water-excluded changes cyan, other changes red.</summary>
    private static (string Path, string Sha256) WriteGateDiagnostic(string path, byte[] frame, byte[] other, bool[] strips, bool[] water)
    {
        using var image = Image.LoadPixelData<Bgra32>(frame, FrameSize, FrameSize);
        image.Mutate(context => context.Brightness(0.35f));
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < FrameSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < FrameSize; x++)
                {
                    var pixel = (y * FrameSize) + x;
                    if (!Differs(other, frame, pixel))
                    {
                        continue;
                    }

                    row[x] = strips[pixel]
                        ? new Bgra32(60, 220, 60, 255)
                        : water[pixel] ? new Bgra32(0, 220, 220, 255) : new Bgra32(255, 40, 40, 255);
                }
            }
        });
        image.SaveAsPng(path);
        return (path, Sha256(File.ReadAllBytes(path)));
    }

    private static void AssertStripShare(bool[] strips, CameraShot shot, string label)
    {
        var share = strips.Count(value => value) / (double)(FrameSize * FrameSize);
        Assert.True(share <= MaximumStripShare, $"{shot.Name}: the {label} strip mask covers {share:P2} of the frame (ceiling {MaximumStripShare:P0}).");
    }

    private static void AssertChangesOnStrips(Difference difference, CameraShot shot, string comparison)
    {
        Assert.True(difference.Changed >= shot.MinimumChangedPixels,
            $"{shot.Name} ({comparison}): changed only {difference.Changed} counted pixels (minimum {shot.MinimumChangedPixels}).");
        Assert.True(difference.OnStripShare >= StripShareFloor,
            $"{shot.Name} ({comparison}): only {difference.OnStripShare:P2} of the changes lie on the projected strips (floor {StripShareFloor:P0}).");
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

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection, double BrightShare);

    private sealed record Difference(long Changed, long OnStrip, long WaterExcluded, double OnStripShare);

    private sealed record RuntimeCounters(int OverlayCount, int MeshBuildCount, int RenderedCount);
}
