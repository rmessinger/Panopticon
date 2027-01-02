using System;
using System.Numerics;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Logic.Object.Update;

[Collection("SerialGameTests")]
public sealed class JetAIUpdateRunwayTakeoffTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private Game? _game;

    public JetAIUpdateRunwayTakeoffTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0, 100, 30)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0, 200, 60)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0, 400, 120)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0, 1000, 300)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0, -300, 0)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1, 100, 30)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1, 200, 60)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1, 400, 120)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1, 1000, 300)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1, -300, 0)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0, 100, 30)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0, 200, 60)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0, 400, 120)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0, 1000, 300)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0, -300, 0)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0, 100, 30)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0, 200, 60)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0, 400, 120)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0, 1000, 300)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0, -300, 0)]
    public void RunwayExit_DoesNotLeavePassedRunwayEndPending(
        string jetName,
        string airfieldName,
        int playerIndex,
        float offsetX,
        float offsetY)
    {
        var (jet, update) = CreateJet(jetName, airfieldName, playerIndex);
        var destination = jet.Translation + new Vector3(offsetX, offsetY, 0);
        update.SetTargetPoint(destination);
        var parking = update.Base!.FindBehavior<ParkingPlaceBehaviour>()!;
        var runwayEnd = update.Base.ToWorldspace(parking.GetRunwayEndPoint(jet.Id));

        for (var tick = 0; tick < 1200; tick++)
        {
            var wasStarting = update.CurrentJetAIState == JetAIUpdate.JetAIState.Starting;
            _game!.Update([]);
            if (!wasStarting || update.CurrentJetAIState != JetAIUpdate.JetAIState.MovingTowardsTarget)
            {
                continue;
            }

            var speed = jet.Physics!.Velocity.Length();
            var maxSpeed = update.CurrentLocomotor!.GetMaxSpeedForCondition(jet.BodyModule.DamageState);
            var speedRatio = speed / maxSpeed;
            var direction = jet.UnitDirectionVector2D;
            var beyondDot = Vector2.Dot(
                new Vector2(jet.Translation.X - runwayEnd.X, jet.Translation.Y - runwayEnd.Y),
                new Vector2(direction.X, direction.Y));
            var endedBeyondRunway = speedRatio < update.ModuleData.TakeoffSpeedForMaxLift && beyondDot > 0;
            if (endedBeyondRunway)
            {
                Assert.DoesNotContain(runwayEnd, update.TargetPoints);
                Assert.Contains(destination, update.TargetPoints);
            }

            _output.WriteLine(
                $"{jetName} target=({offsetX},{offsetY}) speedRatio={speedRatio:F3} beyondDot={beyondDot:F3} endedBeyond={endedBeyondRunway} points={update.TargetPoints.Count}");
            return;
        }

        Assert.Fail($"{jetName} did not reach MovingTowardsTarget within 1200 ticks");
    }

    private (GameObject Jet, JetAIUpdate Update) CreateJet(
        string jetName,
        string airfieldName,
        int playerIndex)
    {
        _game ??= CreateGame();
        const float scale = (float)UnitConversionPolicy.GeneralsFeetToMeters;
        var position = new Vector3(600 * scale, 600 * scale, 0);
        position.Z = _game.GameEngine.Terrain.HeightMap.GetHeight(position.X, position.Y);
        var airfield = _game.Scene3D.GameObjects.CreateObject(
            _game.AssetStore.ObjectDefinitions.GetByName(airfieldName)!, _game.Scene3D.Players[playerIndex]);
        airfield.UpdateTransform(position, null);
        var parking = airfield.FindBehavior<ParkingPlaceBehaviour>()!;
        parking.EnqueueObject();
        var jet = _game.Scene3D.GameObjects.CreateObject(
            _game.AssetStore.ObjectDefinitions.GetByName(jetName)!, _game.Scene3D.Players[playerIndex]);
        jet.UpdateTransform(position, null);
        parking.ReportSpawn(jet.Id);
        var update = (JetAIUpdate)jet.AIUpdate!;
        update.SetLocomotor(LocomotorSetType.Taxiing);
        update.Base = airfield;
        jet.SetTransformMatrix(parking.GetUnitCreateTransform(false, jet.Id).Matrix * airfield.TransformMatrix);
        return (jet, update);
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
        game.StartSkirmishOrMultiPlayerGame(
            "maps/alpine assault/alpine assault.map",
            new EchoConnection(),
            players,
            1,
            isMultiPlayer: false);
        game.StartRun();
        game.EnableFixedLogicTimestep();
        return game;
    }

    public void Dispose()
    {
        _game?.Dispose();
    }
}
