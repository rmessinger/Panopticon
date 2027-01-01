using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Client;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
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
    private readonly Dictionary<string, ImportedModel> _sourceModels = new(StringComparer.OrdinalIgnoreCase);

    public JetAIUpdateGroundClearanceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void GroundedJet_RendersAtModelContact()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f);
        jet.AIUpdate!.Update();
        AssertContact(jet, drawable);
    }

    [GameFact(SageGame.CncGenerals)]
    public void PartlyClimbedJet_RendersAtModelContact()
    {
        var (jet, drawable, terrain) = CreateJet(0.75f, 1.524f);
        jet.AIUpdate!.Update();
        var world = BuildPosedRenderMatrix(drawable, jet.ModelTransform.Matrix * jet.Transform.Matrix);
        Assert.True(GetMinimumSourceClearance(drawable, world).AirframeMinimum >= 0.098f);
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
    public void Comanche_PreservesMinHeightRenderLift()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f, jetName: "AmericaVehicleComanche");
        jet.AIUpdate!.Update();
        var world = drawable.BuildRenderMatrix(jet.ModelTransform.Matrix * jet.Transform.Matrix);
        Assert.Equal(terrain + 1.524f, world.M43, 3);
    }

    [GameFact(SageGame.CncGenerals)]
    public void MapPlacedJetWithoutBase_RendersAtModelContact()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f);
        Assert.Null(((JetAIUpdate)jet.AIUpdate!).Base);
        jet.AIUpdate!.Update();
        AssertContact(jet, drawable);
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
    public void DefinitionScaleDoesNotScaleWorldContact()
    {
        var (jet, drawable, terrain) = CreateJet(0, 1.524f, 2);
        jet.UpdateTransform(jet.Translation, jet.Rotation, 2);
        jet.AIUpdate!.Update();
        AssertContact(jet, drawable);
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0)]
    public void ParkedJets_RestOnVisibleModelGeometry(
        string jetName,
        string airfieldName,
        int playerIndex)
    {
        var (jet, drawable, _) = CreateJet(
            0,
            1.524f,
            withBase: true,
            jetName: jetName,
            airfieldName: airfieldName,
            playerIndex: playerIndex);
        var world = jet.ModelTransform.Matrix * jet.Transform.Matrix;
        var before = GetMinimumVisibleVertex(drawable, world);

        _game!.Update([]);
        world = jet.ModelTransform.Matrix * jet.Transform.Matrix;
        var spawn = GetMinimumVisibleVertex(drawable, BuildPosedRenderMatrix(drawable, world));
        for (var tick = 0; tick < 120; tick++)
        {
            _game.Update([]);
        }

        world = jet.ModelTransform.Matrix * jet.Transform.Matrix;
        var settled = GetMinimumVisibleVertex(drawable, BuildPosedRenderMatrix(drawable, world));
        Assert.InRange(spawn.Clearance, 0.098f, 0.105f);
        Assert.InRange(settled.Clearance, 0.098f, 0.105f);
        Assert.True(
            IsAirframeOrGear(settled.SubObject),
            $"{jetName} lowest visible part was {settled.SubObject}, not airframe/gear");
        _output.WriteLine(
            $"{jetName}: lowest contact mesh={settled.SubObject} vertex={settled.Vertex}; clearance before={before.Clearance:F4} m, after spawn={spawn.Clearance:F4} m, settled={settled.Clearance:F4} m");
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

        var minimumClearance = GetMinimumSourceClearance(drawable, BuildPosedRenderMatrix(
            drawable,
            jet.ModelTransform.Matrix * jet.Transform.Matrix)).AirframeMinimum;
        Assert.InRange(minimumClearance, 0.098f, 0.105f);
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
    [InlineData(100, 30, true)]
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

    [GameTheory(SageGame.CncGenerals)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1)]
    [InlineData("AmericaJetAurora", "AmericaAirfield", 0)]
    [InlineData("AmericaJetStealthFighter", "AmericaAirfield", 0)]
    public void TakeoffPose_KeepsEveryRealAirframeVertexClear(
        string jetName,
        string airfieldName,
        int playerIndex)
    {
        const int maximumTicks = 1500;
        const float requiredClearance = 0.098f;
        var (jet, drawable, _) = CreateJet(
            0,
            1.524f,
            withBase: true,
            jetName: jetName,
            airfieldName: airfieldName,
            playerIndex: playerIndex);
        var update = (JetAIUpdate)jet.AIUpdate!;
        update.SetTargetPoint(jet.Translation + new Vector3(200, 60, 0));

        var minimumBefore = float.PositiveInfinity;
        var minimumBeforeTick = -1;
        var minimumAfter = float.PositiveInfinity;
        var minimumAfterTick = -1;
        var minimumFlame = float.PositiveInfinity;
        var maximumUnconstrainedPitch = float.NegativeInfinity;
        var maximumRenderedPitch = float.NegativeInfinity;
        var firstFifteenLiftOff = new List<(int Tick, float Pitch, float OriginHeight)>();
        var hasLiftedOff = false;
        var unconstrainedPitchReached = false;
        var highAltitudeTicks = 0;
        var previousRenderedPitch = float.NegativeInfinity;
        var previousLogicHeight = float.NaN;
        var previousOriginHeight = float.NaN;
        var previousRenderMatrix = Matrix4x4.Identity;
        var maximumRenderExcess = 0f;
        var maximumRenderExcessTick = -1;
        var maximumRenderExcessState = update.CurrentJetAIState;
        var maximumRenderExcessDetails = string.Empty;
        var maximumContactClearanceError = 0f;
        var visibleSetChanges = new List<string>();
        var hasPreviousRaisedContact = false;
        var previousRaisedOriginZ = 0f;
        var previousRaisedSubObject = string.Empty;
        var previousRaisedVertex = -1;
        var previousRaisedVisibleSet = string.Empty;
        var maximumContactPitch = float.NegativeInfinity;
        var finalState = update.CurrentJetAIState;

        for (var tick = 0; tick < maximumTicks; tick++)
        {
            _game!.Update([]);
            var world = jet.ModelTransform.Matrix * jet.Transform.Matrix;
            var unconstrainedMatrix = BuildUnconstrainedRenderMatrix(drawable, world);
            var posedMatrix = BuildPosedRenderMatrix(drawable, world);
            var renderMatrix = drawable.BuildRenderMatrix(world);
            var renderedPitch = GetNoseUpPitch(posedMatrix);
            var unconstrainedPitch = drawable.LastJetUnconstrainedPitch;
            var (clearanceBefore, flameClearance) = GetMinimumSourceClearance(drawable, unconstrainedMatrix);
            var (clearanceAfter, _) = GetMinimumSourceClearance(drawable, posedMatrix);
            var terrain = _game.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
            var logicHeight = jet.Translation.Z - terrain;
            var originTerrain = _game.GameEngine.Terrain.HeightMap.GetHeight(renderMatrix.M41, renderMatrix.M42);
            var originHeight = renderMatrix.M43 - originTerrain;

            if (originHeight > logicHeight + 0.0005f)
            {
                var contact = GetMinimumVisibleVertex(drawable, renderMatrix);
                Assert.InRange(contact.Clearance, 0.098f, 0.105f);
                maximumContactClearanceError = MathF.Max(
                    maximumContactClearanceError,
                    MathF.Abs(contact.Clearance - 0.1f));
                if (hasPreviousRaisedContact)
                {
                    var contactMeshChanged = !string.Equals(
                        previousRaisedSubObject,
                        contact.SubObject,
                        StringComparison.Ordinal);
                    var visibleSetChanged = !string.Equals(previousRaisedVisibleSet, contact.VisibleSet, StringComparison.Ordinal);
                    var renderStep = renderMatrix.M43 - previousRaisedOriginZ;
                    if (contactMeshChanged || visibleSetChanged)
                    {
                        visibleSetChanges.Add(
                            $"tick {tick} {update.CurrentJetAIState}: render step {renderStep:F4} m; {previousRaisedSubObject}/{previousRaisedVertex} -> {contact.SubObject}/{contact.Vertex}; visible set changed={visibleSetChanged}");
                        Assert.True(
                            MathF.Abs(renderStep) <= 0.02f,
                            $"{jetName} contact geometry changed at tick {tick} ({update.CurrentJetAIState}) with render step {renderStep:F4} m");
                    }
                }

                hasPreviousRaisedContact = true;
                previousRaisedOriginZ = renderMatrix.M43;
                previousRaisedSubObject = contact.SubObject;
                previousRaisedVertex = contact.Vertex;
                previousRaisedVisibleSet = contact.VisibleSet;
            }
            else
            {
                hasPreviousRaisedContact = false;
            }

            if (clearanceBefore < minimumBefore)
            {
                minimumBefore = clearanceBefore;
                minimumBeforeTick = tick;
            }

            if (clearanceAfter < minimumAfter)
            {
                minimumAfter = clearanceAfter;
                minimumAfterTick = tick;
            }

            minimumFlame = MathF.Min(minimumFlame, flameClearance);
            maximumUnconstrainedPitch = MathF.Max(maximumUnconstrainedPitch, unconstrainedPitch);
            maximumRenderedPitch = MathF.Max(maximumRenderedPitch, renderedPitch);

            Assert.True(
                clearanceAfter >= requiredClearance,
                $"{jetName} airframe clearance {clearanceAfter:F4} m at tick {tick}, state {update.CurrentJetAIState}");
            Assert.Equal(unconstrainedMatrix.M41, posedMatrix.M41);
            Assert.Equal(unconstrainedMatrix.M42, posedMatrix.M42);
            Assert.Equal(unconstrainedMatrix.M43, posedMatrix.M43);
            Assert.True(
                renderedPitch <= unconstrainedPitch + 0.001f,
                $"{jetName} rendered pitch {renderedPitch:F3} exceeded unconstrained {unconstrainedPitch:F3} at tick {tick}");
            if (tick > 0)
            {
                var logicDelta = logicHeight - previousLogicHeight;
                var originDelta = originHeight - previousOriginHeight;
                var excess = MathF.Max(0, MathF.Abs(originDelta) - MathF.Abs(logicDelta));
                if (excess > maximumRenderExcess)
                {
                    maximumRenderExcess = excess;
                    maximumRenderExcessTick = tick;
                    maximumRenderExcessState = update.CurrentJetAIState;
                    maximumRenderExcessDetails = $"{originDelta:F3}/{logicDelta:F3}";
                    if (excess > 0.05f)
                    {
                        var beforeContact = GetMinimumVisibleVertex(drawable, previousRenderMatrix);
                        var afterContact = GetMinimumVisibleVertex(drawable, renderMatrix);
                        maximumRenderExcessDetails +=
                            $"; h={logicHeight:F3}, origin terrain={originTerrain:F3}, contact terrain before={_game.GameEngine.Terrain.HeightMap.GetHeight(beforeContact.Point.X, beforeContact.Point.Y):F3}, after={_game.GameEngine.Terrain.HeightMap.GetHeight(afterContact.Point.X, afterContact.Point.Y):F3}, mesh before={beforeContact.SubObject}, after={afterContact.SubObject}";
                    }
                }
            }

            if (logicHeight > 10)
            {
                Assert.InRange(MathF.Abs(originHeight - logicHeight), 0, 0.02f);
            }

            if (logicHeight > 10)
            {
                highAltitudeTicks++;
                Assert.InRange(MathF.Abs(renderedPitch - unconstrainedPitch), 0, 0.001f);
            }

            if (logicHeight > 0.1f)
            {
                hasLiftedOff = true;
            }

            if (clearanceAfter <= 0.105f)
            {
                maximumContactPitch = MathF.Max(maximumContactPitch, renderedPitch);
            }

            if (logicHeight > 0 && firstFifteenLiftOff.Count < 15)
            {
                firstFifteenLiftOff.Add((tick, renderedPitch, renderMatrix.M43));
            }

            if (hasLiftedOff && !unconstrainedPitchReached)
            {
                Assert.True(renderedPitch > 0, $"{jetName} rendered pitch was not positive after lift-off at tick {tick}");
                Assert.True(
                    renderedPitch >= previousRenderedPitch - 0.001f,
                    $"{jetName} rendered pitch decreased at tick {tick}: {previousRenderedPitch:F3} to {renderedPitch:F3}");
                previousRenderedPitch = renderedPitch;
                unconstrainedPitchReached = MathF.Abs(renderedPitch - unconstrainedPitch) <= 0.001f;
            }

            previousLogicHeight = logicHeight;
            previousOriginHeight = originHeight;
            previousRenderMatrix = renderMatrix;
            finalState = update.CurrentJetAIState;
        }

        Assert.True(hasLiftedOff, $"{jetName} did not lift off in {maximumTicks} ticks");
        Assert.True(unconstrainedPitchReached, $"{jetName} never resumed its unconstrained pitch in {maximumTicks} ticks");
        Assert.True(highAltitudeTicks > 0, $"{jetName} never exceeded 10 m in {maximumTicks} ticks");
        Assert.Equal(15, firstFifteenLiftOff.Count);
        _output.WriteLine(
            $"{jetName}: ticks={maximumTicks}, end={finalState}; min clearance before={minimumBefore:F4} m at tick {minimumBeforeTick}, after={minimumAfter:F4} m at tick {minimumAfterTick}; max nose-up contact pitch={maximumContactPitch * (180 / MathF.PI):F3}°; max nose-up unconstrained={maximumUnconstrainedPitch * (180 / MathF.PI):F3}°, rendered={maximumRenderedPitch * (180 / MathF.PI):F3}°; max raw render excess={maximumRenderExcess:F4} m at tick {maximumRenderExcessTick} ({maximumRenderExcessState}), delta render/logic={maximumRenderExcessDetails}; max contact clearance error={maximumContactClearanceError:F4} m; contact geometry changes={string.Join("; ", visibleSetChanges)}; first 15 lift-off tick:pitch°/originZ m={string.Join("; ", firstFifteenLiftOff.Select(value => $"{value.Tick}:{value.Pitch * (180 / MathF.PI):F3}/{value.OriginHeight:F3}"))}; BURNERFX flame min clearance={minimumFlame:F4} m");
    }

    [GameFact(SageGame.CncGenerals)]
    public void ParkedRestPose_HasNoPitchOrOriginChange()
    {
        var (jet, drawable, _) = CreateJet(0, 1.524f, withBase: true);
        for (var tick = 0; tick < 120; tick++)
        {
            _game!.Update([]);
        }

        var world = jet.ModelTransform.Matrix * jet.Transform.Matrix;
        var unconstrained = BuildUnconstrainedRenderMatrix(drawable, world);
        var posed = BuildPosedRenderMatrix(drawable, world);
        Assert.Equal(0, GetNoseUpPitch(posed), 3);
        Assert.Equal(unconstrained.M41, posed.M41);
        Assert.Equal(unconstrained.M42, posed.M42);
        Assert.Equal(unconstrained.M43, posed.M43);
    }

    [GameFact(SageGame.CncGenerals)]
    public void DeadAndImportedHeightJets_KeepUnconstrainedPose()
    {
        var (importedJet, importedDrawable, _) = CreateJet(0, 48, withBase: true);
        var importedUpdate = (JetAIUpdate)importedJet.AIUpdate!;
        importedUpdate.ModuleData.ImportedMinHeight = 48;
        var importedWorld = importedJet.ModelTransform.Matrix * importedJet.Transform.Matrix;
        var importedUnconstrained = BuildUnconstrainedRenderMatrix(importedDrawable, importedWorld);
        var importedPose = BuildPosedRenderMatrix(importedDrawable, importedWorld);
        Assert.Equal(importedUnconstrained, importedPose);

        var (deadJet, deadDrawable, _) = CreateJet(0, 1.524f, withBase: true);
        deadJet.IsEffectivelyDead = true;
        var deadWorld = deadJet.ModelTransform.Matrix * deadJet.Transform.Matrix;
        var deadUnconstrained = BuildUnconstrainedRenderMatrix(deadDrawable, deadWorld);
        var deadPose = BuildPosedRenderMatrix(deadDrawable, deadWorld);
        Assert.Equal(deadUnconstrained, deadPose);
    }

    private (float AirframeMinimum, float FlameMinimum) GetMinimumSourceClearance(
        Drawable drawable,
        in Matrix4x4 pose)
    {
        var airframeMinimum = float.PositiveInfinity;
        var flameMinimum = float.PositiveInfinity;
        foreach (var drawModule in drawable.DrawModules)
        {
            if (!drawModule.IsVisible
                || drawModule is not W3dModelDraw modelDraw
                || modelDraw.ActiveModelInstanceOrNull is not { } instance)
            {
                continue;
            }

            if (!_sourceModels.TryGetValue(instance.Model.Name, out var sourceModel))
            {
                sourceModel = new W3dModelImporter(PathResolvers.W3d).ImportModel(
                    instance.Model.Name,
                    new AssetImportContext(
                        _game!.AssetStore.LoadContext.FileSystem,
                        _game.AssetStore.LoadContext.Language))
                    ?? throw new InvalidOperationException($"Could not independently import {instance.Model.Name}");
                _sourceModels.Add(instance.Model.Name, sourceModel);
            }

            Assert.Equal(instance.Model.SubObjects.Length, sourceModel.SubObjects.Count);
            for (var index = 0; index < instance.Model.SubObjects.Length; index++)
            {
                var subObject = instance.Model.SubObjects[index];
                if (instance.MeshInstances[index] == null
                    || !instance.PropertyState.IsSubObjectVisible(index)
                    || !instance.BoneFrameVisibilities[subObject.Bone.Index]
                    || sourceModel.SubObjects[index].RenderObject is not ImportedMesh sourceMesh
                    || sourceMesh.Hidden)
                {
                    continue;
                }

                var isFlame = subObject.Name.StartsWith("BURNERFX", StringComparison.OrdinalIgnoreCase);
                Assert.False(sourceMesh.IsSkinned, $"{instance.Model.Name}/{subObject.Name} is not a rigid mesh");
                var meshToWorld = instance.RelativeBoneTransforms[subObject.Bone.Index] * pose;
                foreach (var vertex in sourceMesh.Vertices)
                {
                    var point = Vector3.Transform(vertex.Position, meshToWorld);
                    var clearance = point.Z - _game!.GameEngine.Terrain.HeightMap.GetHeight(point.X, point.Y);
                    if (isFlame)
                    {
                        flameMinimum = MathF.Min(flameMinimum, clearance);
                    }
                    else
                    {
                        airframeMinimum = MathF.Min(airframeMinimum, clearance);
                    }
                }
            }
        }

        Assert.True(float.IsFinite(airframeMinimum), "No visible rigid airframe vertices were measured");
        Assert.True(float.IsFinite(flameMinimum), "No visible BURNERFX flame vertices were measured");
        return (airframeMinimum, flameMinimum);
    }

    private (float Clearance, string Model, string SubObject, int Vertex, Vector3 Point, string VisibleSet) GetMinimumVisibleVertex(
        Drawable drawable,
        in Matrix4x4 pose)
    {
        var minimum = float.PositiveInfinity;
        var minimumModel = string.Empty;
        var minimumName = string.Empty;
        var minimumVertex = -1;
        var minimumPoint = Vector3.Zero;
        var visibleSubObjects = new List<string>();
        var hiddenDrawModules = (List<string>)typeof(Drawable)
            .GetField("_hiddenDrawModules", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(drawable)!;
        var hiddenSubObjects = drawable.HiddenSubObjects;
        var shownSubObjects = drawable.ShownSubObjects;
        var isSubObjectHidden = typeof(Drawable).GetMethod(
            "IsSubObjectHidden",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var drawModule in drawable.DrawModules)
        {
            if (hiddenDrawModules.Contains(drawModule.Tag)
                || !drawModule.IsVisible
                || drawModule is not W3dModelDraw modelDraw
                || modelDraw.ActiveModelInstanceOrNull is not { } instance)
            {
                continue;
            }

            if (!_sourceModels.TryGetValue(instance.Model.Name, out var sourceModel))
            {
                sourceModel = new W3dModelImporter(PathResolvers.W3d).ImportModel(
                    instance.Model.Name,
                    new AssetImportContext(
                        _game!.AssetStore.LoadContext.FileSystem,
                        _game.AssetStore.LoadContext.Language))
                    ?? throw new InvalidOperationException($"Could not independently import {instance.Model.Name}");
                _sourceModels.Add(instance.Model.Name, sourceModel);
            }

            for (var index = 0; index < instance.Model.SubObjects.Length; index++)
            {
                var subObject = instance.Model.SubObjects[index];
                if (instance.MeshInstances[index] == null
                    || !instance.PropertyState.IsSubObjectVisible(index)
                    || !instance.BoneFrameVisibilities[subObject.Bone.Index]
                    || subObject.Name.StartsWith("BURNERFX", StringComparison.OrdinalIgnoreCase)
                    || (bool)isSubObjectHidden.Invoke(null, [hiddenSubObjects, subObject, false])!
                    || (bool)isSubObjectHidden.Invoke(null, [shownSubObjects, subObject, true])!
                    || sourceModel.SubObjects[index].RenderObject is not ImportedMesh sourceMesh
                    || sourceMesh.Hidden)
                {
                    continue;
                }

                Assert.False(sourceMesh.IsSkinned, $"{instance.Model.Name}/{subObject.Name} is not rigid");
                visibleSubObjects.Add($"{instance.Model.Name}/{subObject.Name}:{sourceMesh.Vertices.Count}");
                var meshToWorld = instance.RelativeBoneTransforms[subObject.Bone.Index] * pose;
                for (var vertexIndex = 0; vertexIndex < sourceMesh.Vertices.Count; vertexIndex++)
                {
                    var point = Vector3.Transform(sourceMesh.Vertices[vertexIndex].Position, meshToWorld);
                    var clearance = point.Z - _game!.GameEngine.Terrain.HeightMap.GetHeight(point.X, point.Y);
                    if (clearance < minimum)
                    {
                        minimum = clearance;
                        minimumModel = instance.Model.Name;
                        minimumName = subObject.Name;
                        minimumVertex = vertexIndex;
                        minimumPoint = point;
                    }
                }
            }
        }

        Assert.True(float.IsFinite(minimum), "No visible rigid model vertices were measured");
        visibleSubObjects.Sort(StringComparer.Ordinal);
        return (minimum, minimumModel, minimumName, minimumVertex, minimumPoint, string.Join("|", visibleSubObjects));
    }

    private static bool IsAirframeOrGear(string subObject)
    {
        return !subObject.Contains("weapon", StringComparison.OrdinalIgnoreCase)
            && !subObject.Contains("shadow", StringComparison.OrdinalIgnoreCase)
            && !subObject.Contains("effect", StringComparison.OrdinalIgnoreCase)
            && !subObject.Contains("burner", StringComparison.OrdinalIgnoreCase);
    }

    private static Matrix4x4 BuildUnconstrainedRenderMatrix(Drawable drawable, in Matrix4x4 worldMatrix)
    {
        var matrix = drawable.BuildRenderMatrix(worldMatrix);
        var calculate = typeof(Drawable).GetMethod("CalculatePhysicsTransform", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object?[] arguments = [null];
        var locomotorInfoField = typeof(Drawable).GetField("_locomotorInfo", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var locomotorInfo = locomotorInfoField.GetValue(drawable);
        var locomotorInfoSnapshot = locomotorInfo?.GetType()
            .GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(locomotorInfo, null);
        try
        {
            if (!(bool)calculate.Invoke(drawable, arguments)!)
            {
                return matrix;
            }

            var info = arguments[0]!;
            var type = info.GetType();
            var yaw = (float)type.GetField("TotalYaw")!.GetValue(info)!;
            var roll = (float)type.GetField("TotalRoll")!.GetValue(info)!;
            var pitch = (float)type.GetField("TotalPitch")!.GetValue(info)!;
            var z = (float)type.GetField("TotalZ")!.GetValue(info)!;
            return Matrix4x4.CreateRotationZ(yaw)
                * Matrix4x4.CreateRotationX(-roll)
                * Matrix4x4.CreateRotationY(pitch)
                * Matrix4x4.CreateTranslation(0, 0, z)
                * matrix;
        }
        finally
        {
            locomotorInfoField.SetValue(drawable, locomotorInfoSnapshot);
        }
    }

    private static float GetNoseUpPitch(in Matrix4x4 matrix)
    {
        var nose = Vector3.TransformNormal(Vector3.UnitX, matrix);
        return MathF.Asin(Math.Clamp(nose.Z, -1, 1));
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

    private void AssertContact(GameObject jet, Drawable drawable)
    {
        var world = BuildPosedRenderMatrix(drawable, jet.ModelTransform.Matrix * jet.Transform.Matrix);
        var clearance = GetMinimumSourceClearance(drawable, world).AirframeMinimum;
        Assert.InRange(clearance, 0.098f, 0.105f);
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
