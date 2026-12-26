using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Panopticon.Network;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

// Game boots run serially with all other game-booting classes (headless device and content parsing are process-wide state).
[Collection("SerialGameTests")]
public class IndependentMapLoadTests
{
    [Fact]
    public void EngineHost_LoadMap_BuildsTheSceneFromTheMapSource()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("independent-map-load");
        try
        {
            // Not disposed by a using: EndGame after a bare LoadMap is outside this test (NetworkMessageBuffer exists only after StartGame).
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.LoadMap(SyntheticFlatMapFixture.PackageDirectory, null, GameType.SinglePlayer);

            var content = game.MapContent;
            Assert.NotNull(content);
            Assert.True(content.IsStrict);
            Assert.True(content.IsIndependent);
            Assert.Empty(content.Diagnostics);

            var terrain = Assert.Single(content.TerrainTextures);
            Assert.Equal(SyntheticFlatMap.TerrainTga(), terrain.TgaBytes);

            Assert.Null(content.MacroTexture);
            Assert.Null(content.CloudTexture);
            Assert.Null(content.Caustics);
            Assert.Equal(3, content.Notes.Count);
            Assert.NotNull(content.ActiveWaterSet);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.NotNull(scene.Terrain);
            Assert.Single(scene.Roads);
            Assert.NotEmpty(scene.WaterAreas.Bounds);
            Assert.True(scene.Waypoints.TryGetByName("Player_1_Start", out _));
            Assert.True(scene.Waypoints.TryGetByName("InitialCameraPosition", out _));
            Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == SyntheticFlatMap.MarkerObjectName);
            Assert.Equal(3, scene.Players.Count);
            Assert.Equal(SyntheticFlatMap.PlayerTemplateName, scene.LocalPlayer.Side);

            Assert.Same(content, game.MapContent);

            game.Dispose();

            Assert.Null(game.MapContent);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void UseContentResolution_RejectsNullFailedForeignAndLate()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var failed = SessionResolver(out _).Resolve(new ContentSelection(rulesHost: new ContentSource("a6-unknown-host", caseSensitiveNames: false)));
        Assert.False(failed.Succeeded);

        var foreign = ContentResolution.ForInstallation(new GameInstallation(GeneralsDefinition.Instance, "/games/generals"));

