using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Tests.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Installed-capture half of <see cref="SedanEdgeStructuresProofFlow"/>. Renders the before package and
/// the after package from identical cameras, each in its own Game instance, masks the projected
/// silhouettes of the omitted buildings, and measures the changed pixels against that mask. Measurements
/// are returned before any gate is asserted.
/// </summary>
internal static partial class SedanEdgeStructuresProofFlow
{
    private const int FrameSize = 1600;
    private const int ExpectedWaterTriggers = 9;

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>Accepted polygon terrain overlays (parking and pedestrian) in each package.</summary>
    private const int ExpectedOverlayCount = 24;

    // Gate constants are predeclared for the first run. The Engineer pins measured values after exploratory runs.
    private const double OnMaskShareFloor = 0.97;
    private const double MaximumMaskShare = 0.60;
    private const double MinimumBrightShare = 0.35;
    private const int MaskMarginPixels = 8;
    private const int MaskSplatPixels = 2;

    /// <summary>Wider splat on the ground contact so shadows and base contact count as on-mask.</summary>
    private const int MaskGroundSplatPixels = 6;

    /// <summary>Sampling step over each footprint, in game units.</summary>
    private const double MaskSampleSpacing = 2d;

    /// <summary>Cast-shadow reach of an omitted building in multiples of its height, in game units.</summary>
    private const double ShadowReachFactor = 3.0;

    /// <summary>Rings of ground marks around each sample, at 1/4 .. 4/4 of the shadow reach.</summary>
    private const int ShadowRingSteps = 4;

    private const int ShadowDirections = 8;

    private const int WaterSplatPixels = 2;
    private const int MaximumSplatHalfSize = 32;

    private static readonly CameraShot WestBlock = new("west-block", Height: 300f, Pitch: null, Angle: null, LookAt: new Vector2(140f, 2900f), MinimumChangedPixels: 200_000);

    private static readonly CameraShot WestRow = new("west-row", Height: 450f, Pitch: null, Angle: null, LookAt: new Vector2(150f, 1230f), MinimumChangedPixels: 20_000);

    private static readonly CameraShot[] Shots = [WestBlock, WestRow];

    private static (object Receipt, ShotResult[] Results) CaptureInstalled(
        string run,
        string frames,
        string beforePackage,
        string afterPackage,
        IReadOnlyList<GeneratedBuilding> omitted)
    {
        var shots = ShotsFromEnvironment();
        var userBefore = Path.Combine(run, "user-before");
        var userAfter = Path.Combine(run, "user-after");
        Directory.CreateDirectory(userBefore);
        Directory.CreateDirectory(userAfter);

        // The before pass disposes its Game on return, so the after pass starts with a fresh instance.
        var (beforeCaptures, beforeRuntime) = CaptureBeforePass(userBefore, frames, beforePackage, shots);

        using var game = NewGame(userAfter);
        game.LoadMap(afterPackage, [], GameType.SinglePlayer);
        var afterRuntime = PrimeTerrain(game, "after");
        var triggers = WaterTriggers(afterPackage);

        var results = new List<ShotResult>();
        foreach (var shot in shots)
        {
            var before = beforeCaptures[shot.Name];
            Aim(game, shot);
            var after = Grab(game, Path.Combine(frames, $"{shot.Name}-after.png"));
            var cameraMatches = SameCamera(before.ViewProjection, after.ViewProjection);

            var silhouette = SilhouetteMask(game, omitted);
            var mask = Dilate(silhouette, MaskMarginPixels);
            var water = WaterSurface(game, triggers);
            var difference = Compare(before.Pixels, after.Pixels, mask, water);
            var gate = WriteGateDiagnostic(Path.Combine(frames, $"{shot.Name}-gate-mask.png"), after.Pixels, before.Pixels, mask, water);

            results.Add(new ShotResult(
                shot,
                before,
                after,
                gate.Path,
                gate.Sha256,
                cameraMatches,
                silhouette.Count(value => value),
                mask.Count(value => value),
                water.Count(value => value),
                triggers.Length,
                difference));
        }

        var receipt = new
        {
            beforeCommit = SedanEdgeStructuresProofFactAttribute.BeforeCommit,
            capture = "one Game instance per package",
            userRoots = new { before = userBefore, after = userAfter },
            note = "A second Game.LoadMap inside one Game instance renders no generated buildings on main 43821f2c3 (pre-existing, reported separately); each package is loaded into its own Game.",
            frameSize = FrameSize,
            terrainOverlays = new { before = beforeRuntime, after = afterRuntime },
            gates = new
            {
                onMaskShareFloor = OnMaskShareFloor,
                maximumMaskShare = MaximumMaskShare,
                minimumBrightShare = MinimumBrightShare,
                maskMarginPixels = MaskMarginPixels,
                maskSplatPixels = MaskSplatPixels,
                maskGroundSplatPixels = MaskGroundSplatPixels,
                maskSampleSpacingUnits = MaskSampleSpacing,
                shadowReachFactor = ShadowReachFactor,
                waterSplatPixels = WaterSplatPixels,
                waterTriggers = triggers.Length,
                expectedWaterTriggers = ExpectedWaterTriggers,
            },
            shots = results.Select(result => new
            {
                shot = result.Shot.Name,
                height = result.Shot.Height,
                pitch = result.Shot.Pitch,
                angle = result.Shot.Angle,
                lookAt = new[] { result.Shot.LookAt.X, result.Shot.LookAt.Y },
                minimumChangedPixels = result.Shot.MinimumChangedPixels,
                frames = new
                {
                    before = new { path = result.Before.Path, sha256 = result.Before.Sha256 },
                    after = new { path = result.After.Path, sha256 = result.After.Sha256 },
                    gateMask = new { path = result.GatePath, sha256 = result.GateSha256 },
                },
                brightShares = new { before = result.Before.BrightShare, after = result.After.BrightShare },
                maskPixels = new { silhouette = result.SilhouettePixels, dilated = result.MaskPixels },
                maskShare = result.MaskPixels / (double)(FrameSize * FrameSize),
                changedPixels = result.Difference.Changed,
                onMaskShare = result.Difference.OnMaskShare,
                waterExcludedPixels = result.Difference.WaterExcluded,
                waterSurfacePixels = result.WaterPixels,
                cameraMatches = result.CameraMatches,
            }),
        };
        return (receipt, results.ToArray());
    }

