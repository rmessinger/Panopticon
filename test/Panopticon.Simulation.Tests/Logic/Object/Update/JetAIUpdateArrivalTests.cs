using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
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
public sealed class JetAIUpdateArrivalTests : IDisposable
{
    private const float ArrivalDistance = 0.3048f;
    private const int MaximumTicks = 8000;
    private static readonly (float X, float Y)[] OrderOffsets =
    [
        (100, 30),
        (200, 60),
        (400, 120),
        (1000, 300),
        (-300, 0),
    ];

    private readonly ITestOutputHelper _output;
    private Game? _game;

    public JetAIUpdateArrivalTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData(100, 30, 0)]
    [InlineData(100, 30, 1)]
    [InlineData(100, 30, -1)]
    [InlineData(100, 30, 2)]
    [InlineData(100, 30, -2)]
    [InlineData(200, 60, 0)]
    [InlineData(200, 60, 1)]
    [InlineData(200, 60, -1)]
    [InlineData(200, 60, 2)]
    [InlineData(200, 60, -2)]
    [InlineData(400, 120, 0)]
    [InlineData(400, 120, 1)]
    [InlineData(400, 120, -1)]
    [InlineData(400, 120, 2)]
    [InlineData(400, 120, -2)]
    [InlineData(1000, 300, 0)]
    [InlineData(1000, 300, 1)]
    [InlineData(1000, 300, -1)]
    [InlineData(1000, 300, 2)]
    [InlineData(1000, 300, -2)]
    [InlineData(-300, 0, 0)]
    [InlineData(-300, 0, 1)]
    [InlineData(-300, 0, -1)]
    [InlineData(-300, 0, 2)]
    [InlineData(-300, 0, -2)]
    public void RaptorUnforcedMoveOrder_Parks(float offsetX, float offsetY, float dx)
    {
        AssertMoveOrderParks("AmericaJetRaptor", "AmericaAirfield", 0, offsetX, offsetY, dx);
    }

    [GameTheory(SageGame.CncGenerals)]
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
    public void OtherJetsUnforcedMoveOrder_Parks(
        string jetName,
        string airfieldName,
        int playerIndex,
        float offsetX,
        float offsetY)
    {
        AssertMoveOrderParks(jetName, airfieldName, playerIndex, offsetX, offsetY, 0);
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData(0.5f)]
    [InlineData(5f)]
    public void FlightArrival_RejectsLateralMiss(float lateral)
    {
        var (jet, update) = CreateJet();
        ConfigureDirectFlight(jet, update);
        var destination = jet.Translation + new Vector3(10, 0, 0);
        Assert.False(Sample(update, jet, 10, destination, jet.Translation));
        Assert.False(Sample(update, jet, 11, destination, destination - new Vector3(10, -lateral, 0)));
        Assert.False(Sample(update, jet, 12, destination, destination + new Vector3(10, lateral, 0)));
    }

    [GameFact(SageGame.CncGenerals)]
    public void FlightArrival_RejectsStepThatStopsShort()
    {
        var (jet, update) = CreateJet();
        ConfigureDirectFlight(jet, update);
        var destination = jet.Translation + new Vector3(10, 0, 0);
        Assert.False(Sample(update, jet, 20, destination, destination - new Vector3(1, 0, 0)));
        Assert.False(Sample(update, jet, 21, destination, destination - new Vector3(0.5f, 0, 0)));
    }

    [GameFact(SageGame.CncGenerals)]
    public void NonParkingJetModule_DoesNotUseFlyThroughCompletion()
    {
        var (jet, update) = CreateJet();
        typeof(JetAIUpdateModuleData)
            .GetProperty(nameof(JetAIUpdateModuleData.KeepsParkingSpaceWhenAirborne))!
            .SetValue(update.ModuleData, false);
        Assert.False(update.ModuleData.KeepsParkingSpaceWhenAirborne);
        update.CurrentJetAIState = JetAIUpdate.JetAIState.MovingTowardsTarget;
        update.SetLocomotor(LocomotorSetType.Normal);
        Assert.Equal(LocomotorAppearance.Wings, update.CurrentLocomotor!.Appearance);
        var destination = jet.Translation + new Vector3(10, 0, 0);
        var start = destination - new Vector3(1, 0, 0);
        var end = destination + new Vector3(1, 0, 0);

        Assert.False(Sample(update, jet, 25, destination, start));
        Assert.False(Sample(update, jet, 26, destination, end));
    }

    [GameFact(SageGame.CncGenerals)]
    public void FlightArrival_RetargetAndOldSampleDoNotCount()
    {
        var (jet, update) = CreateJet();
        ConfigureDirectFlight(jet, update);
        var oldDestination = jet.Translation + new Vector3(10, 0, 0);
        var newDestination = jet.Translation + new Vector3(11, 0, 0);
        Assert.False(Sample(update, jet, 30, oldDestination, oldDestination - new Vector3(1, 0, 0)));
        Assert.False(Sample(update, jet, 31, newDestination, newDestination - new Vector3(0.2f, 0, 0)));
        Assert.True(Sample(update, jet, 32, newDestination, newDestination + new Vector3(0.2f, 0, 0)));

        var distantDestination = jet.Translation + new Vector3(10, 0, 0);
        Assert.False(Sample(update, jet, 40, distantDestination, distantDestination - new Vector3(10, 0, 0)));
        Assert.False(Sample(update, jet, 42, distantDestination, distantDestination + new Vector3(10, 0, 0)));
        Assert.True(Sample(update, jet, 43, distantDestination, distantDestination - new Vector3(10, 0, 0)));
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData(JetAIUpdate.JetAIState.MovingTowardsStart, LocomotorSetType.Taxiing)]
    [InlineData(JetAIUpdate.JetAIState.ReturningToBase, LocomotorSetType.Normal)]
    [InlineData(JetAIUpdate.JetAIState.Landing, LocomotorSetType.Normal)]
    public void FlightArrival_RejectsNonOutboundStates(
        JetAIUpdate.JetAIState state,
        LocomotorSetType locomotor)
    {
        var (jet, update) = CreateJet();
        ConfigureDirectFlight(jet, update);
        var destination = jet.Translation + new Vector3(10, 0, 0);
        Assert.False(Sample(update, jet, 50, destination, destination - new Vector3(1, 0, 0)));
        update.CurrentJetAIState = state;
        update.SetLocomotor(locomotor);
        Assert.False(Sample(update, jet, 51, destination, destination + new Vector3(1, 0, 0)));
    }

    [GameFact(SageGame.CncGenerals)]
    public void FlightArrival_RejectsAttackPursuitAndLiveWeaponTarget()
    {
        var (jet, update) = CreateJet();
        ConfigureDirectFlight(jet, update);
        var destination = jet.Translation + new Vector3(10, 0, 0);
        Assert.False(Sample(update, jet, 60, destination, destination - new Vector3(1, 0, 0)));
        typeof(JetAIUpdate)
            .GetField("_attackLocomotorActive", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(update, true);
        Assert.False(Sample(update, jet, 61, destination, destination + new Vector3(1, 0, 0)));
        typeof(JetAIUpdate)
            .GetField("_attackLocomotorActive", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(update, false);

        var weapon = Assert.IsType<Panopticon.Logic.Object.Weapon>(jet.CurrentWeapon);
        weapon.SetTarget(new WeaponTarget(destination));
        Assert.False(Sample(update, jet, 62, destination, destination - new Vector3(1, 0, 0)));
        Assert.False(Sample(update, jet, 63, destination, destination + new Vector3(1, 0, 0)));
    }

    [GameFact(SageGame.CncGenerals)]
    public void AirborneJetBehindDestination_DoesNotCompleteUntilStepPassesWithinArrivalDistance()
    {
        var (jet, update) = CreateJet(withBase: true);
        var firstDestination = jet.Translation + new Vector3(200, 60, 0);
        update.SetTargetPoint(firstDestination);
        var sawOutboundFlight = false;
        for (var tick = 0; tick < 1200; tick++)
        {
            _game!.Update([]);
            if (update.CurrentJetAIState == JetAIUpdate.JetAIState.MovingTowardsTarget)
            {
                sawOutboundFlight = true;
                break;
            }
        }

        Assert.True(sawOutboundFlight, "The jet did not reach MovingTowardsTarget for its initial order");
        var direction = jet.UnitDirectionVector2D;
        var destination = jet.Translation - new Vector3(direction.X, direction.Y, 0) * 100;
        update.SetTargetPoint(destination);

        Vector3? previousLogicPosition = null;
        var sawDestination = false;
        var completionTick = -1;
        var completionSegmentDistance = float.PositiveInfinity;
        var firstCloseSegmentTick = -1;
        var minimumSegmentDistance = float.PositiveInfinity;
        for (var tick = 0; tick < MaximumTicks; tick++)
        {
            var currentLogicPosition = jet.Translation;
            var segmentDistance = previousLogicPosition is { } previous
                ? DistanceToSegment2D(destination, previous, currentLogicPosition)
                : float.PositiveInfinity;
            if (segmentDistance < minimumSegmentDistance)
            {
                minimumSegmentDistance = segmentDistance;
            }

            if (segmentDistance <= ArrivalDistance && firstCloseSegmentTick < 0)
            {
                firstCloseSegmentTick = tick;
            }

            var destinationWasPending = update.TargetPoints.Any(point => IsSameDestination(point, destination));
            _game!.Update([]);
            var destinationIsPending = update.TargetPoints.Any(point => IsSameDestination(point, destination));
            if (destinationWasPending && !destinationIsPending)
            {
                completionTick = tick;
                completionSegmentDistance = segmentDistance;
                sawDestination = true;
                break;
            }

            Assert.NotEqual(
                JetAIUpdate.JetAIState.ReachedTargetPoint,
                update.CurrentJetAIState);
            previousLogicPosition = currentLogicPosition;
        }

        Assert.True(sawDestination, $"Destination did not complete; state={update.CurrentJetAIState}, targetDistance={Distance2D(jet.Translation, destination):F3} m, minimumStepDistance={minimumSegmentDistance:F3} m");
        Assert.True(firstCloseSegmentTick >= 0, "No flown step passed within CloseEnoughDist of the destination");
        Assert.True(
            completionSegmentDistance <= ArrivalDistance,
            $"Destination completed on tick {completionTick} with segment distance {completionSegmentDistance:F3} m, first close step was {firstCloseSegmentTick}");
        Assert.True(
            completionTick >= firstCloseSegmentTick,
            $"Destination completed on tick {completionTick} before a close step at {firstCloseSegmentTick}");
    }

    private void AssertMoveOrderParks(
        string jetName,
        string airfieldName,
        int playerIndex,
        float offsetX,
        float offsetY,
        float dx)
    {
        var (jet, update) = CreateJet(jetName, airfieldName, playerIndex, withBase: true);
        var destination = jet.Translation + new Vector3(offsetX + dx, offsetY, 0);
        update.SetTargetPoint(destination);
        var sawOutboundFlight = false;
        var parked = false;
        var minimumSegmentDistance = float.PositiveInfinity;
        var minimumSegmentTick = -1;
        var previousLogicPosition = jet.Translation;
        var lastLateral = float.NaN;
        var lastDistance = float.PositiveInfinity;

        for (var tick = 0; tick < MaximumTicks; tick++)
        {
            var segmentStart = previousLogicPosition;
            var segmentEnd = jet.Translation;
            if (sawOutboundFlight)
            {
                var segmentDistance = DistanceToSegment2D(destination, segmentStart, segmentEnd);
                if (segmentDistance < minimumSegmentDistance)
                {
                    minimumSegmentDistance = segmentDistance;
                    minimumSegmentTick = tick;
                }

                lastLateral = SignedLateralAtClosestPoint(destination, segmentStart, segmentEnd);
                lastDistance = Distance2D(jet.Translation, destination);
            }

            _game!.Update([]);
            var state = update.CurrentJetAIState;
            sawOutboundFlight |= state == JetAIUpdate.JetAIState.MovingTowardsTarget;
            if (sawOutboundFlight && state == JetAIUpdate.JetAIState.Parked)
            {
                parked = true;
                break;
            }

            previousLogicPosition = segmentEnd;
        }

        _output.WriteLine($"{jetName} order=({offsetX:+0;-0;0},{offsetY:+0;-0;0}) dx={dx:+0;-0;0}: parked={parked}, state={update.CurrentJetAIState}, stepMiss={minimumSegmentDistance:F3}m at tick {minimumSegmentTick}");
        Assert.True(
            parked,
            $"{jetName} order=({offsetX},{offsetY}) dx={dx} did not park after {MaximumTicks} ticks; state={update.CurrentJetAIState}, targetDistance={lastDistance:F3}m, lateral={lastLateral:F3}m, minimumStepDistance={minimumSegmentDistance:F3}m at tick {minimumSegmentTick}");
    }

    private (GameObject Jet, JetAIUpdate Update) CreateJet(
        string jetName = "AmericaJetRaptor",
        string airfieldName = "AmericaAirfield",
        int playerIndex = 0,
        bool withBase = false)
    {
        _game ??= CreateGame();
        const float scale = (float)UnitConversionPolicy.GeneralsFeetToMeters;
        var position = new Vector3(600 * scale, 600 * scale, 0);
        var terrain = _game.GameEngine.Terrain.HeightMap.GetHeight(position.X, position.Y);
        position.Z = terrain;
        var definition = _game.AssetStore.ObjectDefinitions.GetByName(jetName)!;
        var jet = _game.Scene3D.GameObjects.CreateObject(definition, _game.Scene3D.Players[playerIndex]);
        jet.UpdateTransform(position, null);
        if (withBase)
        {
            var baseDefinition = _game.AssetStore.ObjectDefinitions.GetByName(airfieldName)!;
            var airfield = _game.Scene3D.GameObjects.CreateObject(baseDefinition, _game.Scene3D.Players[playerIndex]);
            airfield.UpdateTransform(new Vector3(position.X, position.Y, terrain), null);
            var parking = airfield.FindBehavior<ParkingPlaceBehaviour>()!;
            parking.EnqueueObject();
            parking.ReportSpawn(jet.Id);
            var update = (JetAIUpdate)jet.AIUpdate!;
            update.SetLocomotor(LocomotorSetType.Taxiing);
            update.Base = airfield;
            jet.SetTransformMatrix(parking.GetUnitCreateTransform(false, jet.Id).Matrix * airfield.TransformMatrix);
        }

        return (jet, (JetAIUpdate)jet.AIUpdate!);
    }

    private void ConfigureDirectFlight(GameObject jet, JetAIUpdate update)
    {
        update.CurrentJetAIState = JetAIUpdate.JetAIState.MovingTowardsTarget;
        update.SetLocomotor(LocomotorSetType.Normal);
        Assert.Equal(LocomotorAppearance.Wings, update.CurrentLocomotor!.Appearance);
        Assert.False(update.CurrentLocomotor.LocomotorTemplate.CloseEnoughDist3D);
    }

    private bool Sample(JetAIUpdate update, GameObject jet, uint frame, Vector3 destination, Vector3 position)
    {
        jet.SetTranslation(position);
        SetCurrentFrame(new LogicFrame(frame));
        return update.HasFlownThroughDestination(destination, ArrivalDistance);
    }

    private void SetCurrentFrame(LogicFrame frame)
    {
        typeof(GameLogic)
            .GetField("_currentFrame", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_game!.GameEngine.GameLogic, frame);
    }

    private static float DistanceToSegment2D(Vector3 destination, Vector3 start, Vector3 end)
    {
        var goal = new Vector2(destination.X, destination.Y);
        var start2D = new Vector2(start.X, start.Y);
        var segment = new Vector2(end.X - start.X, end.Y - start.Y);
        var lengthSquared = segment.LengthSquared();
        var fraction = lengthSquared <= float.Epsilon
            ? 0
            : Math.Clamp(Vector2.Dot(goal - start2D, segment) / lengthSquared, 0, 1);
        return Vector2.Distance(goal, start2D + (segment * fraction));
    }

    private static float SignedLateralAtClosestPoint(Vector3 destination, Vector3 start, Vector3 end)
    {
        var direction = new Vector2(end.X - start.X, end.Y - start.Y);
        if (direction.LengthSquared() <= float.Epsilon)
        {
            return 0;
        }

        direction = Vector2.Normalize(direction);
        var fromStart = new Vector2(destination.X - start.X, destination.Y - start.Y);
        return (direction.X * fromStart.Y) - (direction.Y * fromStart.X);
    }

    private static float Distance2D(Vector3 first, Vector3 second)
    {
        return Vector2.Distance(new Vector2(first.X, first.Y), new Vector2(second.X, second.Y));
    }

    private static bool IsSameDestination(Vector3 point, Vector3 destination)
    {
        return Vector2.DistanceSquared(new Vector2(point.X, point.Y), new Vector2(destination.X, destination.Y)) < 0.0001f;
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