        var userRoot = NewSandboxRoot("independent-map-session");
        try
        {
            using (var game = CreateSessionGame(resolution, userRoot))
            {
                Assert.Throws<ArgumentNullException>(() => game.UseContentResolution(null!));
                Assert.Throws<ArgumentException>(() => game.UseContentResolution(failed));
                Assert.Throws<ArgumentException>(() => game.UseContentResolution(foreign));
            }

            // Late case: a loaded game refuses a new resolution. Not disposed by a using, per the EndGame note above.
            var loaded = CreateSessionGame(resolution, userRoot);
            loaded.UseContentResolution(resolution);
            loaded.LoadMap(SyntheticFlatMapFixture.PackageDirectory, null, GameType.SinglePlayer);

            Assert.Throws<InvalidOperationException>(() => loaded.UseContentResolution(resolution));

            loaded.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void EngineHost_SkirmishRoute_AddsNoImplicitScriptsOrCivilianFaction()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("independent-map-skirmish");
        try
        {
            // Not disposed by a using, matching the first test: EndGame after a bare LoadMap is outside this test.
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.LoadMap(
                SyntheticFlatMapFixture.PackageDirectory,
                [new PlayerSetting(1, SyntheticFlatMap.SideName, new ColorRgb(64, 128, 224), 0, PlayerOwner.Player, "A6 Flat")],
                GameType.Skirmish);

            Assert.False(game.MapContent!.AllowsImplicitSkirmishScripts);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.Equal(4, scene.Players.Count);

            // Slot 0 neutral, slot 1 structural civilian with no faction and no template, slot 2 the human, then the observer.
            Assert.Equal("", scene.Players[0].Side);
            Assert.Equal("civilian", scene.Players[1].Name);
            Assert.Equal("", scene.Players[1].Side);
            Assert.Null(scene.Players[1].Template);

            Assert.Equal(SyntheticFlatMap.PlayerTemplateName, scene.Players[2].Side);
            Assert.NotNull(scene.Players[2].Template);
            Assert.Equal(SyntheticFlatMap.SideName, scene.Players[2].Template!.Side);
            Assert.Same(game.MapContent.ResolvePlayerTemplate(SyntheticFlatMap.PlayerTemplateName), scene.Players[2].Template);
            Assert.False(game.MapContent.IsHostPlayerTemplate(scene.Players[2].Template));

            Assert.Equal("FactionObserver", scene.Players[3].Side);
            Assert.True(ReferenceEquals(scene.LocalPlayer, scene.Players[2]));

            foreach (var list in scene.PlayerScripts.ScriptLists)
            {
                Assert.Empty(list.ScriptGroups);
                Assert.Empty(list.Scripts);
            }

            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void EngineHost_StartSinglePlayerGame_RunsWithoutControlBarOrStartingBuildings_AndPlacesTheCamera()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("independent-map-singleplayer");
        try
        {
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.StartSinglePlayerGame(SyntheticFlatMapFixture.PackageDirectory);

            Assert.True(game.InGame);
            Assert.NotNull(game.NetworkMessageBuffer);
            Assert.Null(game.Scene2D.ControlBar);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.DoesNotContain(scene.GameObjects.Objects, o => o.Definition.KindOf.Get(ObjectKinds.Structure));

            Assert.True(scene.Waypoints.TryGetByName("InitialCameraPosition", out var waypoint));
            Assert.Equal(waypoint!.Position.X, scene.TacticalView.Position.X, 1e-3f);
            Assert.Equal(waypoint.Position.Y, scene.TacticalView.Position.Y, 1e-3f);

            game.EnableFixedLogicTimestep();
            var before = game.GameLogic.CurrentFrame.Value;
            for (var frame = 0; frame < 10; frame++)
            {
                game.Update(Array.Empty<InputMessage>());
            }

            Assert.Equal(before + 10, game.GameLogic.CurrentFrame.Value);
            Assert.True(game.IsLogicRunning);

            game.EndGame();

            Assert.False(game.InGame);
            Assert.Null(game.Scene3D);
            Assert.Null(game.MapContent);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void EngineHost_StartSkirmish_PlacesTheCameraAtThePlayerStart()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("independent-map-skirmish-start");
        try
        {
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.StartSkirmishOrMultiPlayerGame(
                SyntheticFlatMapFixture.PackageDirectory,
                new EchoConnection(),
                [new PlayerSetting(1, SyntheticFlatMap.SideName, new ColorRgb(64, 128, 224), 0, PlayerOwner.Player, "A6 Flat")],
                1,
                isMultiPlayer: false);

            Assert.True(game.InGame);
            Assert.Null(game.Scene2D.ControlBar);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.DoesNotContain(scene.GameObjects.Objects, o => o.Definition.KindOf.Get(ObjectKinds.Structure));
            Assert.True(scene.LocalPlayer.IsHuman);

            Assert.True(scene.Waypoints.TryGetPlayerStart(1, out var start));
            Assert.Equal(start!.Position.X, scene.TacticalView.Position.X, 1e-3f);
            Assert.Equal(start.Position.Y, scene.TacticalView.Position.Y, 1e-3f);

            game.EnableFixedLogicTimestep();
            var before = game.GameLogic.CurrentFrame.Value;
            for (var frame = 0; frame < 10; frame++)
            {
                game.Update(Array.Empty<InputMessage>());
            }

            Assert.Equal(before + 10, game.GameLogic.CurrentFrame.Value);

            game.EndGame();

            Assert.False(game.InGame);
            Assert.Null(game.Scene3D);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void EngineHost_WaterAreasCarryTheMapSourcesWaterSet()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("independent-map-water");
        try
        {
            // Not disposed by a using, matching the first test: EndGame after a bare LoadMap is outside this test.
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.LoadMap(SyntheticFlatMapFixture.PackageDirectory, null, GameType.SinglePlayer);

            var scene = game.Scene3D;
            Assert.Equal(4, scene.WaterAreas.WaterSets.Count);
            var set = Assert.Single(scene.WaterAreas.WaterSets, s => s.TimeOfDay.ToString() == "Morning");
            Assert.NotNull(set.WaterTexture.Value);
            Assert.Equal("A6Water.tga", set.WaterTexture.Value.Name);
            Assert.Equal("A6Water.tga", scene.WaterAreas.WaterTransparency.StandingWaterTexture);
            Assert.True(ReferenceEquals(game.MapContent!.ActiveWaterSet, set));
            Assert.DoesNotContain(game.AssetStore.WaterSets, hostSet => ReferenceEquals(hostSet, set));

            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    // The catalog and discovery of a session that can reach the fixture provider through its environment variable.
    private static ContentSelectionResolver SessionResolver(out ContentProviderDescriptor provider)
    {
        provider = SyntheticFlatMapFixture.Provider;
        var catalog = ContentProviderCatalog.All.Append(provider).ToArray();
        var discovery = new InstallationDiscovery(
            catalog,
            [],
            name => name == SyntheticFlatMap.ProviderEnvironmentVariable ? SyntheticFlatMapFixture.SourceDirectory : null);
        return new ContentSelectionResolver(discovery, catalog);
    }

    private static Game CreateSessionGame(ContentResolution resolution, string userRoot)
    {
        return new Game(
            resolution.RulesHostInstallation!,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
    }

    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
