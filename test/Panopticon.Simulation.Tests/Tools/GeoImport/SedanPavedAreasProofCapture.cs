using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Grid;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Installed-capture half of <see cref="SedanPavedAreasProofFlow"/>: renders paved-off and
/// paved-on frames with identical cameras, masks the projected paved cells and water
/// surface, and gates the changed pixels onto the paved mask.
/// </summary>
internal static partial class SedanPavedAreasProofFlow
{
    /// <summary>Pixels of dilation around each projected paved cell for terrain blending and filtering.</summary>
    private const int PaintedDilationPixels = 3;

    /// <summary>Pixels of dilation around each projected water surface point.</summary>
    private const int WaterSplatPixels = 2;

    /// <summary>Counted changed pixels per shot below which the render gate fails.</summary>
    private const long MinimumChangedPixels = 2000;

    /// <summary>Predeclared share of changed pixels that must lie on the dilated projected paved cells.</summary>
    private const double MinimumOnPaintedShare = 0.90;

    private static object CaptureInstalled(string run, string frames, IReadOnlyDictionary<string, string> packages, VariantCensus on)
    {
        var user = Path.Combine(run, "user");
        Directory.CreateDirectory(user);
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = user },
            window: null);
        var triggers = WaterTriggers(packages["paved-on"]);
        var offCaptures = new Dictionary<string, Capture>(StringComparer.Ordinal);
        var shots = new List<object>();

        game.LoadMap(packages["paved-off"], [], GameType.SinglePlayer);
        foreach (var shot in Shots)
        {
            var capture = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-paved-off.png"));
            Assert.True(capture.BrightShare >= 0.5, $"{capture.Path} is mostly black: bright share {capture.BrightShare:F4}.");
            offCaptures[shot.Name] = capture;
        }

        game.LoadMap(packages["paved-on"], [], GameType.SinglePlayer);
        foreach (var shot in Shots)
        {
            var capture = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-paved-on.png"));
            Assert.True(capture.BrightShare >= 0.5, $"{capture.Path} is mostly black: bright share {capture.BrightShare:F4}.");
            AssertSameCamera(offCaptures[shot.Name].ViewProjection, capture.ViewProjection, shot.Name);
            var painted = PaintedMask(game, on);
            var water = WaterSurface(game, triggers);
            var difference = Compare(offCaptures[shot.Name].Pixels, capture.Pixels, painted, water);
            Assert.True(difference.Changed >= MinimumChangedPixels,
                $"{shot.Name}: changed only {difference.Changed} counted pixels (minimum {MinimumChangedPixels}); frames {offCaptures[shot.Name].Path}, {capture.Path}.");
            Assert.True(difference.OnPaintedShare >= MinimumOnPaintedShare,
                $"{shot.Name}: on-painted share {difference.OnPaintedShare:P2} is below {MinimumOnPaintedShare:P0}; changed={difference.Changed}, onPainted={difference.OnPainted}, waterExcluded={difference.WaterExcluded}.");
            var gatePath = Path.Combine(frames, $"{shot.Name}-gate-masks.png");
            WriteGateDiagnostic(gatePath, capture.Pixels, offCaptures[shot.Name].Pixels, painted, water);
            shots.Add(new
            {
                shot = shot.Name,
                height = shot.Height,
                pitch = shot.Pitch,
                lookAt = new[] { shot.LookAt.X, shot.LookAt.Y },
                frames = new
                {
                    off = new
                    {
                        path = offCaptures[shot.Name].Path,
                        sha256 = offCaptures[shot.Name].Sha256,
                        brightShare = offCaptures[shot.Name].BrightShare,
                    },
                    on = new { path = capture.Path, sha256 = capture.Sha256, brightShare = capture.BrightShare },
                },
                paintedMaskPixels = painted.Count(value => value),
                difference = new
                {
                    changed = difference.Changed,
                    onPainted = difference.OnPainted,
                    onPaintedShare = difference.OnPaintedShare,
                    waterExcluded = difference.WaterExcluded,
                },
            });
        }

        return new
        {
            frameSize = FrameSize,
            packages = new { off = Path.GetFullPath(packages["paved-off"]), on = Path.GetFullPath(packages["paved-on"]) },
            gates = new
            {
                minimumChangedPixels = MinimumChangedPixels,
                minimumOnPaintedShare = MinimumOnPaintedShare,
                paintedDilationPixels = PaintedDilationPixels,
                waterMaskSplatHalfSizePixels = WaterSplatPixels,
            },
            shots,
        };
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
        for (var pass = 0; pass < 2; pass++)
        {
            var view = game.Scene3D.TacticalView;
            view.InitHeightForMap();
            view.SetAngleAndPitchToDefault();
            view.SnapHeightAboveGround(shot.Height);
            if (shot.Pitch is { } pitch)
            {
                view.SetPitch(pitch);
            }

            view.LookAt(new Vector3(shot.LookAt, 0f));
            for (var frame = 0; frame < 3; frame++)
            {
                game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
                game.Render();
            }
        }

        var framebuffer = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, framebuffer).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, framebuffer, path);
        return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection, BrightShare(pixels));
    }

    /// <summary>Projects every paved cell of the on variant at its ground height and splats a dilated square.</summary>
    private static bool[] PaintedMask(Game game, VariantCensus on)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        var points = ChunkLayout.PointsPerChunkAxis;
        var parking = (byte)Array.IndexOf(on.Palette, SedanPavedAreasProofFactAttribute.ParkingMaterial);
        var pedestrian = (byte)Array.IndexOf(on.Palette, SedanPavedAreasProofFactAttribute.PedestrianMaterial);
        var offset = 0;
        for (var cy = 0; cy < on.Chunks.Y; cy++)
        {
            for (var cx = 0; cx < on.Chunks.X; cx++)
            {
                for (var y = 0; y < points; y++)
                {
                    for (var x = 0; x < points; x++)
                    {
                        var index = on.Indices[offset + (y * points) + x];
                        if (index != parking && index != pedestrian)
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

                        var half = (int)MathF.Ceiling(MathF.Max(Vector2.Distance(centre.Value, east.Value), Vector2.Distance(centre.Value, north.Value))) + PaintedDilationPixels;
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
        var screen = camera.WorldToScreenPoint(new Vector3(x, y, game.TerrainLogic.GetGroundHeight(x, y)));
        return screen.Z is < 0 or > 1 ? null : new Vector2(screen.X, screen.Y);
    }

    private static bool[] WaterSurface(Game game, PolygonTrigger[] triggers)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        foreach (var trigger in triggers)
        {
            var z = trigger.Points.Select(point => point.Z).Distinct().Single();
            for (var x = (float)trigger.Points.Min(point => point.X); x <= trigger.Points.Max(point => point.X); x += 1f)
            {
                for (var y = (float)trigger.Points.Min(point => point.Y); y <= trigger.Points.Max(point => point.Y); y += 1f)
                {
                    var position = new Vector2(x, y);
                    if (!Contains(trigger, position))
                    {
                        continue;
                    }

                    var screen = camera.WorldToScreenPoint(new Vector3(position, z));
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

    private static FrameDifference Compare(byte[] off, byte[] on, bool[] painted, bool[] water)
    {
        Assert.Equal(off.Length, on.Length);
        long changed = 0;
        long onPainted = 0;
        long waterExcluded = 0;
        for (var pixel = 0; pixel < painted.Length; pixel++)
        {
            var offset = pixel * 4;
            if (off[offset] == on[offset] && off[offset + 1] == on[offset + 1] && off[offset + 2] == on[offset + 2])
            {
                continue;
            }

            if (!painted[pixel] && water[pixel])
            {
                waterExcluded++;
                continue;
            }

            changed++;
            if (painted[pixel])
            {
                onPainted++;
            }
        }

        return new FrameDifference(changed, onPainted, waterExcluded, changed == 0 ? 0d : (double)onPainted / changed);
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

    private static void WriteGateDiagnostic(string path, byte[] on, byte[] off, bool[] painted, bool[] water)
    {
        using var image = Image.LoadPixelData<Bgra32>(on, FrameSize, FrameSize);
        image.Mutate(context => context.Brightness(0.35f));
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < FrameSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < FrameSize; x++)
                {
                    var pixel = (y * FrameSize) + x;
                    var offset = pixel * 4;
                    if (off[offset] == on[offset] && off[offset + 1] == on[offset + 1] && off[offset + 2] == on[offset + 2])
                    {
                        continue;
                    }

                    if (painted[pixel])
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
    }

    private static void AssertSameCamera(Matrix4x4 expected, Matrix4x4 actual, string shot)
    {
        float[] left = [expected.M11, expected.M12, expected.M13, expected.M14, expected.M21, expected.M22, expected.M23, expected.M24, expected.M31, expected.M32, expected.M33, expected.M34, expected.M41, expected.M42, expected.M43, expected.M44];
        float[] right = [actual.M11, actual.M12, actual.M13, actual.M14, actual.M21, actual.M22, actual.M23, actual.M24, actual.M31, actual.M32, actual.M33, actual.M34, actual.M41, actual.M42, actual.M43, actual.M44];
        for (var index = 0; index < left.Length; index++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(left[index]));
            Assert.True(MathF.Abs(left[index] - right[index]) <= tolerance,
                $"{shot}: camera element {index} moved from {left[index]} to {right[index]} (tolerance {tolerance}).");
        }
    }

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, System.Numerics.Matrix4x4 ViewProjection, double BrightShare);

    private sealed record FrameDifference(long Changed, long OnPainted, long WaterExcluded, double OnPaintedShare);
}
