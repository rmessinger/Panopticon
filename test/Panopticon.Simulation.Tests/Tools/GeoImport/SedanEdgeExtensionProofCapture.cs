using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Installed-capture half of the WP1231 proof. The west-block before frame is the pre-extension build at the
/// WP1191 camera. The after frame uses the camera shifted by the extension steps, so the projected look-at
/// geographic point is unchanged. The after mask covers the five known very-large buildings in the after model.
/// The overview is an after-only frame of the full extended map. Gates are measured only, not pinned.
/// </summary>
internal static partial class SedanEdgeStructuresProofFlow
{
    /// <summary>West-block camera in game units, shared with the WP1191 west block.</summary>
    private static readonly Vector2 ExtensionWestBlockLookAt = new(140f, 2900f);

    private const float ExtensionWestBlockHeight = 300f;

    private const float ExtensionOverviewHeight = 4500f;

    private const float ExtensionOverviewPitchRadians = -0.6283f;

    private const string ExtensionWestBlockName = "west-block";

    private const string ExtensionOverviewName = "overview";

    private static object CaptureExtension(
        string run,
        string frames,
        string beforePackage,
        string afterPackage,
        MapInterchange afterModel,
        Dictionary<string, GeneratedBuilding> afterBuildings,
        PayloadGridDefinition afterGrid,
        int westSteps,
        int southSteps,
        ExtensionGeoCheck geo)
    {
        var userBefore = Path.Combine(run, "user-before");
        var userAfter = Path.Combine(run, "user-after");
        Directory.CreateDirectory(userBefore);
        Directory.CreateDirectory(userAfter);

        var beforeShot = new CameraShot(ExtensionWestBlockName, ExtensionWestBlockHeight, null, null, ExtensionWestBlockLookAt, 1);
        var (beforeCaptures, beforeRuntime) = CaptureBeforePass(userBefore, frames, beforePackage, [beforeShot]);
        var before = beforeCaptures[ExtensionWestBlockName];

        var afterShot = new CameraShot(ExtensionWestBlockName, ExtensionWestBlockHeight, null, null, geo.AfterLookAt, 1);
        var knownKeys = SedanEdgeStructuresProofFlowExtensionKeys(afterBuildings);
        var known = knownKeys.Select(key => afterBuildings[key]).ToArray();

        using var game = NewGame(userAfter);
        game.LoadMap(afterPackage, [], GameType.SinglePlayer);
        var afterRuntime = ExtensionPrimeTerrain(game);
        var expectedOverlays = afterModel.TerrainOverlays?.Overlays.Count ?? 0;
        Assert.True(afterRuntime.OverlayCount == expectedOverlays, $"after: TerrainOverlayCount {afterRuntime.OverlayCount}, expected {expectedOverlays}.");
        Assert.True(afterRuntime.RenderedCount == expectedOverlays, $"after: RenderedTerrainOverlayCount {afterRuntime.RenderedCount}, expected {expectedOverlays}.");

        var triggers = WaterTriggers(afterPackage);
        Aim(game, afterShot);
        var after = Grab(game, Path.Combine(frames, $"{ExtensionWestBlockName}-after.png"));
        var cameraMatches = SameCamera(before.ViewProjection, after.ViewProjection);

        var silhouette = SilhouetteMask(game, known);
        var mask = Dilate(silhouette, MaskMarginPixels);
        var water = WaterSurface(game, triggers);
        var difference = Compare(before.Pixels, after.Pixels, mask, water);
        var gate = WriteGateDiagnostic(Path.Combine(frames, $"{ExtensionWestBlockName}-gate-mask.png"), after.Pixels, before.Pixels, mask, water);

        Assert.True(difference.Changed > 0, $"{ExtensionWestBlockName}: no changed pixels between the before and after frames.");
        Assert.True(difference.OnMask > 0, $"{ExtensionWestBlockName}: no changed pixels on the omitted-building mask.");
        Assert.True(before.BrightShare >= MinimumBrightShare, $"{ExtensionWestBlockName}: before bright share {before.BrightShare:F4} is below {MinimumBrightShare}.");
        Assert.True(after.BrightShare >= MinimumBrightShare, $"{ExtensionWestBlockName}: after bright share {after.BrightShare:F4} is below {MinimumBrightShare}.");

        var overviewShot = new CameraShot(
            ExtensionOverviewName,
            ExtensionOverviewHeight,
            ExtensionOverviewPitchRadians,
            null,
            new Vector2((float)(afterGrid.MapWidthGameUnits / 2d), (float)(afterGrid.MapHeightGameUnits / 2d)),
            1);
        Aim(game, overviewShot);
        var overview = Grab(game, Path.Combine(frames, "overview-after.png"));
        Assert.True(overview.BrightShare >= MinimumBrightShare, $"overview: after bright share {overview.BrightShare:F4} is below {MinimumBrightShare}.");

        return new
        {
            frameSize = FrameSize,
            userRoots = new { before = userBefore, after = userAfter },
            terrainOverlays = new { before = beforeRuntime, after = afterRuntime, expectedAfter = expectedOverlays },
            knownBuildings = knownKeys,
            geoLookAt = new
            {
                metersPerGameUnit = afterGrid.Transform.MetersPerGameUnit,
                before = new[] { geo.BeforeX, geo.BeforeY },
                after = new[] { geo.AfterX, geo.AfterY },
                afterLookAtGameUnits = new[] { geo.AfterLookAt.X, geo.AfterLookAt.Y },
                westSteps,
                southSteps,
            },
            westBlock = new
            {
                before = new
                {
                    camera = new { lookAtGameUnits = new[] { ExtensionWestBlockLookAt.X, ExtensionWestBlockLookAt.Y }, height = ExtensionWestBlockHeight, pitch = (float?)null, angle = (float?)null },
                    path = before.Path,
                    sha256 = before.Sha256,
                    brightShare = before.BrightShare,
                },
                after = new
                {
                    camera = new { lookAtGameUnits = new[] { geo.AfterLookAt.X, geo.AfterLookAt.Y }, height = ExtensionWestBlockHeight, pitch = (float?)null, angle = (float?)null },
                    path = after.Path,
                    sha256 = after.Sha256,
                    brightShare = after.BrightShare,
                },
                gateMask = new { path = gate.Path, sha256 = gate.Sha256 },
                metrics = new
                {
                    changedPixels = difference.Changed,
                    onMaskPixels = difference.OnMask,
                    onMaskShare = difference.OnMaskShare,
                    waterExcludedPixels = difference.WaterExcluded,
                    silhouettePixels = silhouette.Count(value => value),
                    maskPixels = mask.Count(value => value),
                    waterPixels = water.Count(value => value),
                    waterTriggers = triggers.Length,
                    cameraMatches,
                },
            },
            overview = new
            {
                camera = new
                {
                    lookAtGameUnits = new[] { overviewShot.LookAt.X, overviewShot.LookAt.Y },
                    height = ExtensionOverviewHeight,
                    pitchRadians = ExtensionOverviewPitchRadians,
                },
                path = overview.Path,
                sha256 = overview.Sha256,
                brightShare = overview.BrightShare,
            },
            viewer = "not published",
        };
    }

