#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Panopticon.Tests.Data;
using Panopticon.Tools.ReplaySketch.Model.Capture;
using Panopticon.Tools.ReplaySketch.Services;
using Panopticon.Tools.TestHarness;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Terrain;

[Collection("SerialGameTests")]
public sealed class TerrainDirtyRegionStreamedInstalledTests
{
    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const int MaxRebuildsPerUpdate = 8;

    private readonly ITestOutputHelper _output;

    public TerrainDirtyRegionStreamedInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void StreamedChange_IsDrainedWithinBudgetAndNeverOpensAHoleInTheBucket()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dirty-streamed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var packagePath = TerrainStreamingInstalledTests.CreatePlayable4096DirectoryPackage(tempDir);

            var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);
            var profile = CaptureProfileLoader.LoadEmbeddedCapture("capture-b4a-streaming-4096.json");
            profile.MapPath = packagePath;
            profile.DurationFrames = 1;
            profile.SettleFrames = 1;

            var logDir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
                "log", "f2-patch-rebuild", $"streamed-dirty-{Guid.NewGuid():N}");
            Directory.CreateDirectory(logDir);

            var settings = new CaptureRunSettings(null, false, logDir, GraphicsSettings.Legacy(), FixedRenderClock: true)
            {
                BeforeRender = (game, frame) =>
                {
                    if (frame > 0)
                    {
                        return;
                    }

                    RunScenario(game);
                }
            };

            var result = ScenarioCaptureRunner.Run(installation, profile, settings, new ConsoleTestHarnessReporter());
            Assert.Equal(0, result.ExitCode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private void RunScenario(Panopticon.Game game)
    {
        var scene = game.Scene3D;
        var terrain = scene.Terrain;
        var camera = scene.Camera;
        Assert.True(terrain.StreamingEnabled, "4096 map must have streaming enabled.");

        var target = new Vector3(2000f * S, 2000f * S, 0f);
        scene.TacticalView.LookAt(target);
        scene.TacticalView.SnapHeightAboveGround(600f * S);
        scene.TacticalView.Update(game.MapTime);

        var waters = scene.Waters;
        var settings = game.EffectiveGraphicsSettings;
        terrain.Update(waters, game.MapTime, settings, camera);

        var centre = terrain.HeightMap.GetTilePosition(target)!.Value;
        var region = new Rectangle(centre.X - 40, centre.Y - 40, 80, 80);

        for (var x = region.Left; x < region.Right; x++)
        {
            for (var y = region.Top; y < region.Bottom; y++)
            {
                terrain.HeightMap.SetHeight(x, y, terrain.HeightMap.GetHeight(x, y) - (2f * S));
            }
        }

        var covered = CoveredPoints(terrain, region);
        Assert.NotEmpty(covered);

        terrain.OnHeightsChanged(region);
        var pending = terrain.DirtyRegionCount;
        Assert.True(pending > MaxRebuildsPerUpdate, $"Expected more than {MaxRebuildsPerUpdate} patches, got {pending}.");

        var updates = 0;
        while (terrain.DirtyRegionCount > 0)
        {
            var before = terrain.DirtyRegionCount;
            terrain.Update(waters, game.MapTime, settings, camera);
            updates++;

            var drained = before - terrain.DirtyRegionCount;
            Assert.InRange(drained, 1, MaxRebuildsPerUpdate);
            Assert.True(updates < 20, "Dirty regions did not drain.");

            foreach (var (x, y) in covered)
            {
                Assert.True(
                    IsCovered(terrain, x, y),
                    $"Lattice point ({x}, {y}) lost its drawn patch during update {updates}.");
            }
        }

        _output.WriteLine($"Streamed change over {pending} patches drained in {updates} updates (budget {MaxRebuildsPerUpdate}).");
        Assert.Equal((pending + MaxRebuildsPerUpdate - 1) / MaxRebuildsPerUpdate, updates);
    }

    private static List<(int X, int Y)> CoveredPoints(Panopticon.Terrain.Terrain terrain, Rectangle region)
    {
        var points = new List<(int X, int Y)>();
        for (var x = region.Left; x < region.Right; x++)
        {
            for (var y = region.Top; y < region.Bottom; y++)
            {
                if (IsCovered(terrain, x, y))
                {
                    points.Add((x, y));
                }
            }
        }

        return points;
    }

    private static bool IsCovered(Panopticon.Terrain.Terrain terrain, int x, int y)
    {
        foreach (var patch in terrain.Patches)
        {
            var bounds = patch.Bounds;
            if (x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom)
            {
                return true;
            }
        }

        return false;
    }
}