    /// <summary>
    /// The pinned shots, or the exploratory override "x,y,height[,pitchDegrees[,angleDegrees]]". The override
    /// replaces the camera of every shot, so it yields one shot named after the first pinned shot and keeping
    /// that shot's changed-pixel minimum.
    /// </summary>

    private static CameraShot[] ShotsFromEnvironment()
    {
        var text = Environment.GetEnvironmentVariable(SedanEdgeStructuresProofFactAttribute.ShotVariable);
        if (string.IsNullOrWhiteSpace(text))
        {
            return Shots;
        }

        var parts = text.Split(',');
        Assert.True(parts.Length is >= 3 and <= 5, $"{SedanEdgeStructuresProofFactAttribute.ShotVariable} must be x,y,height[,pitchDegrees[,angleDegrees]]: {text}");
        var values = parts.Select(part => ParseNumber(part, SedanEdgeStructuresProofFactAttribute.ShotVariable)).ToArray();
        var pitch = values.Length >= 4 ? (float?)(values[3] * Math.PI / 180d) : null;
        var angle = values.Length >= 5 ? (float?)(values[4] * Math.PI / 180d) : null;
        return
        [
            new CameraShot(
                WestBlock.Name,
                Height: (float)values[2],
                Pitch: pitch,
                Angle: angle,
                LookAt: new Vector2((float)values[0], (float)values[1]),
                MinimumChangedPixels: WestBlock.MinimumChangedPixels),
        ];
    }

