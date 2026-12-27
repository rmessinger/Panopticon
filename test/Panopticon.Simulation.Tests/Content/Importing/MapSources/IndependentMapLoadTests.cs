using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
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
using static Panopticon.Tests.Content.Importing.MapSources.IndependentMapSession;

namespace Panopticon.Tests.Content.Importing.MapSources;

// Game boots run serially with all other game-booting classes (headless device and content parsing are process-wide state).
[Collection("SerialGameTests")]
public class IndependentMapLoadTests
{
    [GraphicsFact]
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

    [GraphicsFact]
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

    [GraphicsFact]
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

    [GraphicsFact]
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

    [GraphicsFact]
    public void EngineHost_IndependentFactionWithGeneralsPrefix_IsNotNormalized()
    {
        const string faction = "FactionAmericaX";

        var scratch = NewSandboxRoot("a6-independent-faction");
        var userRoot = NewSandboxRoot("a6-independent-faction-session");
        try
        {
            var sourceRoot = Path.Combine(scratch, "Source");
            SyntheticFlatMap.WriteSourceContent(sourceRoot, faction);

            var resolution = SessionResolverFor(sourceRoot, out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
            Assert.True(resolution.Succeeded);

            var packageDirectory = WriteMapPackage(scratch, "independent-faction", new SyntheticFlatMapOptions { PlayerFaction = faction });

            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.StartSinglePlayerGame(packageDirectory);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.Equal(faction, scene.LocalPlayer.Side);
            Assert.NotNull(scene.LocalPlayer.Template);
            Assert.Equal(faction, scene.LocalPlayer.Template!.Name);

            game.EndGame();
            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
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

    [GraphicsFact]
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

    [GraphicsTheory]
    [InlineData("terrain", "A6Missing")]
    [InlineData("road", "A6MissingRoad")]
    [InlineData("object", "A6MissingObject")]
    [InlineData("team", "teamNobody")]
    [InlineData("player", "FactionNobody")]
    public void EngineHost_MissingReference_FailsBeforeTheScene(string kind, string key)
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var scratch = NewSandboxRoot("a6-missing-reference");
        var userRoot = NewSandboxRoot("a6-missing-reference-session");
        try
        {
            var packageDirectory = WriteMapPackage(scratch, kind, MissingReferenceOptions(kind, key));

            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);

            var ex = Assert.Throws<MapImportException>(() => game.LoadMap(packageDirectory, null, GameType.SinglePlayer));

            Assert.Contains(key, ex.Message);
            Assert.Contains(SyntheticFlatMap.MapSourceId, ex.Message);
            Assert.Contains(packageDirectory, ex.Message);
            Assert.NotEmpty(ex.Diagnostics);
            Assert.All(ex.Diagnostics, diagnostic => Assert.Equal(MapInterchangeDiagnostic.ContentReference, diagnostic.Code));

            Assert.Null(game.Scene3D);
            Assert.Null(game.MapContent);

            // The failed load published nothing, so the same session loads the committed map.
            game.LoadMap(SyntheticFlatMapFixture.PackageDirectory, null, GameType.SinglePlayer);
            Assert.NotNull(game.MapContent);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void EngineHost_SkirmishWithUndeclaredPlayerFaction_FailsBeforePublishingAndCanRetry()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("a6-missing-player-setting");
        try
        {
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);

            var ex = Assert.Throws<MapImportException>(() => game.LoadMap(
                SyntheticFlatMapFixture.PackageDirectory,
                [new PlayerSetting(1, "Nobody", new ColorRgb(64, 128, 224), 0, PlayerOwner.Player, "A6 Flat")],
                GameType.Skirmish));

            Assert.Contains(SyntheticFlatMapFixture.PackageDirectory, ex.Message);
            Assert.Contains(SyntheticFlatMap.MapSourceId, ex.Message);
            Assert.Contains("Nobody", ex.Message);
            Assert.Contains(SyntheticFlatMap.SideName, ex.Message);
            Assert.Null(game.Scene3D);
            Assert.Null(game.MapContent);

            game.LoadMap(SyntheticFlatMapFixture.PackageDirectory, null, GameType.SinglePlayer);
            Assert.NotNull(game.MapContent);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void EngineHost_LegacyScopedReference_IsRefusedWithTheRulesHostAdvice()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var scratch = NewSandboxRoot("a6-legacy-reference");
        var userRoot = NewSandboxRoot("a6-legacy-reference-session");
        try
        {
            // An empty scope is the legacy rule, and the engine host has no SAGE title to supply it.
            var options = new SyntheticFlatMapOptions { TerrainTexture = new AssetReference("", SyntheticFlatMap.TerrainTypeName) };
            var packageDirectory = WriteMapPackage(scratch, "legacy", options);

            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);

            var ex = Assert.Throws<MapImportException>(() => game.LoadMap(packageDirectory, null, GameType.SinglePlayer));

            Assert.Contains("no SAGE title is the rules host", ex.Message);
            Assert.Contains("Select the map's title as the rules host", ex.Message);
            Assert.Contains(SyntheticFlatMap.TerrainTypeName, ex.Message);

            Assert.Null(game.Scene3D);
            Assert.Null(game.MapContent);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void EngineHost_UnpublishedUnitReference_FailsWithItsSource()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var userRoot = NewSandboxRoot("a6-unpublished-unit-session");
        try
        {
            // The glTF unit is not published in this session, so its object reference cannot resolve.
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);

            var ex = Assert.Throws<MapImportException>(() => game.LoadMap(SyntheticFlatMapFixture.PackageGltfDirectory, null, GameType.SinglePlayer));

            Assert.Contains(SyntheticFlatMap.GltfUnitName, ex.Message);
            Assert.Contains(SyntheticFlatMap.GltfUnitScope, ex.Message);
            Assert.Single(ex.Diagnostics);

            Assert.Null(game.Scene3D);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void EngineHost_AbsentSidesListSection_SynthesizesOnlyTheNeutralPlayer()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var scratch = NewSandboxRoot("a6-absent-sides");
        var userRoot = NewSandboxRoot("a6-absent-sides-session");
        try
        {
            // The marker needs the team from the sides section, so it is left out here.
            var model = SyntheticFlatMap.Build(new SyntheticFlatMapOptions { MarkerType = null }) with { RetainedSections = [] };
            var packageDirectory = Path.Combine(scratch, "package-absent-sides");
            var result = SyntheticFlatMap.WritePackage(model, packageDirectory);
            Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));

            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.LoadMap(packageDirectory, null, GameType.SinglePlayer);

            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            Assert.Equal(2, scene.Players.Count);

            var mapPlayer = Assert.Single(scene.MapFile.SidesList.Players);
            Assert.Equal("", mapPlayer.Faction);
            Assert.DoesNotContain(scene.MapFile.SidesList.Players, player => player.Faction == "FactionCivilian");

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void EngineHost_InvalidPackage_FailsWithoutBuildingAScene()
    {
        var scratch = NewSandboxRoot("a6-invalid-package");
        var userRoot = NewSandboxRoot("a6-invalid-package-session");
        try
        {
            var badDirectory = Path.Combine(scratch, "bad");
            Directory.CreateDirectory(badDirectory);
            File.WriteAllText(Path.Combine(badDirectory, "manifest.json"), "not a map package");

            var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
            Assert.True(resolution.Succeeded);

            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);

            var ex = Assert.ThrowsAny<Exception>(() => game.LoadMap(badDirectory, null, GameType.SinglePlayer));
            Assert.IsNotType<NullReferenceException>(ex);

            Assert.Null(game.Scene3D);
            Assert.Null(game.MapContent);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    private static SyntheticFlatMapOptions MissingReferenceOptions(string kind, string key)
    {
        return kind switch
        {
            "terrain" => new SyntheticFlatMapOptions { TerrainTexture = new AssetReference(SyntheticFlatMap.MapSourceId, key) },
            "road" => new SyntheticFlatMapOptions { RoadType = new AssetReference(SyntheticFlatMap.MapSourceId, key) },
            "object" => new SyntheticFlatMapOptions { MarkerType = new AssetReference(SyntheticFlatMap.MapSourceId, key) },
            "team" => new SyntheticFlatMapOptions { OwnerTeam = key },
            "player" => new SyntheticFlatMapOptions { PlayerFaction = key },
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown reference kind."),
        };
    }

    private static string WriteMapPackage(string scratch, string kind, SyntheticFlatMapOptions options)
    {
        var model = SyntheticFlatMap.Build(options);

        // CreateSidesSection declares the team under the same OwnerTeam option, so the sides keep the default team and only the marker names the missing one.
        if (kind == "team")
        {
            model = model with { RetainedSections = [SyntheticFlatMap.CreateSidesSection(new SyntheticFlatMapOptions())] };
        }

        var packageDirectory = Path.Combine(scratch, "package-" + kind);
        var result = SyntheticFlatMap.WritePackage(model, packageDirectory);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return packageDirectory;
    }
}
