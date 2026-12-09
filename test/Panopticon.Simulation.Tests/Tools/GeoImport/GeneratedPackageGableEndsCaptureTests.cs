using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Payload;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1082 gable-end capture: renders the packaged road-corridor Sedan map from the r3-g6 close-up
/// camera, plus yaw variants and a tighter shot, to inspect gable roof holes. Frames go only to
/// the directory named by PANOPTICON_GABLE_ENDS_CAPTURE_DIR; nothing is published, since
/// publication is a manual step per docs/screenshots.md.
/// </summary>
[Collection("SerialGameTests")]
public sealed class GeneratedPackageGableEndsCaptureTests
{
    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>Above the 900-1500 terrain-void camera band (docs/screenshots.md).</summary>
    private const float CameraHeight = 2400f;

    /// <summary>Below the 900-1500 terrain-void camera band, for the corridor close-up.</summary>
    private const float CloseUpCameraHeight = 700f;

    private const float QuarterTurn = MathF.PI / 2f;

    /// <summary>Clamp limit of TacticalView.Pitch; the default pitch is about 54 degrees, so the two tilts give near top-down and grazing views.</summary>
    private const float PitchTilt = MathF.PI / 5f;

    private static readonly Vector2 CloseUpLookAt = new(1580f, 500f);

    [GableEndsCaptureFact(SageGame.CncGenerals)]
    public void GableEnds_CaptureRoadCorridorCloseUp_WritesFramesWithoutPublishing()
    {
        var captureDir = Environment.GetEnvironmentVariable(GableEndsCaptureFactAttribute.CaptureDirVariable)!.Trim();
        Directory.CreateDirectory(captureDir);

        var manifestPath = Path.Combine(RoadsProofFactAttribute.ProofRootPath, "manifest.json");
        Assert.True(File.Exists(manifestPath), $"The roads proof manifest is missing: {manifestPath}");

        // Scratch root is deleted in finally; the capture directory is kept.
        var scratchRoot = Path.Combine(Path.GetTempPath(), "opencode", "r5-g7-gable-capture", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratchRoot);

        var payloadDir = Path.Combine(scratchRoot, "payload");
        var packageDir = Path.Combine(scratchRoot, "package");
        var userRoot = Path.Combine(scratchRoot, "user");

        try
        {
            var importOutput = RunCli(["import", "--manifest", manifestPath, "--out", payloadDir]);

            var texturesPath = Path.Combine(scratchRoot, "textures.json");
            File.WriteAllText(
                texturesPath,
                "{\"grass\":\"GrassType1\",\"dirt\":\"DirtMediumType1\",\"rock\":\"RockType1\",\"sand\":\"SandType1\"}");

            var packageOutput = RunCli(["package", "--payload", payloadDir, "--textures", texturesPath, "--out", packageDir]);
            File.WriteAllText(Path.Combine(captureDir, "package-stdout.txt"), importOutput + packageOutput);

            var (chunksX, chunksY) = ChunkGrid(payloadDir);

            using (var game = NewGame(userRoot))
            {
                game.LoadMap(packageDir, [], GameType.SinglePlayer);

                Assert.NotNull(game.TerrainLogic.HeightMap);
                Assert.NotNull(game.Scene3D.Lighting);
                Assert.NotNull(game.Scene3D.Terrain);

                // Height first, then aim (docs/screenshots.md framing contract).
                var view = game.Scene3D.TacticalView;
                view.InitHeightForMap();
                view.SetAngleAndPitchToDefault();
                view.SnapHeightAboveGround(CameraHeight * S);
                var centerX = (chunksX * ChunkLayout.IntervalsPerChunk * ChunkLayout.SampleSpacingGameUnits * S) / 2f;
                var centerY = (chunksY * ChunkLayout.IntervalsPerChunk * ChunkLayout.SampleSpacingGameUnits * S) / 2f;
                view.LookAt(new Vector3(centerX, centerY, 0f));
                CaptureFrame(game, captureDir, "01-overview-2400.png");

                view.SnapHeightAboveGround(CloseUpCameraHeight * S);
                view.LookAt(new Vector3(CloseUpLookAt.X * S, CloseUpLookAt.Y * S, 0f));
                CaptureFrame(game, captureDir, "02-closeup-700-angle-000.png");

                view.Angle += QuarterTurn;
                CaptureFrame(game, captureDir, "03-closeup-700-angle-090.png");

                view.Angle += QuarterTurn;
                CaptureFrame(game, captureDir, "04-closeup-700-angle-180.png");

                view.Angle += QuarterTurn;
                CaptureFrame(game, captureDir, "05-closeup-700-angle-270.png");

                view.SetAngleAndPitchToDefault();
                view.SnapHeightAboveGround(CloseUpCameraHeight * S);
                view.LookAt(new Vector3(CloseUpLookAt.X * S, CloseUpLookAt.Y * S, 0f));
                view.Pitch = PitchTilt;
                CaptureFrame(game, captureDir, "06-closeup-700-pitch-plus.png");

                view.SetAngleAndPitchToDefault();
                view.SnapHeightAboveGround(CloseUpCameraHeight * S);
                view.LookAt(new Vector3(CloseUpLookAt.X * S, CloseUpLookAt.Y * S, 0f));
                view.Pitch = -PitchTilt;
                CaptureFrame(game, captureDir, "07-closeup-700-pitch-minus.png");
            }
        }
        finally
        {
            Directory.Delete(scratchRoot, recursive: true);
        }
    }

