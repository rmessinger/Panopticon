using System;
using System.Collections.Generic;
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
        var (jet, drawable, _) = CreateJet(0, 0);
        ((JetAIUpdate)jet.AIUpdate!).ModuleData.ImportedMinHeight = 48;
        jet.AIUpdate.Update();
        Assert.Equal(0, ((JetAIUpdate)jet.AIUpdate).GetRenderLift());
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
        var (jet, _, terrain) = CreateJet(0, 1.524f, withBase: true);
        jet.SetTranslation(jet.Translation with { Z = terrain });
        jet.AIUpdate!.Update();
        var updatedTerrain = _game!.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
        Assert.Equal(updatedTerrain + 1.524f, jet.Translation.Z, 3);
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
            var world = drawable.BuildRenderMatrix(jet.ModelTransform.Matrix * jet.Transform.Matrix);
            var currentTerrain = _game.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
            heights.Add(Vector3.Transform(Vector3.Zero, world).Z - currentTerrain);
            logicHeights.Add(jet.Translation.Z - currentTerrain);
        }

        Assert.All(heights, height => Assert.InRange(MathF.Abs(height - 1.524f), 0, 0.05f));
        _output.WriteLine($"Rendered Z above terrain: {string.Join(", ", heights)}");
        _output.WriteLine($"Logic Z above terrain: {string.Join(", ", logicHeights)}");
    }

    [GameFact(SageGame.CncGenerals)]
    public void RenderLift_RemainsBoundedThroughFullSortie()
    {
        var (jet, drawable, _) = CreateJet(0, 1.524f, withBase: true);
        var update = (JetAIUpdate)jet.AIUpdate!;
        update.SetTargetPoint(jet.Translation + new Vector3(100, 30, 0));
        var visitedStarting = false;
        var visitedReturning = false;
        var markedTargetReached = false;
        var records = new List<(JetAIUpdate.JetAIState State, float LogicHeight, float RenderHeight)>();
        var statesVisited = new HashSet<JetAIUpdate.JetAIState>();
        const int maximumTicks = 4000;

        for (var tick = 0; tick < maximumTicks; tick++)
        {
            _game!.Update([]);
            var state = update.CurrentJetAIState;
            statesVisited.Add(state);
            visitedStarting |= state == JetAIUpdate.JetAIState.Starting;
            visitedReturning |= state == JetAIUpdate.JetAIState.ReturningToBase;
            var terrain = _game.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
            var logicHeight = jet.Translation.Z - terrain;
            var world = drawable.BuildRenderMatrix(jet.ModelTransform.Matrix * jet.Transform.Matrix);
            var renderHeight = Vector3.Transform(Vector3.Zero, world).Z - terrain;
            if (tick > 0)
            {
                records.Add((state, logicHeight, renderHeight));
            }

            if (!markedTargetReached && state == JetAIUpdate.JetAIState.MovingTowardsTarget && logicHeight >= 20)
            {
                // The current flight behavior does not autonomously finish its target leg.
                update.CurrentJetAIState = JetAIUpdate.JetAIState.ReachedTargetPoint;
                markedTargetReached = true;
            }

            if (visitedStarting && visitedReturning && state == JetAIUpdate.JetAIState.Parked)
            {
                break;
            }
        }

        var maxHeight = records.Max(record => record.LogicHeight);
        var maxExtraLift = records.Max(record => record.RenderHeight - MathF.Max(record.LogicHeight, 1.524f));
        _output.WriteLine($"Ticks recorded: {records.Count}; states visited: {string.Join(", ", statesVisited)}");
        _output.WriteLine($"Max logic height: {maxHeight:F3} m; max extra lift: {maxExtraLift:F3} m");
        var failures = records.Select((record, tick) => (record, tick))
            .Where(item => item.record.RenderHeight < 1.524f - 0.05f
                || item.record.RenderHeight > MathF.Max(item.record.LogicHeight, 1.524f) + 0.1f)
            .ToArray();
        foreach (var failure in failures.Take(8))
        {
            _output.WriteLine($"Fail tick {failure.tick + 1}: {failure.record.State}, h={failure.record.LogicHeight:F3}, r={failure.record.RenderHeight:F3}");
        }

        Assert.Empty(failures);
        Assert.True(visitedStarting, "Sortie never visited Starting");
        Assert.True(visitedReturning, "Sortie never visited ReturningToBase");
        Assert.Equal(JetAIUpdate.JetAIState.Parked, update.CurrentJetAIState);
    }

    private (GameObject Jet, Drawable Drawable, float Terrain) CreateJet(float aboveTerrain, float minHeight, float scale = 1, bool withBase = false)
    {
        _game ??= CreateGame();
        var position = new Vector3(600 * Scale, 600 * Scale, 0);
        var terrain = _game.GameEngine.Terrain.HeightMap.GetHeight(position.X, position.Y);
        position.Z = terrain + aboveTerrain;
        var definition = _game.AssetStore.ObjectDefinitions.GetByName("AmericaJetAurora")!;
        definition.Scale = scale;
        var jet = _game.Scene3D.GameObjects.CreateObject(definition, _game.Scene3D.Players[2]);
        jet.UpdateTransform(position, null);
        var drawable = new Drawable(definition, _game.GameEngine, jet);
        jet.Client = drawable;
        var moduleData = ((JetAIUpdate)jet.AIUpdate!).ModuleData;
        typeof(JetAIUpdateModuleData).GetProperty(nameof(JetAIUpdateModuleData.MinHeight))!
            .SetValue(moduleData, minHeight);
        if (withBase)
        {
            var baseDefinition = _game.AssetStore.ObjectDefinitions.GetByName("AmericaAirfield")!;
            var airfield = _game.Scene3D.GameObjects.CreateObject(baseDefinition, _game.Scene3D.Players[2]);
            airfield.UpdateTransform(new Vector3(position.X, position.Y, terrain), null);
            var parking = airfield.FindBehavior<ParkingPlaceBehaviour>()!;
            parking.EnqueueObject();
            parking.ReportSpawn(jet.Id);
            var jetUpdate = (JetAIUpdate)jet.AIUpdate!;
            jetUpdate.SetLocomotor(LocomotorSetType.Taxiing);
            jetUpdate.Base = airfield;
            jetUpdate.CurrentJetAIState = JetAIUpdate.JetAIState.Parked;
            jet.SetTransformMatrix(parking.GetUnitCreateTransform(false, jet.Id).Matrix * airfield.TransformMatrix);
        }
        return (jet, drawable, terrain);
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
