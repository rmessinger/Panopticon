#nullable enable

using System;
using System.IO;
using System.Numerics;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Mods.Generals;
using Panopticon.Rendering;
using Panopticon.Terrain;
using Panopticon.Tests.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Terrain;

[Collection("SerialGameTests")]
public sealed class TerrainStreamingTextureTests
{
    private const int FrameSize = 1024;
    private const int AimPasses = 2;
    private const int AimFramesPerPass = 3;
    private const int WarmFrames = 30;
    private const float LegacyUnitScale = (float)UnitConversionPolicy.GeneralsFeetToMeters;
    private readonly ITestOutputHelper _output;

    public TerrainStreamingTextureTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void NonStreamingMap_RendersGreenAfterCameraMoveWithoutUpdate()
    {
        var result = Capture(513, 513);

        Assert.False(result.StreamingEnabled);
        Assert.True(result.GreenDominates,
            $"Expected green ground, measured RGB=({result.R:F1},{result.G:F1},{result.B:F1}), frame={result.FramePath}");
    }

    [GameFact(SageGame.CncGenerals)]
    public void SmallestStreamingMap_RendersGreenAfterCameraMoveWithoutUpdate()
    {
        const int width = 529;
        const int height = 513;
        Assert.Equal(1056, ((width - 1 + 15) / 16) * ((height - 1 + 15) / 16));

        var result = Capture(width, height);

        Assert.True(result.StreamingEnabled);
        Assert.True(result.StreamedPatchCount > 0,
            $"Expected resident streamed patches after render, found {result.StreamedPatchCount}, frame={result.FramePath}");
        Assert.True(result.GreenDominates,
            $"Expected green ground, measured RGB=({result.R:F1},{result.G:F1},{result.B:F1}), " +
            $"StreamedPatchCount={result.StreamedPatchCount}, frame={result.FramePath}");
    }

    private CaptureResult Capture(int width, int height)
    {
        var root = Path.Combine(Path.GetTempPath(), $"terrain-streaming-{Guid.NewGuid():N}");
        var userData = Path.Combine(root, "userdata");
        var packagePath = Path.Combine(root, "package");
        var framePath = Path.Combine(root, "frame.png");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(userData);

        try
        {
            var heights = new ushort[width, height];
            var map = MapFile.CreateFromHeights(heights, borderWidth: 0, textureName: GeneralsMapDefaults.DefaultTextureName, factionTemplateNames: GeneralsMapDefaults.DefaultSkirmishFactionTemplateNames);
            var write = LegacyMapPackageImporter.Write(MapPackageConverter.ToInterchange(map), packagePath);
            Assert.True(write.Success, string.Join("; ", write.Diagnostics));

            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userData },
                window: null);
            game.LoadMap(packagePath, [], GameType.SinglePlayer);

            for (var frame = 0; frame < WarmFrames; frame++)
            {
                game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
                game.Render();
            }

            for (var pass = 0; pass < AimPasses; pass++)
            {
                var view = game.Scene3D.TacticalView;
                view.InitHeightForMap();
                view.SetAngleAndPitchToDefault();
                view.SnapHeightAboveGround(120 * LegacyUnitScale);
                view.LookAt(new Vector3(width * 0.75f * LegacyUnitScale, height * 0.75f * LegacyUnitScale, 0));
                for (var frame = 0; frame < AimFramesPerPass; frame++)
                {
                    game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
                    game.Render();
                }
            }

            var terrain = game.Scene3D.Terrain;
            Assert.NotNull(terrain);
            FrameCapturer.CaptureToPng(
                game.GraphicsDevice,
                game.Panel.Framebuffer.ColorTargets[0].Target,
                framePath);
            var reviewDir = System.Environment.GetEnvironmentVariable("PANOPTICON_G9_FRAME_DIR");
            if (!string.IsNullOrWhiteSpace(reviewDir))
            {
                Directory.CreateDirectory(reviewDir);
                File.Copy(framePath, Path.Combine(reviewDir, $"terrain-{width}x{height}.png"), true);
            }

            using var image = Image.Load<Rgba32>(framePath);
            var centerLeft = image.Width / 3;
            var centerRight = image.Width * 2 / 3;
            var centerTop = image.Height / 3;
            var centerBottom = image.Height * 2 / 3;
            double red = 0;
            double green = 0;
            double blue = 0;
            var pixels = 0;
            for (var y = centerTop; y < centerBottom; y += 2)
                for (var x = centerLeft; x < centerRight; x += 2)
                {
                    var pixel = image[x, y];
                    red += pixel.R;
                    green += pixel.G;
                    blue += pixel.B;
                    pixels++;
                }

            red /= pixels;
            green /= pixels;
            blue /= pixels;
            var result = new CaptureResult(
                terrain.StreamingEnabled,
                terrain.StreamedPatchCount,
                red,
                green,
                blue,
                green > red * 1.15 && green > blue * 1.15,
                framePath);
            _output.WriteLine(
                $"{width}x{height}: patches={((width - 1 + 15) / 16) * ((height - 1 + 15) / 16)}, " +
                $"StreamingEnabled={result.StreamingEnabled}, StreamedPatchCount={result.StreamedPatchCount}, " +
                $"centre RGB=({red:F1},{green:F1},{blue:F1}), frame={framePath}");
            return result;
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private sealed record CaptureResult(
        bool StreamingEnabled,
        int StreamedPatchCount,
        double R,
        double G,
        double B,
        bool GreenDominates,
        string FramePath);
}
