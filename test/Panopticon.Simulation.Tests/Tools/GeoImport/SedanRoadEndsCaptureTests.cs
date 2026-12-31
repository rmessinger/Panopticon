using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1247 installed capture: renders one package (before or after the road end-cap converter change) at the
/// pinned road line-end shots from a fresh Game instance. Writes frames/&lt;label&gt;-&lt;shot&gt;.png and a receipt
/// json. Does not assert overlay counts or any pixel gate; the before and after captures are compared by eye.
/// </summary>
[Collection("SerialGameTests")]
public sealed class SedanRoadEndsCaptureTests
{
    [SedanRoadEndsCaptureFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledRoadEndsCapture_RendersPinnedShots()
    {
        SedanRoadEndsCapture.Run();
    }
}

internal static class SedanRoadEndsCapture
{
    private const int FrameSize = 1600;

    /// <summary>Proof distances are authored in legacy game units; scale to meters at the runtime call sites.</summary>
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const float DefaultHeight = 90f;

    private static readonly CameraShot[] Shots =
    [
        new("dead-end-1", DefaultHeight, new Vector2(720f, 2715f)),
        new("dead-end-2", DefaultHeight, new Vector2(990f, 3192f)),
        new("dead-end-3", DefaultHeight, new Vector2(418f, 1504f)),
        new("lot-clip-end", DefaultHeight, new Vector2(1261f, 925f)),
        new("near-miss", DefaultHeight, new Vector2(1372f, 3463f)),
        new("boundary-cut", DefaultHeight, new Vector2(1987f, 1670f)),
        new("overview", 350f, new Vector2(720f, 2715f)),
    ];

    /// <summary>
    /// Optional JSON shot list (PANOPTICON_ROAD_ENDS_SHOTS); when unset the pinned shots above are used.
    /// Each shot may set an optional "angle", the camera yaw in radians, applied after SetAngleAndPitchToDefault.
    /// </summary>
    internal const string ShotsVariable = "PANOPTICON_ROAD_ENDS_SHOTS";

    private sealed record ShotSpec(string name, double x, double y, double height, bool topDown = false, double? angle = null);

