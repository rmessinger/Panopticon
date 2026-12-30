using System;
using System.Collections.Generic;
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
        Assert.Equal(Matrix4x4.Identity, drawable.InstanceMatrix);
    }

    [GameFact(SageGame.CncGenerals)]
    public void ZeroMinimumHeight_UsesIdentity()
    {
        var (jet, drawable, _) = CreateJet(0, 0);
        jet.AIUpdate!.Update();
        Assert.Equal(Matrix4x4.Identity, drawable.InstanceMatrix);
    }

    [GameFact(SageGame.CncGenerals)]
    public void ImportedCruisingHeight_DoesNotLift()
    {
        var (jet, drawable, _) = CreateJet(0, 0);
        ((JetAIUpdate)jet.AIUpdate!).ModuleData.ImportedMinHeight = 48;
        jet.AIUpdate.Update();
        Assert.Equal(Matrix4x4.Identity, drawable.InstanceMatrix);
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
            var world = drawable.InstanceMatrix * jet.ModelTransform.Matrix * jet.Transform.Matrix;
            var currentTerrain = _game.GameEngine.Terrain.HeightMap.GetHeight(jet.Translation.X, jet.Translation.Y);
            heights.Add(Vector3.Transform(Vector3.Zero, world).Z - currentTerrain);
            logicHeights.Add(jet.Translation.Z - currentTerrain);
        }

        Assert.All(heights, height => Assert.InRange(MathF.Abs(height - 1.524f), 0, 0.05f));
        _output.WriteLine($"Rendered Z above terrain: {string.Join(", ", heights)}");
        _output.WriteLine($"Logic Z above terrain: {string.Join(", ", logicHeights)}");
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
        var world = drawable.InstanceMatrix * jet.ModelTransform.Matrix * jet.Transform.Matrix;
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