    private static double ParseNumber(string text, string variable)
    {
        Assert.True(
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value),
            $"{variable}: '{text}' is not a finite number.");
        return value;
    }

    private static Game NewGame(string userRoot) => new(
        InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
        preferredBackend: null,
        new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
        window: null);

    /// <summary>Renders the before package in its own Game; the Game is disposed before the after pass starts.</summary>
    private static (Dictionary<string, Capture> Captures, RuntimeCounters Runtime) CaptureBeforePass(
        string userRoot,
        string frames,
        string beforePackage,
        CameraShot[] shots)
    {
        using var game = NewGame(userRoot);
        game.LoadMap(beforePackage, [], GameType.SinglePlayer);
        var runtime = PrimeTerrain(game, "before");
        var captures = new Dictionary<string, Capture>(StringComparer.Ordinal);
        foreach (var shot in shots)
        {
            captures[shot.Name] = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-before.png"));
        }

        return (captures, runtime);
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

            if (shot.Angle is { } angle)
            {
                view.Angle = angle;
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

    /// <summary>Captures the frame to a PNG. Bright share is measured here and gated later with the other gates.</summary>
    private static Capture Grab(Game game, string path)
    {
        RenderFrames(game);
        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, target).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, path);
        return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection, BrightShare(pixels));
    }

    /// <summary>
    /// Projected silhouette of the omitted buildings. Each footprint is sampled on a grid; every sample
    /// contributes a vertical segment from the ground to one storey above the eave, plus a wider disc at
    /// the ground contact. The ground dilation covers the cast shadow of an omitted building (the shadow pass
    /// draws it on the terrain), measured at up to about three building heights toward the south-east, so the
    /// allowance is omnidirectional.
    /// </summary>
    private static bool[] SilhouetteMask(Game game, IReadOnlyList<GeneratedBuilding> buildings)
    {
        var mask = new bool[FrameSize * FrameSize];
        foreach (var building in buildings)
        {
            var topZ = (float)((building.EaveZ + building.HeightGameUnits) * S);
            var shadowReach = (float)(ShadowReachFactor * building.HeightGameUnits);
            foreach (var part in building.Parts)
            {
                var ring = Assert.IsType<VectorPolygonGeometry>(part.Footprint).OuterRing.Positions;
                var minX = ring.Min(position => position.X);
                var minY = ring.Min(position => position.Y);
                var maxX = ring.Max(position => position.X);
                var maxY = ring.Max(position => position.Y);

                foreach (var vertex in ring)
                {
                    var point = new Vector2((float)vertex.X, (float)vertex.Y);
                    MarkStructurePoint(mask, game, point, topZ);
                    MarkShadowAllowance(mask, game, point, shadowReach);
                }

                for (var x = minX; x <= maxX; x += MaskSampleSpacing)
                {
                    for (var y = minY; y <= maxY; y += MaskSampleSpacing)
                    {
                        if (PointInRing(ring, x, y))
                        {
                            var point = new Vector2((float)x, (float)y);
                            MarkStructurePoint(mask, game, point, topZ);
                            MarkShadowAllowance(mask, game, point, shadowReach);
                        }
                    }
                }
            }
        }

        return mask;
    }

    /// <summary>Ground marks on rings around a footprint sample, out to the shadow reach in game units.</summary>
    private static void MarkShadowAllowance(bool[] mask, Game game, Vector2 point, float reach)
    {
        for (var step = 1; step <= ShadowRingSteps; step++)
        {
            var distance = reach * step / ShadowRingSteps;
            for (var direction = 0; direction < ShadowDirections; direction++)
            {
                var angle = direction * MathF.Tau / ShadowDirections;
                var offset = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * distance;
                MarkGround(mask, game, point + offset);
            }
        }
    }

    /// <summary>Marks the ground contact of a game-unit point with the ground splat radius.</summary>
    private static void MarkGround(bool[] mask, Game game, Vector2 point)
    {
        var camera = game.Scene3D.Camera;
        var ground = point * S;
        var groundZ = game.TerrainLogic.GetGroundHeight(ground.X, ground.Y);
        var screen = camera.WorldToScreenPoint(new Vector3(ground, groundZ));
        if (!InFrame(screen))
        {
            return;
        }

        var half = SplatHalfSize(game, ground, _ => groundZ, 1f * S, MaskGroundSplatPixels);
        Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), half);
    }

    private static void MarkStructurePoint(bool[] mask, Game game, Vector2 point, float topZ)
    {
        var camera = game.Scene3D.Camera;
        var ground = point * S;
        var groundZ = game.TerrainLogic.GetGroundHeight(ground.X, ground.Y);
        var groundScreen = camera.WorldToScreenPoint(new Vector3(ground, groundZ));
        var topScreen = camera.WorldToScreenPoint(new Vector3(ground, topZ));
        if (!InFrame(groundScreen) || !InFrame(topScreen))
        {
            return;
        }

        var halfSegment = SplatHalfSize(game, ground, _ => groundZ, 1f * S, MaskSplatPixels);
        var distance = Vector2.Distance(new Vector2(groundScreen.X, groundScreen.Y), new Vector2(topScreen.X, topScreen.Y));
        var steps = Math.Min(2000, (int)MathF.Ceiling(distance));
        for (var step = 0; step <= steps; step++)
        {
            var t = steps == 0 ? 0f : step / (float)steps;
            var x = groundScreen.X + ((topScreen.X - groundScreen.X) * t);
            var y = groundScreen.Y + ((topScreen.Y - groundScreen.Y) * t);
            Splat(mask, (int)MathF.Round(x), (int)MathF.Round(y), halfSegment);
        }

        var halfGround = SplatHalfSize(game, ground, _ => groundZ, 1f * S, MaskGroundSplatPixels);
        Splat(mask, (int)MathF.Round(groundScreen.X), (int)MathF.Round(groundScreen.Y), halfGround);
    }

    private static bool InFrame(Vector3 screen) =>
        screen.Z is >= 0 and <= 1
        && float.IsFinite(screen.X) && float.IsFinite(screen.Y)
        && screen.X is >= -64 and <= FrameSize + 64
        && screen.Y is >= -64 and <= FrameSize + 64;

    /// <summary>Ray-casting point-in-polygon test in game units.</summary>
    private static bool PointInRing(IReadOnlyList<VectorPosition> ring, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var a = ring[i];
            var b = ring[j];
            if ((a.Y > y) != (b.Y > y) && x < ((b.X - a.X) * (y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    /// <summary>Square dilation of the mask by <paramref name="radius"/> pixels, computed from a prefix-sum table.</summary>
    private static bool[] Dilate(bool[] mask, int radius)
    {
        const int n = FrameSize;
        const int stride = n + 1;
        var prefix = new int[stride * stride];
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                prefix[((y + 1) * stride) + x + 1] = (mask[(y * n) + x] ? 1 : 0)
                    + prefix[(y * stride) + x + 1]
                    + prefix[((y + 1) * stride) + x]
                    - prefix[(y * stride) + x];
            }
        }

        var result = new bool[n * n];
        for (var y = 0; y < n; y++)
        {
            var y0 = Math.Max(0, y - radius);
            var y1 = Math.Min(n - 1, y + radius);
            for (var x = 0; x < n; x++)
            {
                var x0 = Math.Max(0, x - radius);
                var x1 = Math.Min(n - 1, x + radius);
                var sum = prefix[((y1 + 1) * stride) + x1 + 1]
                    - prefix[(y0 * stride) + x1 + 1]
                    - prefix[((y1 + 1) * stride) + x0]
                    + prefix[(y0 * stride) + x0];
                result[(y * n) + x] = sum > 0;
            }
        }

        return result;
    }

    /// <summary>Water surfaces scroll their texture with wall-clock time, so changes on visible water are excluded and reported.</summary>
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
        Vector2 Project(Vector2 ground)
        {
            var screen = camera.WorldToScreenPoint(new Vector3(ground, height(ground)));
            return new Vector2(screen.X, screen.Y);
        }

        var centre = Project(point);
        var east = Project(point + new Vector2(offset, 0f));
        var north = Project(point + new Vector2(0f, offset));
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

    /// <summary>Changed pixels not on water: the share on the mask is measured against these, and water-only changes are excluded.</summary>
    private static Difference Compare(byte[] before, byte[] after, bool[] mask, bool[] water)
    {
        Assert.Equal(before.Length, after.Length);
        long changed = 0;
        long onMask = 0;
        long waterExcluded = 0;
        for (var pixel = 0; pixel < mask.Length; pixel++)
        {
            if (!Differs(before, after, pixel))
            {
                continue;
            }

            if (!mask[pixel] && water[pixel])
            {
                waterExcluded++;
                continue;
            }

            changed++;
            if (mask[pixel])
            {
                onMask++;
            }
        }

        return new Difference(changed, onMask, waterExcluded, changed == 0 ? 0d : (double)onMask / changed);
    }

    /// <summary>Dimmed after frame with changes on the mask green, water-excluded changes cyan, other changes red.</summary>
    private static (string Path, string Sha256) WriteGateDiagnostic(string path, byte[] frame, byte[] other, bool[] mask, bool[] water)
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

                    row[x] = mask[pixel]
                        ? new Bgra32(60, 220, 60, 255)
                        : water[pixel] ? new Bgra32(0, 220, 220, 255) : new Bgra32(255, 40, 40, 255);
                }
            }
        });
        image.SaveAsPng(path);
        return (path, Sha256(File.ReadAllBytes(path)));
    }

    /// <summary>The terrain-following camera settles to within float noise between captures; a relative error of 1e-4 is far below one pixel.</summary>
    private static bool SameCamera(Matrix4x4 expected, Matrix4x4 actual)
    {
        float[] left = [expected.M11, expected.M12, expected.M13, expected.M14, expected.M21, expected.M22, expected.M23, expected.M24, expected.M31, expected.M32, expected.M33, expected.M34, expected.M41, expected.M42, expected.M43, expected.M44];
        float[] right = [actual.M11, actual.M12, actual.M13, actual.M14, actual.M21, actual.M22, actual.M23, actual.M24, actual.M31, actual.M32, actual.M33, actual.M34, actual.M41, actual.M42, actual.M43, actual.M44];
        for (var index = 0; index < left.Length; index++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(left[index]));
            if (MathF.Abs(left[index] - right[index]) > tolerance)
            {
                return false;
            }
        }

        return true;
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

    private sealed record CameraShot(string Name, float Height, float? Pitch, float? Angle, Vector2 LookAt, long MinimumChangedPixels);

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection, double BrightShare);

    /// <summary>Changed counted pixels, changed pixels on the mask, water-excluded changes, and the on-mask share of counted changes.</summary>
    private sealed record Difference(long Changed, long OnMask, long WaterExcluded, double OnMaskShare);

    private sealed record ShotResult(
        CameraShot Shot,
        Capture Before,
        Capture After,
        string GatePath,
        string GateSha256,
        bool CameraMatches,
        long SilhouettePixels,
        long MaskPixels,
        long WaterPixels,
        int WaterTriggers,
        Difference Difference);

    private sealed record RuntimeCounters(int OverlayCount, int MeshBuildCount, int RenderedCount);
}
