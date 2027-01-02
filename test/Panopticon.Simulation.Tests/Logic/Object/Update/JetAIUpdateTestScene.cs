using System;
using System.Numerics;
using Panopticon.Client;
using Panopticon.Content;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Loaders;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;

namespace Panopticon.Tests.Logic.Object.Update;

/// <summary>
/// Alpine Assault scene with one jet parked on a flattened pad, used by the jet pose tests.
/// </summary>
internal sealed class JetAIUpdateTestScene : IDisposable
{
    private const float Scale = (float)UnitConversionPolicy.GeneralsFeetToMeters;
    private Game? _game;

    internal Game Game => _game ??= CreateGame();

    internal sealed record Jet(GameObject Object, Drawable Drawable, float Terrain);

    internal Jet CreateJet(
        float aboveTerrain,
        float minHeight,
        bool withBase = true,
        string jetName = "AmericaJetRaptor",
        string airfieldName = "AmericaAirfield",
        int playerIndex = 0)
    {
        var game = Game;
        var position = new Vector3(600 * Scale, 600 * Scale, 0);
        FlattenTerrainAround(position.X, position.Y, 35);
        var terrain = game.GameEngine.Terrain.HeightMap.GetHeight(position.X, position.Y);
        position.Z = terrain + aboveTerrain;
        var definition = game.AssetStore.ObjectDefinitions.GetByName(jetName)!;
        var jet = game.Scene3D.GameObjects.CreateObject(definition, game.Scene3D.Players[playerIndex]);
        jet.UpdateTransform(position, null);
        var drawable = new Drawable(definition, game.GameEngine, jet);
        jet.Client = drawable;
        var moduleData = ((JetAIUpdate)jet.AIUpdate!).ModuleData;
        typeof(JetAIUpdateModuleData).GetProperty(nameof(JetAIUpdateModuleData.MinHeight))!
            .SetValue(moduleData, minHeight);
        if (withBase)
        {
            var baseDefinition = game.AssetStore.ObjectDefinitions.GetByName(airfieldName)!;
            var airfield = game.Scene3D.GameObjects.CreateObject(baseDefinition, game.Scene3D.Players[playerIndex]);
            airfield.UpdateTransform(new Vector3(position.X, position.Y, terrain), null);
            var parking = airfield.FindBehavior<ParkingPlaceBehaviour>()!;
            parking.EnqueueObject();
            parking.ReportSpawn(jet.Id);
            var jetUpdate = (JetAIUpdate)jet.AIUpdate!;
            jetUpdate.SetLocomotor(LocomotorSetType.Taxiing);
            jetUpdate.Base = airfield;
            airfield.Client = new Drawable(baseDefinition, game.GameEngine, airfield);
            jet.SetTransformMatrix(parking.GetUnitCreateTransform(false, jet.Id).Matrix * airfield.TransformMatrix);
        }

        return new Jet(jet, drawable, terrain);
    }

    internal static Matrix4x4 World(GameObject jet) => jet.ModelTransform.Matrix * jet.Transform.Matrix;

    internal void FlattenTerrainAround(float x, float y, float radius)
    {
        var heightMap = Game.GameEngine.Terrain.HeightMap;
        var first = heightMap.GetTilePosition(new Vector2(x - radius, y - radius))!.Value;
        var last = heightMap.GetTilePosition(new Vector2(x + radius, y + radius))!.Value;
        var flatHeight = heightMap.GetHeight(x, y);
        for (var mapX = first.X; mapX <= last.X; mapX++)
        {
            for (var mapY = first.Y; mapY <= last.Y; mapY++)
            {
                heightMap.SetHeight(mapX, mapY, flatHeight);
            }
        }
    }

    private static Game CreateGame()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);
        Platform.Start();
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);
        var players = new PlayerSetting[]
        {
            new(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
            new(2, "FactionGLA", new ColorRgb(0, 0, 255), 0, PlayerOwner.EasyAi, "GLA"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), players, 1, isMultiPlayer: false);
        game.StartRun();
        game.EnableFixedLogicTimestep();
        return game;
    }

    public void Dispose()
    {
        _game?.Dispose();
    }
}
