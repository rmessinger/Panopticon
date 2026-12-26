using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Content.Importing.Units;
using Panopticon.Tests.Content.Providers;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;
using static Panopticon.Tests.Content.Importing.MapSources.IndependentMapSession;

namespace Panopticon.Tests.Content.Importing.MapSources;

// Game boots run serially with all other game-booting classes (headless device and content parsing are process-wide state).
[Collection("SerialGameTests")]
public class IndependentMapSceneProofTests
{
    private const int ProofTickFrames = 30;

    // Overview thresholds: fractions of the 1280x800 frame, measured with the colour classes of IndependentMapSession.
    private const double GroundMin = 0.05d;
    private const double RoadMin = 0.0015d;
    private const double WaterMin = 0.05d;

    // Close-up: fraction of the whole frame that is neither ground, road nor water (the unit's pixels).
    private const double UnitNonTerrainMin = 0.0005d;

    [Fact]
    public void EngineHost_IndependentMap_TicksAndRenders()
    {
        var requested = new List<string>();
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("independent-map-scene-engine-host");
        try
        {
            var game = CreateRecordingSessionGame(resolution, userRoot, requested);
            game.UseContentResolution(resolution);

            game.Scripting.Active = false;
            game.StartSinglePlayerGame(SyntheticFlatMapFixture.PackageDirectory);

            Assert.True(game.InGame);
            Assert.Null(game.Scene2D.ControlBar);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.DoesNotContain(scene.GameObjects.Objects, o => o.Definition.KindOf.Get(ObjectKinds.Structure));
            Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == SyntheticFlatMap.MarkerObjectName);

            foreach (var player in scene.Players)
            {
                player.DisableAI();
            }

            game.EnableFixedLogicTimestep();
            Tick(game, ProofTickFrames);

            // The map brings no macro, cloud or caustics textures, and the engine substitutes none.
            Assert.Null(game.MapContent!.MacroTexture);
            Assert.Null(game.MapContent.CloudTexture);
            Assert.Null(game.MapContent.Caustics);

            const string fileName = "independent-map-engine-host.png";
            var frame = CaptureFrame(game, fileName);
            AssertRendered(frame, fileName);

            // No request names an installed Generals directory. The map loader asks for art next to the absolute
            // package path (<package>_art.*), so rooted requests are allowed only under the fixture or the temp directory.
            Assert.NotEmpty(requested);
            var normalizedRequests = requested.Select(FileSystem.NormalizeFilePath).ToArray();
            Assert.All(normalizedRequests, path => Assert.DoesNotContain("Command and Conquer Generals", path));

            var rooted = normalizedRequests.Where(Path.IsPathRooted).Select(Path.GetFullPath).ToArray();
            Assert.All(rooted, path => Assert.True(
                path.StartsWith(SyntheticFlatMapFixture.Root, StringComparison.Ordinal) || path.StartsWith(Path.GetTempPath(), StringComparison.Ordinal),
                $"Rooted request outside the fixture and temp directories: {path}"));

            game.EndGame();
            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void EngineHost_IndependentMapWithGltfUnit_RendersTheUnit()
    {
        var requested = new List<string>();
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("independent-map-scene-gltf-unit");
        try
        {
            var game = CreateRecordingSessionGame(resolution, userRoot, requested);
            game.UseContentResolution(resolution);
            GltfFixtureUnit.PublishAnimatedSoldier(game);

            game.Scripting.Active = false;
            game.StartSinglePlayerGame(SyntheticFlatMapFixture.PackageGltfDirectory);

            Assert.True(game.InGame);
            Assert.Null(game.Scene2D.ControlBar);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == SyntheticFlatMap.MarkerObjectName);

            var unit = Assert.Single(
                scene.GameObjects.Objects,
                o => o.Definition.Name == GltfFixtureUnit.AnimatedUnitName && o.Owner == scene.LocalPlayer);
            Assert.Single(unit.Definition.Draws.Values.Select(container => container.Data).OfType<W3dModelDrawModuleData>());

            foreach (var player in scene.Players)
            {
                player.DisableAI();
            }

            game.EnableFixedLogicTimestep();
            Tick(game, ProofTickFrames);

            const string overviewFileName = "independent-map-engine-host-gltf-overview.png";
            AssertRendered(CaptureFrame(game, overviewFileName), overviewFileName);

            const string fileName = "independent-map-engine-host-gltf-unit.png";
            var frame = CaptureFrame(game, fileName, lookAt: unit.Translation, heightAboveGround: UnitCameraHeight);
            AssertUnitRendered(frame, fileName);

            game.EndGame();
            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    /// <summary>Asserts the overview frame is lit, varied, and shows the ground, road and water colour classes, and that its PNG was written.</summary>
    private static void AssertRendered(CapturedFrame frame, string fileName)
    {
        AssertLitAndVaried(frame);

        var colours = ColourClasses.Compute(frame.PixelData);
        Assert.True(colours.Ground >= GroundMin, $"Ground fraction {colours.Ground:P2} is below {GroundMin:P2}.");
        Assert.True(colours.Road >= RoadMin, $"Road fraction {colours.Road:P2} is below {RoadMin:P2}.");
        Assert.True(colours.Water >= WaterMin, $"Water fraction {colours.Water:P2} is below {WaterMin:P2}.");

        AssertPngWritten(fileName);
    }

    /// <summary>Asserts the close-up frame is lit and varied, shows the unit, and that its PNG was written.</summary>
    /// <summary>Asserts the close-up shows the unit as non-terrain pixels. The uniformity check is for overviews only: a close-up is mostly ground.</summary>
    private static void AssertUnitRendered(CapturedFrame frame, string fileName)
    {
        var share = NonTerrainShare(frame);
        Assert.True(share >= UnitNonTerrainMin, $"Non-terrain share {share:P4} of the close-up is below {UnitNonTerrainMin:P2}.");

        AssertPngWritten(fileName);
    }

    private static void AssertLitAndVaried(CapturedFrame frame)
    {
        var luminance = LuminanceStats.Compute(frame.PixelData);
        Assert.True(
            luminance.BrightFraction >= 0.005d,
            $"Render is black: only {luminance.BrightFraction:P2} of pixels have luminance > 8 (min {luminance.Min}, max {luminance.Max}, mean {luminance.Mean:F1}).");
        Assert.True(
            luminance.Distinct > 32,
            $"Render is uniform: stddev {luminance.StandardDeviation:F2}, distinct values {luminance.Distinct}.");
    }

    private static void AssertPngWritten(string fileName)
    {
        var png = Path.Combine(ProofDirectory(), fileName);
        Assert.True(File.Exists(png), "The capture PNG was not written.");
        Assert.True(new FileInfo(png).Length > 1000, $"The capture PNG {png} is too small.");
    }
}
