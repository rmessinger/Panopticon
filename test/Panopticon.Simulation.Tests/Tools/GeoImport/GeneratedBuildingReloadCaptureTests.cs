using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class GeneratedBuildingReloadCaptureTests
{
    private const string ProofRoot = "/mnt/pit2/panopticon/geo-proof/r6-g6-edge-structures-v1";

    private const float GameUnitToMeter = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    [GeneratedBuildingReloadCaptureFact]
    [Trait("Category", "Interactive")]
    public void CaptureGeneratedPackageReloadWithMatchingBuildings()
    {
        var secondLoadPath = CapturePath("WP1251_RELOAD_BEFORE_CAPTURE_PATH");
        var controlPath = CapturePath("WP1251_RELOAD_CONTROL_CAPTURE_PATH");
        var packageBefore = Path.Combine(ProofRoot, "before-43821f2c3", "package");
        var packageAfter = Path.Combine(ProofRoot, "run-8", "package-after");
        Assert.True(File.Exists(Path.Combine(packageBefore, "manifest.json")), $"Sedan before package missing: {packageBefore}");
        Assert.True(File.Exists(Path.Combine(packageAfter, "manifest.json")), $"Sedan after package missing: {packageAfter}");

        var beforeBuildings = BuildingIdentities(packageBefore);
        var afterBuildings = BuildingIdentities(packageAfter);
        var matchingIdentities = beforeBuildings.Intersect(afterBuildings).Count();
        Assert.True(matchingIdentities > 0, "The Sedan packages must share generated-building identities.");

        var scratchRoot = Path.Combine(
            Path.GetTempPath(),
            "opencode",
            "wp1251-reload-capture",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratchRoot);

        try
        {
            var userRoot = Path.Combine(scratchRoot, "user");
            Directory.CreateDirectory(userRoot);
            using (var controlGame = NewGame(userRoot))
            {
                controlGame.Panel.EnsureFrame(new Rectangle(0, 0, 1600, 900));
                controlGame.LoadMap(packageAfter, [], GameType.SinglePlayer);
                var controlRenderer = Assert.IsType<GeneratedBuildingRenderer>(CurrentRenderer(controlGame));
                Assert.Equal(0, HiddenRangeCount(controlRenderer));
                AimAndRender(controlGame);
                Capture(controlGame, controlPath);
            }

            using var reloadGame = NewGame(userRoot);
            reloadGame.Panel.EnsureFrame(new Rectangle(0, 0, 1600, 900));
            reloadGame.LoadMap(packageBefore, [], GameType.SinglePlayer);
            Assert.NotNull(CurrentRenderer(reloadGame));
            reloadGame.Render();

            reloadGame.LoadMap(packageAfter, [], GameType.SinglePlayer);
            var reloadRenderer = Assert.IsType<GeneratedBuildingRenderer>(CurrentRenderer(reloadGame));
            AimAndRender(reloadGame);
            var hiddenRanges = HiddenRangeCount(reloadRenderer);
            Assert.Equal(0, hiddenRanges);
            Capture(reloadGame, secondLoadPath);
            Console.WriteLine($"WP1251 Sedan capture: matching identities={matchingIdentities}, hidden ranges after second load={hiddenRanges}");
            Console.WriteLine($"WP1251 Sedan second-load frame: {secondLoadPath}");
            Console.WriteLine($"WP1251 Sedan first-load control frame: {controlPath}");
        }
        finally
        {
            Directory.Delete(scratchRoot, recursive: true);
        }
    }

    private static Game NewGame(string userRoot)
    {
        return new Game(
            InstalledFilesTestData.GetInstallation(Panopticon.SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration
            {
                NoAudio = true,
                SkipStartingBuildings = true,
                UserDataRootPath = userRoot,
            },
            window: null);
    }

    private static string CapturePath(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.False(string.IsNullOrWhiteSpace(value), $"{variable} must name a unique PNG path.");
        var path = Path.GetFullPath(value!);
        Assert.False(File.Exists(path), $"Refusing to overwrite capture: {path}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static string[] BuildingIdentities(string packagePath) =>
        new PackageReader(packagePath).Read().Buildings!.Buildings
            .Select(building => $"{building.SourceId}/{building.FeatureId}")
            .ToArray();

    private static void AimAndRender(Game game)
    {
        var view = game.Scene3D.TacticalView;
        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        view.SnapHeightAboveGround(300f * GameUnitToMeter);
        view.LookAt(new Vector3(140f * GameUnitToMeter, 2900f * GameUnitToMeter, 0f));
        for (var i = 0; i < 6; i++)
        {
            game.Render();
        }
    }

    private static void Capture(Game game, string path)
    {
        var target = game.Panel.Framebuffer.ColorTargets[0].Target;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, target, path);
        Assert.True(new FileInfo(path).Length > 0);
    }

    private static GeneratedBuildingRenderer? CurrentRenderer(Game game) =>
        (GeneratedBuildingRenderer?)typeof(Game).GetField(
            "_generatedBuildingRenderer",
            BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(game);

    private static int HiddenRangeCount(GeneratedBuildingRenderer renderer) =>
        ((System.Collections.ICollection)typeof(GeneratedBuildingRenderer).GetField(
            "_hiddenRanges",
            BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(renderer)!).Count;

    private sealed class GeneratedBuildingReloadCaptureFactAttribute : FactAttribute
    {
        public GeneratedBuildingReloadCaptureFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WP1251_RELOAD_BEFORE_CAPTURE_PATH"))
                || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WP1251_RELOAD_CONTROL_CAPTURE_PATH")))
            {
                Skip = "Opt-in capture: set both WP1251_RELOAD_BEFORE_CAPTURE_PATH and WP1251_RELOAD_CONTROL_CAPTURE_PATH.";
            }
        }
    }
}