    /// <summary>Keys of the known very-large buildings present in the after package, in known-list order.</summary>
    private static string[] SedanEdgeStructuresProofFlowExtensionKeys(Dictionary<string, GeneratedBuilding> afterBuildings)
    {
        var keys = new List<string>();
        foreach (var known in ExtensionKnownVeryLarge)
        {
            var matches = afterBuildings.Keys.Where(key => key.EndsWith("/" + known, StringComparison.Ordinal)).ToArray();
            Assert.True(matches.Length == 1, $"Known very-large building {known}: expected one after-package building, found {matches.Length}.");
            keys.Add(matches[0]);
        }

        return keys.ToArray();
    }

    /// <summary>Primes terrain without assuming an overlay count: the caller compares against the after model.</summary>
    private static RuntimeCounters ExtensionPrimeTerrain(Game game)
    {
        game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
        var terrain = game.Scene3D.Terrain ?? throw new InvalidOperationException("after: the loaded map has no terrain.");
        terrain.Update(
            game.Scene3D.Waters,
            TimeInterval.Zero,
            game.EffectiveGraphicsSettings,
            game.Scene3D.Camera,
            game.AssetStore.GameData.Current.UseShadowDecals);
        game.Render();
        return new RuntimeCounters(terrain.TerrainOverlayCount, terrain.TerrainOverlayMeshBuildCount, terrain.RenderedTerrainOverlayCount);
    }
}
