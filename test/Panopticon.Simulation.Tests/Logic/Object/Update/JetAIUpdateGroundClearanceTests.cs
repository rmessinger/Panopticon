using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Client;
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
public sealed class JetAIUpdateGroundClearanceTests : IDisposable
{
    private const float Scale = (float)UnitConversionPolicy.GeneralsFeetToMeters;
    private Game? _game;
    private readonly ITestOutputHelper _output;

    public JetAIUpdateGroundClearanceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void GroundedJet_RendersAtMinimumHeight()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f);
        jet.AIUpdate!.Update();
        AssertRenderedHeight(jet, drawable, terrain + 1.524f);
    }

    [GameFact(SageGame.CncGenerals)]
    public void PartlyClimbedJet_RendersAtMinimumHeight()
    {
        var (jet, drawable, terrain) = CreateJet(0.75f, 1.524f);
        jet.AIUpdate!.Update();
        AssertRenderedHeight(jet, drawable, terrain + 1.524f);
    }

    [GameFact(SageGame.CncGenerals)]
    public void JetAboveMinimumHeight_ResetsLiftToIdentity()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f);
        jet.AIUpdate!.Update();
        jet.SetTranslation(new Vector3(jet.Translation.X, jet.Translation.Y, terrain + 2));
        jet.AIUpdate.Update();
        Assert.Equal(0, ((JetAIUpdate)jet.AIUpdate).GetRenderLift());
    }

    [GameFact(SageGame.CncGenerals)]
    public void ZeroMinimumHeight_UsesIdentity()
    {
        var (jet, drawable, _) = CreateJet(0, 0);
        jet.AIUpdate!.Update();
        Assert.Equal(0, ((JetAIUpdate)jet.AIUpdate).GetRenderLift());
    }

    [GameFact(SageGame.CncGenerals)]
    public void ImportedCruisingHeight_DoesNotLift()
    {
        var (jet, _, terrain) = CreateJet(0, 48, withBase: true);
        var update = (JetAIUpdate)jet.AIUpdate!;
        update.ModuleData.ImportedMinHeight = 48;
        jet.AIUpdate.Update();
        var currentTerrain = _game!.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
        Assert.Equal(currentTerrain + update.ModuleData.MinHeight, jet.Translation.Z, 3);
        Assert.Equal(0, update.GetRenderLift());
    }

    [GameFact(SageGame.CncGenerals)]
    public void MapPlacedJetWithoutBase_IsLifted()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f);
        Assert.Null(((JetAIUpdate)jet.AIUpdate!).Base);
        jet.AIUpdate!.Update();
        AssertRenderedHeight(jet, drawable, terrain + 1.524f);
    }

    [GameFact(SageGame.CncGenerals)]
    public void RenderLiftDoesNotChangeLogicTranslation()
    {
        var (jet, _, terrain) = CreateJet(0, 1.524f);
        jet.SetTranslation(jet.Translation with { Z = terrain });
        var initialZ = jet.Translation.Z;
        jet.AIUpdate!.Update();
        Assert.Equal(initialZ, jet.Translation.Z, 3);
    }

    [GameFact(SageGame.CncGenerals)]
    public void DefinitionScaleDoesNotScaleWorldLift()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f, 2);
        jet.UpdateTransform(jet.Translation, jet.Rotation, 2);
        jet.AIUpdate!.Update();
        AssertRenderedHeight(jet, drawable, terrain + 1.524f);
    }

    [GameFact(SageGame.CncGenerals)]
    public void AirfieldParkedJet_RemainsAtMinimumRenderedHeightOverTicks()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f, withBase: true);
        for (var i = 0; i < 120; i++)
        {
            _game!.Update([]);
        }

        var heights = new List<float>();
        var logicHeights = new List<float>();
        for (var i = 0; i < 8; i++)
        {
            _game!.Update([]);
            var world = BuildPosedRenderMatrix(drawable, jet.ModelTransform.Matrix * jet.Transform.Matrix);
            var currentTerrain = _game.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
            heights.Add(Vector3.Transform(Vector3.Zero, world).Z - currentTerrain);
            logicHeights.Add(jet.Translation.Z - currentTerrain);
            Assert.True(MathF.Abs(jet.Physics!.Velocity.Z) < 0.05f, $"Parked tick {i}: vz={jet.Physics.Velocity.Z}");
            Assert.True(MathF.Abs(logicHeights[^1]) < 0.05f, $"Parked tick {i}: h={logicHeights[^1]}");
        }

        Assert.All(heights, height => Assert.InRange(MathF.Abs(height - 1.524f), 0, 0.05f));
        _output.WriteLine($"Rendered Z above terrain: {string.Join(", ", heights)}");
        _output.WriteLine($"Logic Z above terrain: {string.Join(", ", logicHeights)}");
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0, false)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0, true)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0, false)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0, false)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1, false)]
    public void RunwayTakeoff_CompletesAndReleasesRunway(string jetName, string airfieldName, int playerIndex, bool farMoveOrder)
    {
        var (jet, drawable, _) = CreateJet(0, 1.524f, withBase: true, jetName: jetName, airfieldName: airfieldName, playerIndex: playerIndex);
        var update = (JetAIUpdate)jet.AIUpdate!;
        update.SetTargetPoint(jet.Translation + (farMoveOrder ? new Vector3(1000, 300, 0) : new Vector3(100, 30, 0)));
        var startingTicks = 0;
        var endedBy = "not reached";
        var maximumNoseDownPitch = float.NegativeInfinity;
        const int maximumTicks = 1200;

        for (var tick = 0; tick < maximumTicks; tick++)
        {
            _game!.Update([]);
            if (update.CurrentJetAIState == JetAIUpdate.JetAIState.Starting)
            {
                startingTicks++;
            }

            var world = BuildPosedRenderMatrix(drawable, jet.ModelTransform.Matrix * jet.Transform.Matrix);
            var nose = Vector3.TransformNormal(Vector3.UnitX, world);
            maximumNoseDownPitch = MathF.Max(maximumNoseDownPitch, MathF.Asin(Math.Clamp(-nose.Z, -1, 1)) * (180 / MathF.PI));

            if (update.CurrentJetAIState == JetAIUpdate.JetAIState.MovingTowardsTarget)
            {
                var speed = jet.Physics!.Velocity.Length();
                var maxSpeed = update.CurrentLocomotor!.GetMaxSpeedForCondition(jet.BodyModule.DamageState);
                var speedPercentage = speed / maxSpeed;
                endedBy = speedPercentage >= (float)update.ModuleData.TakeoffSpeedForMaxLift ? "speed threshold" : "runway end";
                break;
            }
        }

        var parking = update.Base!.FindBehavior<ParkingPlaceBehaviour>()!;
        var assignments = (Array)typeof(ParkingPlaceBehaviour)
            .GetField("_runwayAssignments", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(parking)!;
        var runwayReleased = assignments.Cast<object>().All(assignment =>
            !Equals(assignment.GetType().GetProperty("Aircraft1Id")!.GetValue(assignment), jet.Id)
            && !Equals(assignment.GetType().GetProperty("Aircraft2Id")!.GetValue(assignment), jet.Id));
        _output.WriteLine($"{jetName} far={farMoveOrder}: Starting ticks={startingTicks}; ended by={endedBy}; max nose-down pitch={maximumNoseDownPitch:F3}; runway released={runwayReleased}");
        Assert.Equal(JetAIUpdate.JetAIState.MovingTowardsTarget, update.CurrentJetAIState);
        Assert.True(runwayReleased, $"{jetName} did not release its runway");
        Assert.True(maximumNoseDownPitch <= 5, $"{jetName} nose-down takeoff pitch reached {maximumNoseDownPitch:F3} degrees");
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData(200, 60, true)]
    [InlineData(400, 120, true)]
    [InlineData(-300, 0, true)]
    [InlineData(100, 30, false)]
    public void RenderLift_RemainsBoundedThroughUnforcedMoveOrder(float offsetX, float offsetY, bool expectParked)
    {
        var (jet, drawable, _) = CreateJet(0, 1.524f, withBase: true);
        var update = (JetAIUpdate)jet.AIUpdate!;
        update.SetTargetPoint(jet.Translation + new Vector3(offsetX, offsetY, 0));
        var statesVisited = new HashSet<JetAIUpdate.JetAIState>();
        var records = new List<(int Tick, JetAIUpdate.JetAIState State, float LogicHeight, float VerticalVelocity, float HorizontalSpeed, float Pitch, float FrontClearance, float RearClearance)>();
        var csvPath = offsetX == 200 && offsetY == 60 ? Environment.GetEnvironmentVariable("OP1286_POSE_CSV") : null;
        StreamWriter? csv = null;
        if (!string.IsNullOrWhiteSpace(csvPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);
            csv = new StreamWriter(csvPath);
            csv.WriteLine("tick,state,locomotor,h,vz,pitchDeg,frontClearance,rearClearance");
        }

        const int maximumTicks = 8000;
        var visitedStarting = false;
        var visitedReturning = false;
        var reachedParked = false;
        try
        {
            for (var tick = 0; tick < maximumTicks; tick++)
            {
                _game!.Update([]);
                var state = update.CurrentJetAIState;
                statesVisited.Add(state);
                visitedStarting |= state == JetAIUpdate.JetAIState.Starting;
                visitedReturning |= state == JetAIUpdate.JetAIState.ReturningToBase;
                var world = BuildPosedRenderMatrix(drawable, jet.ModelTransform.Matrix * jet.Transform.Matrix);
                var probes = new[]
                {
                    new Vector3(6.61f, 0, -0.21f),
                    new Vector3(2.65f, 0, -0.59f),
                    new Vector3(-5.03f, 0, -0.59f),
                    new Vector3(-5.61f, 0, 0),
                };
                var clearances = probes.Select(probe =>
                {
                    var point = Vector3.Transform(probe, world);
                    return point.Z - _game.GameEngine.Terrain.HeightMap.GetHeight(point.X, point.Y);
                }).ToArray();
                var frontClearance = MathF.Min(clearances[0], clearances[1]);
                var rearClearance = MathF.Min(clearances[2], clearances[3]);
                var noseVector = Vector3.TransformNormal(Vector3.UnitX, world);
                var pitch = MathF.Asin(Math.Clamp(-noseVector.Z, -1, 1)) * (180 / MathF.PI);
                var terrain = _game.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
                var logicHeight = jet.Translation.Z - terrain;
                var velocity = jet.Physics!.Velocity;
                var horizontalSpeed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);
                var record = (tick, state, logicHeight, velocity.Z, horizontalSpeed, pitch, frontClearance, rearClearance);
                records.Add(record);
                csv?.WriteLine(string.Join(",", tick, state, update.CurrentLocomotor?.LocomotorTemplate.Name ?? "", logicHeight.ToString("F4", CultureInfo.InvariantCulture), velocity.Z.ToString("F4", CultureInfo.InvariantCulture), pitch.ToString("F4", CultureInfo.InvariantCulture), frontClearance.ToString("F4", CultureInfo.InvariantCulture), rearClearance.ToString("F4", CultureInfo.InvariantCulture)));
                if (visitedStarting && visitedReturning && state == JetAIUpdate.JetAIState.Parked)
                {
                    reachedParked = true;
                    break;
                }
            }
        }
        finally
        {
            csv?.Dispose();
        }

        var flightRecords = records.Where(record => record.State is JetAIUpdate.JetAIState.MovingTowardsStart or JetAIUpdate.JetAIState.PreparingStart or JetAIUpdate.JetAIState.Starting
            || record.State == JetAIUpdate.JetAIState.MovingTowardsTarget && record.LogicHeight < 5).ToArray();
        var groundRecords = records.Where(record => record.State is JetAIUpdate.JetAIState.Landing or JetAIUpdate.JetAIState.MovingBackToHangar or JetAIUpdate.JetAIState.JustCreated or JetAIUpdate.JetAIState.MovingToParkingPlace or JetAIUpdate.JetAIState.ReachedParkingPlace or JetAIUpdate.JetAIState.Rotating or JetAIUpdate.JetAIState.Parked
            || record.State == JetAIUpdate.JetAIState.ReturningToBase && record.LogicHeight < 5).ToArray();
        var maximumFlightNoseDown = flightRecords.Max(record => record.Pitch);
        var maximumGroundNoseDown = groundRecords.Max(record => record.Pitch);
        var rearViolations = records.Where(record => record.RearClearance < 0.098f).ToArray();
        _output.WriteLine($"Offset ({offsetX},{offsetY}): ticks={records.Count}; states={string.Join(", ", statesVisited)}; Parked={reachedParked}");
        WriteExtremum("Minimum front clearance", records.MinBy(record => record.FrontClearance), record => record.FrontClearance);
        WriteExtremum("Minimum rear clearance", records.MinBy(record => record.RearClearance), record => record.RearClearance);
        WriteExtremum("Maximum nose-down pitch", records.MaxBy(record => record.Pitch), record => record.Pitch);
        WriteExtremum("Maximum nose-up pitch", records.MinBy(record => record.Pitch), record => record.Pitch);
        _output.WriteLine($"Ground-to-flight nose-down max: {maximumFlightNoseDown:F3}; landing/ground nose-down max: {maximumGroundNoseDown:F3}; rear clearance violations: {rearViolations.Length}");
        Assert.All(records, record => Assert.True(record.FrontClearance >= 0.098f, $"Front clearance {record.FrontClearance:F3} at tick {record.Tick}, state {record.State}"));
        Assert.All(flightRecords, record => Assert.True(record.Pitch <= 5, $"Ground-to-flight nose-down pitch {record.Pitch:F3} at tick {record.Tick}, state {record.State}"));
        Assert.All(groundRecords, record => Assert.True(record.Pitch <= 5, $"Landing/ground nose-down pitch {record.Pitch:F3} at tick {record.Tick}, state {record.State}"));
        Assert.Contains(records, record => record.State == JetAIUpdate.JetAIState.MovingTowardsTarget && record.VerticalVelocity > 0 && record.Pitch < -0.1f);
        if (expectParked)
        {
            Assert.True(reachedParked, $"Offset ({offsetX},{offsetY}) did not return to Parked within {maximumTicks} ticks");
        }
    }

    private (GameObject Jet, Drawable Drawable, float Terrain) CreateJet(
        float aboveTerrain,
        float minHeight,
        float scale = 1,
        bool withBase = false,
        string jetName = "AmericaJetRaptor",
        string airfieldName = "AmericaAirfield",
        int playerIndex = 0)
    {
        _game ??= CreateGame();
        var position = new Vector3(600 * Scale, 600 * Scale, 0);
        var terrain = _game.GameEngine.Terrain.HeightMap.GetHeight(position.X, position.Y);
        position.Z = terrain + aboveTerrain;
        var definition = _game.AssetStore.ObjectDefinitions.GetByName(jetName)!;
        definition.Scale = scale;
        var jet = _game.Scene3D.GameObjects.CreateObject(definition, _game.Scene3D.Players[playerIndex]);
        jet.UpdateTransform(position, null);
        var drawable = new Drawable(definition, _game.GameEngine, jet);
        jet.Client = drawable;
        var moduleData = ((JetAIUpdate)jet.AIUpdate!).ModuleData;
        typeof(JetAIUpdateModuleData).GetProperty(nameof(JetAIUpdateModuleData.MinHeight))!
            .SetValue(moduleData, minHeight);
        if (withBase)
        {
            var baseDefinition = _game.AssetStore.ObjectDefinitions.GetByName(airfieldName)!;
            var airfield = _game.Scene3D.GameObjects.CreateObject(baseDefinition, _game.Scene3D.Players[playerIndex]);
            airfield.UpdateTransform(new Vector3(position.X, position.Y, terrain), null);
            var parking = airfield.FindBehavior<ParkingPlaceBehaviour>()!;
            parking.EnqueueObject();
            parking.ReportSpawn(jet.Id);
            var jetUpdate = (JetAIUpdate)jet.AIUpdate!;
            jetUpdate.SetLocomotor(LocomotorSetType.Taxiing);
            jetUpdate.Base = airfield;
            jet.SetTransformMatrix(parking.GetUnitCreateTransform(false, jet.Id).Matrix * airfield.TransformMatrix);
        }
        return (jet, drawable, terrain);
    }

    private void WriteViolationSummary(string label, IEnumerable<(int Tick, JetAIUpdate.JetAIState State)> violations)
    {
        var values = violations.ToArray();
        _output.WriteLine($"{label} violations: {values.Length}; states: {string.Join(", ", values.Select(value => value.State).Distinct())}");
    }

    private static Matrix4x4 BuildPosedRenderMatrix(Drawable drawable, in Matrix4x4 worldMatrix)
    {
        var poseMethod = typeof(Drawable).GetMethod("BuildPosedRenderMatrix", BindingFlags.Instance | BindingFlags.NonPublic);
        if (poseMethod != null)
        {
            return (Matrix4x4)poseMethod.Invoke(drawable, [worldMatrix])!;
        }

        var matrix = drawable.BuildRenderMatrix(worldMatrix);
        object?[] arguments = [matrix];
        typeof(Drawable).GetMethod("ApplyPhysicsTransform", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(drawable, arguments);
        return (Matrix4x4)arguments[0]!;
    }

    private void WriteExtremum(string label, (int Tick, JetAIUpdate.JetAIState State, float LogicHeight, float VerticalVelocity, float HorizontalSpeed, float Pitch, float FrontClearance, float RearClearance) record, Func<(int Tick, JetAIUpdate.JetAIState State, float LogicHeight, float VerticalVelocity, float HorizontalSpeed, float Pitch, float FrontClearance, float RearClearance), float> value)
    {
        _output.WriteLine($"{label}: {value(record):F3} at tick {record.Tick}, {record.State}, h={record.LogicHeight:F3}");
    }

    private static void AssertRenderedHeight(GameObject jet, Drawable drawable, float expected)
    {
        var world = drawable.BuildRenderMatrix(jet.ModelTransform.Matrix * jet.Transform.Matrix);
        var rendered = Vector3.Transform(Vector3.Zero, world).Z;
        Assert.Equal(expected, rendered, 3);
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