    /// <summary>Renders three frames, writes the PNG, prints its stats, and gates the frame.</summary>
    private static void CaptureFrame(Game game, string captureDir, string fileName)
    {
        for (var i = 0; i < 3; i++)
        {
            game.Panel.EnsureFrame(new Rectangle(0, 0, 1280, 800));
            game.Render();
        }

        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var frame = FrameCapturer.Capture(game.GraphicsDevice, target);
        var luminance = LuminanceStats.Compute(frame.PixelData);
        var colours = CountDistinctColours(frame.PixelData);

        // Same unchanged framebuffer; the second read produces the PNG.
        var pngPath = Path.Combine(captureDir, fileName);
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, pngPath);
        var bytes = new FileInfo(pngPath).Length;

        var stats = $"min {luminance.Min}, max {luminance.Max}, mean {luminance.Mean:F1}, "
            + $"stddev {luminance.StandardDeviation:F2}, distinct luminance {luminance.Distinct}, "
            + $"distinct colours {colours}, bright {luminance.BrightFraction:P2}";
        Console.WriteLine($"{fileName}: bytes {bytes}, {stats}");

        Assert.True(bytes > 0, $"{fileName} is empty.");
        Assert.True(
            luminance.BrightFraction >= 0.005d,
            $"{fileName} is black: {stats}.");
        Assert.True(
            luminance.StandardDeviation > 4.0d && luminance.Distinct > 32,
            $"{fileName} is uniform: {stats}.");
        Assert.True(
            colours >= 2000,
            $"{fileName} lacks colour variety: {stats}.");
    }

    private static (int ChunksX, int ChunksY) ChunkGrid(string payloadDir)
    {
        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payloadDir, diagnostics);
        Assert.NotNull(reader);
        Assert.False(diagnostics.HasErrors);

        var grid = reader!.Metadata.Grid;
        return (grid.ChunksX, grid.ChunksY);
    }

    /// <summary>Counts distinct RGB triples; PixelData is BGRA, 4 bytes per pixel.</summary>
    private static int CountDistinctColours(byte[] pixels)
    {
        var colours = new HashSet<int>();

        for (var offset = 0; offset + 3 < pixels.Length; offset += 4)
        {
            colours.Add((pixels[offset + 2] << 16) | (pixels[offset + 1] << 8) | pixels[offset]);
        }

        return colours.Count;
    }

    private static Game NewGame(string userRoot)
    {
        Directory.CreateDirectory(userRoot);

        return new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
            window: null);
    }

    private static string RunCli(string[] arguments)
    {
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exit = GeoImportCli.Run(arguments, standardOut, errorOut, CancellationToken.None);

        Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {errorOut}");
        Assert.Equal(string.Empty, errorOut.ToString());

        return standardOut.ToString();
    }

    private sealed record LuminanceStats(
        double Min,
        double Max,
        double Mean,
        double StandardDeviation,
        int Distinct,
        double BrightFraction)
    {
        // PixelData is tightly packed 4 bytes per pixel in BGRA order (FrameCapturer).
        public static LuminanceStats Compute(byte[] pixels)
        {
            var count = pixels.Length / 4;
            var values = new int[count];
            long sum = 0;
            var bright = 0;

            for (var i = 0; i < count; i++)
            {
                var offset = i * 4;
                var r = pixels[offset + 2];
                var g = pixels[offset + 1];
                var b = pixels[offset];
                var luminance = (int)((0.2126d * r) + (0.7152d * g) + (0.0722d * b));
                values[i] = luminance;
                sum += luminance;

                if (luminance > 8)
                {
                    bright++;
                }
            }

            var mean = (double)sum / count;
            double squaredSum = 0;

            foreach (var value in values)
            {
                var delta = value - mean;
                squaredSum += delta * delta;
            }

            return new LuminanceStats(
                values.Min(),
                values.Max(),
                mean,
                Math.Sqrt(squaredSum / count),
                values.Distinct().Count(),
                (double)bright / count);
        }
    }
}