    private static CameraShot[] ShotsFromFile(string path)
    {
        var specs = JsonSerializer.Deserialize<List<ShotSpec>>(
            File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException($"{ShotsVariable} holds no shots: {path}");
        Assert.NotEmpty(specs);
        return specs
            .Select(spec => new CameraShot(spec.name, (float)spec.height, new Vector2((float)spec.x, (float)spec.y), spec.topDown, (float?)spec.angle))
            .ToArray();
    }

    /// <summary>
    /// Straight-down view: the eye sits directly above the ground point at the shot height, looking down with +Y up.
    /// TacticalView.Pitch is clamped to +/-pi/5, so a -90 degree pitch cannot be reached through it; this sets the
    /// camera transform directly after the TacticalView aim.
    /// </summary>
    private static void LookStraightDown(Game game, CameraShot shot)
    {
        var groundXy = new Vector2(shot.LookAt.X * S, shot.LookAt.Y * S);
        var groundZ = game.TerrainLogic.GetGroundHeight(groundXy.X, groundXy.Y);
        var target = new Vector3(groundXy, groundZ);
        var eye = target + new Vector3(0f, 0f, shot.Height * S);
        game.Scene3D.Camera.SetLookAt(eye, target, Vector3.UnitY);
        RenderFrames(game);
    }

    internal static void Run()
    {
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable(SedanRoadEndsCaptureFactAttribute.OutputVariable)!.Trim());
        var package = Path.GetFullPath(Environment.GetEnvironmentVariable(SedanRoadEndsCaptureFactAttribute.PackageVariable)!.Trim());
        var label = Environment.GetEnvironmentVariable(SedanRoadEndsCaptureFactAttribute.LabelVariable)!.Trim();
        var shotsPath = Environment.GetEnvironmentVariable(ShotsVariable)?.Trim();
        var shots = string.IsNullOrEmpty(shotsPath) ? Shots : ShotsFromFile(shotsPath);

        Assert.True(
            !Directory.Exists(output) || !Directory.EnumerateFileSystemEntries(output).Any(),
            $"{SedanRoadEndsCaptureFactAttribute.OutputVariable} must be a fresh directory: {output}");

        var frames = Path.Combine(output, "frames");
        var userRoot = Path.Combine(output, "user");
        Directory.CreateDirectory(frames);
        Directory.CreateDirectory(userRoot);

        var captures = new List<object>();
        // One Game instance per package: the package is loaded into its own Game and rendered from each pinned camera.
        using (var game = NewGame(userRoot))
        {
            game.LoadMap(package, [], GameType.SinglePlayer);
            PrimeTerrain(game);
            foreach (var shot in shots)
            {
                Aim(game, shot);
                if (shot.TopDown)
                {
                    LookStraightDown(game, shot);
                }

                var path = Path.Combine(frames, $"{label}-{shot.Name}.png");
                var camera = game.Scene3D.Camera.ViewProjection;
                var cameraPosition = game.Scene3D.Camera.Position;
                var pixels = Grab(game, path);
                captures.Add(new
                {
                    shot = shot.Name,
                    heightGameUnits = shot.Height,
                    lookAtGameUnits = new[] { shot.LookAt.X, shot.LookAt.Y },
                    angleRadians = shot.Angle,
                    width = FrameSize,
                    height = FrameSize,
                    frame = Path.GetRelativePath(output, path),
                    sha256 = Sha256Hex(File.ReadAllBytes(path)),
                    pixelBytes = pixels,
                    camera = new
                    {
                        topDown = shot.TopDown,
                        position = new[] { cameraPosition.X, cameraPosition.Y, cameraPosition.Z },
                        viewProjection = new[]
                        {
                            camera.M11, camera.M12, camera.M13, camera.M14,
                            camera.M21, camera.M22, camera.M23, camera.M24,
                            camera.M31, camera.M32, camera.M33, camera.M34,
                            camera.M41, camera.M42, camera.M43, camera.M44,
                        },
                    },
                });
            }
        }

        var receipt = new
        {
            label,
            package,
            capture = "one Game instance per package; pinned camera shots; TacticalView default pitch and angle (SetAngleAndPitchToDefault)",
            frameSize = FrameSize,
            shots = captures,
            shotsSource = string.IsNullOrEmpty(shotsPath) ? "pinned" : shotsPath,
        };
        File.WriteAllText(
            Path.Combine(output, $"receipt-{label}.json"),
            JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static Game NewGame(string userRoot) => new(
        InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
        preferredBackend: null,
        new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
        window: null);

    /// <summary>Ticks terrain once so overlays and height data are resident before the first shot. No counters are asserted.</summary>
    private static void PrimeTerrain(Game game)
    {
        game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
        var terrain = game.Scene3D.Terrain ?? throw new InvalidOperationException("The loaded map has no terrain.");
        terrain.Update(
            game.Scene3D.Waters,
            TimeInterval.Zero,
            game.EffectiveGraphicsSettings,
            game.Scene3D.Camera,
            game.AssetStore.GameData.Current.UseShadowDecals);
        game.Render();
    }

    /// <summary>Sets the shot up twice: the camera height follows the terrain under the previous view.</summary>
    private static void Aim(Game game, CameraShot shot)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var view = game.Scene3D.TacticalView;
            view.InitHeightForMap();
            view.SetAngleAndPitchToDefault();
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

    /// <summary>Captures the frame to a PNG and returns the number of pixel bytes read back, as a sanity check.</summary>
    private static int Grab(Game game, string path)
    {
        RenderFrames(game);
        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, target).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, path);
        Assert.Equal(FrameSize * FrameSize * 4, pixels.Length);
        return pixels.Length;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed record CameraShot(string Name, float Height, Vector2 LookAt, bool TopDown = false, float? Angle = null);
}
