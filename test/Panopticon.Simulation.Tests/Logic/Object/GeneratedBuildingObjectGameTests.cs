using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Sav;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.Orders;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Logic.Object;

// WP1098: generated buildings carry one civilian structure object each. Objects are selectable and
// force-attackable, take hits with impact positions, never die, and stay out of auto-acquisition.

[Collection("SerialGameTests")]
public sealed class GeneratedBuildingObjectGameTests : IDisposable
{
    // Turreted units lose their weapon target while moving (TurretAIUpdate), so the attacker is an infantry unit.
    // Runtime lengths are meters (H2b). The ranger's rifle range is about 30.5 m (100 ft) and the building's
    // near edge is 30 m from its center, so this standoff keeps the attacker in range.
    private const float AttackerStandoff = 40f;

    private static readonly Vector3 FirstCenter = new(1200f, 1200f, 0f);
    private static readonly Vector3 SecondCenter = new(1800f, 1000f, 0f);

    private readonly ITestOutputHelper _output;
    private Game? _game;

    public GeneratedBuildingObjectGameTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void Materialize_CreatesOneObjectPerBuilding_WithStableIdentities()
    {
        using var game = _game = CreateGame();
        var layer = TwoBuildingLayer();

        GeneratedBuildingObjects.Materialize(game, layer);

        var bodies = BuildingBodies(game);
        Assert.Equal(layer.Buildings.Count, bodies.Count);
        Assert.Empty(BuildingObjects(game).Intersect(game.GameLogic.ObjectsForLogicTick));
        AssertLogicTickListMatchesCreationOrder(game);
        Assert.Equal(
            layer.Buildings.Select(GeneratedBuildingObjects.IdentityOf).OrderBy(s => s, StringComparer.Ordinal),
            bodies.Select(b => b.SourceId).OrderBy(s => s, StringComparer.Ordinal));
    }

    [GameFact(SageGame.CncGenerals)]
    public void Objects_AreCivilianStructuresWithoutHealthOrPassabilityEffect()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, TwoBuildingLayer());

        var civilian = game.PlayerManager.GetCivilianPlayer();
        var objects = BuildingObjects(game);
        Assert.Equal(2, objects.Count);

        foreach (var gameObject in objects)
        {
            Assert.Same(civilian, gameObject.Owner);
            Assert.True(gameObject.IsKindOf(ObjectKinds.Structure));
            Assert.True(gameObject.IsSelectable);
            Assert.False(gameObject.IsEffectivelyDead);
            Assert.Equal(0f, gameObject.BodyModule.MaxHealth);
            Assert.Equal(0f, gameObject.BodyModule.Health);
            Assert.False(gameObject.IsKindOf(ObjectKinds.HasHealthBar));
            Assert.Null(gameObject.Client);
            Assert.Empty(gameObject.BehaviorModules.OfType<UpdateModule>());
            Assert.False(gameObject.AffectsAreaPassability);
            Assert.Equal(GeometryType.Box, gameObject.Geometry.Shapes[0].Type);
        }

        foreach (var player in game.PlayerManager.Players)
        {
            Assert.DoesNotContain(civilian, player.Enemies);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void Building_IsSelectableAtItsCollider()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, TwoBuildingLayer());
        var building = BuildingObjects(game).Single(o => o.Translation.X < 1500f);

        var ray = new Ray(new Vector3(FirstCenter.X, FirstCenter.Y, 500f), -Vector3.UnitZ);
        Assert.Contains(building.Colliders, collider => collider.Intersects(in ray, out _));
    }

    [GameFact(SageGame.CncGenerals)]
    public void IdleEnemyUnit_DoesNotAutoAcquireBuilding()
    {
        // Acquisition scans Owner.Enemies; civilian is not in any player's list (asserted in
        // Objects_AreCivilianStructuresWithoutHealthOrPassabilityEffect). Without a positive
        // acquisition control in this harness, this test checks the idle outcome only.
        using var game = _game = CreateGame();
        var scene = game.Scene3D;
        GeneratedBuildingObjects.Materialize(game, TwoBuildingLayer());

        var chinaTank = Spawn("ChinaTankBattleMaster", FirstCenter + new Vector3(150f, 0f, 0f), scene.Players[1]);
        Step(300);

        Assert.Null(chinaTank.CurrentWeapon!.CurrentTarget);
        Assert.Empty(BuildingBodies(game).SelectMany(b => b.Hits));
    }

    [GameFact(SageGame.CncGenerals)]
    public void ForceAttack_RecordsHitWithImpactPosition_AndBuildingSurvives()
    {
        using var game = _game = CreateGame();
        var scene = game.Scene3D;
        GeneratedBuildingObjects.Materialize(game, TwoBuildingLayer());
        var building = BuildingObjects(game).Single(o => o.Translation.X < 1500f);

        var usa = scene.Players[0];
        var tank = Spawn("AmericaInfantryRanger", FirstCenter + new Vector3(AttackerStandoff, 0f, 0f), usa);
        Step(30);

        usa.SelectUnits(new[] { tank });
        var order = new Order(scene.GetPlayerIndex(usa), OrderType.ForceAttackObject);
        order.AddObjectIdArgument(building.Id);
        new OrderProcessor(game).Process([order]);
        Step(600);

        var body = (GeneratedBuildingBody)building.BodyModule;
        Assert.NotEmpty(body.Hits);
        Assert.All(body.Hits, hit => Assert.NotNull(hit.ImpactPosition));
        Assert.All(body.Hits, hit => Assert.True(
            Vector3.Distance(hit.ImpactPosition!.Value, building.Translation) < 400f,
            $"impact {hit.ImpactPosition} is not near the building"));
        Assert.False(building.IsEffectivelyDead);
        Assert.False(building.IsDestroyed);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Checkpoint_RestoresBuildingObjectsWithIdentityAndHits_WithoutDuplicates()
    {
        using var game = _game = CreateGame();
        var scene = game.Scene3D;
        GeneratedBuildingObjects.Materialize(game, TwoBuildingLayer());
        var building = BuildingObjects(game).Single(o => o.Translation.X < 1500f);

        var usa = scene.Players[0];
        var tank = Spawn("AmericaInfantryRanger", FirstCenter + new Vector3(AttackerStandoff, 0f, 0f), usa);
        Step(30);
        usa.SelectUnits(new[] { tank });
        var order = new Order(scene.GetPlayerIndex(usa), OrderType.ForceAttackObject);
        order.AddObjectIdArgument(building.Id);
        new OrderProcessor(game).Process([order]);
        Step(600);

        var before = BuildingBodies(game).Select(b => (b.SourceId, b.Hits.Count, b.Hits.Select(h => h.ImpactPosition).ToArray())).OrderBy(x => x.SourceId, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, before.Length);
        Assert.True(before.Single(x => x.SourceId.EndsWith("/F1", StringComparison.Ordinal)).Item2 > 0);

        byte[] checkpoint;
        using (var stream = new MemoryStream())
        {
            using (var writer = new StateWriter(stream, game))
            {
                SaveFile.Persist(writer, SaveFile.IsLogicChunk);
            }

            checkpoint = stream.ToArray();
        }

        using (var stream = new MemoryStream(checkpoint, writable: false))
        {
            SaveFile.LoadFromStream(stream, game);
        }

        var after = BuildingBodies(game).Select(b => (b.SourceId, b.Hits.Count, b.Hits.Select(h => h.ImpactPosition).ToArray())).OrderBy(x => x.SourceId, StringComparer.Ordinal).ToArray();
        _output.WriteLine($"checkpoint bytes: {checkpoint.Length}");
        Assert.Equal(before.Length, after.Length);
        Assert.Empty(BuildingObjects(game).Intersect(game.GameLogic.ObjectsForLogicTick));
        AssertLogicTickListMatchesCreationOrder(game);
        for (var i = 0; i < before.Length; i++)
        {
            Assert.Equal(before[i].SourceId, after[i].SourceId);
            Assert.Equal(before[i].Item2, after[i].Item2);
            Assert.Equal(before[i].Item3, after[i].Item3);
        }

        // Restored shapes must rebuild colliders, so selection still works after restore.
        var restored = BuildingObjects(game).Single(o => o.Translation.X < 1500f);
        Assert.Equal(GeometryType.Box, restored.Geometry.Shapes[0].Type);
        Assert.Contains(restored.Colliders, c => c.Intersects(new Ray(new Vector3(FirstCenter.X, FirstCenter.Y, 500f), -Vector3.UnitZ), out _));
    }

    [GameFact(SageGame.CncGenerals)]
    public void SameSeed_WithBuildingObjects_ProducesIdenticalObjectStateAndStream()
    {
        var first = RunBuildingScenario();
        var second = RunBuildingScenario();

        Assert.Equal(first, second);
    }

    private string RunBuildingScenario()
    {
        using var game = _game = CreateGame();
        var scene = game.Scene3D;
        GeneratedBuildingObjects.Materialize(game, TwoBuildingLayer());
        var building = BuildingObjects(game).Single(o => o.Translation.X < 1500f);

        var usa = scene.Players[0];
        var attacker = Spawn("AmericaInfantryRanger", FirstCenter + new Vector3(AttackerStandoff, 0f, 0f), usa);
        Step(30);
        usa.SelectUnits(new[] { attacker });
        var order = new Order(scene.GetPlayerIndex(usa), OrderType.ForceAttackObject);
        order.AddObjectIdArgument(building.Id);
        new OrderProcessor(game).Process([order]);
        Step(600);

        var lines = BuildingBodies(game)
            .OrderBy(b => b.SourceId, StringComparer.Ordinal)
            .Select(b => $"{b.SourceId}|{b.Hits.Count}|{string.Join(";", b.Hits.Select(h => $"{h.ImpactPosition}:{h.Amount}"))}")
            .ToList();
        lines.Add($"objects={scene.GameObjects.Objects.Count()} frame={game.GameLogic.CurrentFrame} draw={game.GameLogic.Random.Next(0, 1_000_000)}");
        lines.AddRange(BuildingObjects(game).OrderBy(o => o.Translation.X).Select(o => o.Translation.ToString()));
        return string.Join("\n", lines);
    }

    private BuildingLayerSet TwoBuildingLayer()
    {
        return new BuildingLayerSet(
            [
                Building("sedan-test", "F1", GroundAt(FirstCenter), halfLength: 30, halfWidth: 15),
                Building("sedan-test", "F2", GroundAt(SecondCenter), halfLength: 20, halfWidth: 20),
            ],
            Array.Empty<BuildingMeshChunk>());
    }

    // Arguments are runtime meters. The package stores footprints and vertical bounds in legacy game units,
    // so the fixture converts them back, as the package writer would.
    private static GeneratedBuilding Building(string sourceId, string featureId, Vector3 center, double halfLength, double halfWidth)
    {
        static double ToGameUnits(double meters) => meters / UnitConversionPolicy.GeneralsFeetToMeters;

        var positions = new List<VectorPosition>
        {
            new(ToGameUnits(center.X - halfLength), ToGameUnits(center.Y - halfWidth), null),
            new(ToGameUnits(center.X + halfLength), ToGameUnits(center.Y - halfWidth), null),
            new(ToGameUnits(center.X + halfLength), ToGameUnits(center.Y + halfWidth), null),
            new(ToGameUnits(center.X - halfLength), ToGameUnits(center.Y + halfWidth), null),
        };
        positions.Add(positions[0]);

        var footprint = new VectorPolygonGeometry(new VectorRing(positions), []);
        var part = new BuildingPart($"{featureId}#0", footprint, 0, 0);
        return new GeneratedBuilding(
            sourceId,
            featureId,
            new Dictionary<string, string>(),
            heightMeters: 9,
            heightSource: "SourceAttribute",
            heightGameUnits: 30,
            roofRule: "Flat",
            roofFallbackReason: null,
            materialVariant: 0,
            seatMethod: "Test",
            supportMinZ: ToGameUnits(center.Z),
            supportMaxZ: ToGameUnits(center.Z),
            sinkGameUnits: 1,
            baseZ: ToGameUnits(center.Z - 1),
            eaveZ: ToGameUnits(center.Z + 30),
            parts: [part]);
    }

    // The tick list must hold every non-idle object in object-id order, which is the order the
    // full object list used before idle objects were excluded.
    private static void AssertLogicTickListMatchesCreationOrder(Game game)
    {
        var expected = game.GameLogic.Objects
            .Where(o => !o.Definition.SkipIdleObjectLogicTicks)
            .Select(o => o.Id.Index)
            .ToArray();
        var actual = game.GameLogic.ObjectsForLogicTick.Select(o => o.Id.Index).ToArray();
        Assert.Equal(expected, actual);
    }

    private static List<GeneratedBuildingBody> BuildingBodies(Game game)
    {
        return BuildingObjects(game).Select(o => (GeneratedBuildingBody)o.BodyModule).ToList();
    }

    private static List<GameObject> BuildingObjects(Game game)
    {
        return game.Scene3D.GameObjects.Objects.Where(o => o.BodyModule is GeneratedBuildingBody).ToList();
    }

    private Game CreateGame()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);

        Platform.Start();
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);

        var playerSettings = new PlayerSetting[]
        {
            new(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
            new(2, "FactionGLA", new ColorRgb(0, 0, 255), 0, PlayerOwner.EasyAi, "GLA"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        foreach (var player in game.Scene3D.Players)
        {
            player.DisableAI();
        }

        game.EnableFixedLogicTimestep();
        return game;
    }

    private Vector3 GroundAt(Vector3 position)
    {
        return new Vector3(position.X, position.Y, _game!.GameEngine.Terrain.HeightMap.GetHeight(position.X, position.Y));
    }

    private GameObject Spawn(string definition, Vector3 position, Player owner)
    {
        var def = _game!.AssetStore.ObjectDefinitions.GetByName(definition)
            ?? throw new InvalidOperationException($"{definition} not found");
        var obj = _game.Scene3D.GameObjects.CreateObject(def, owner);
        obj.UpdateTransform(GroundAt(position), null);
        return obj;
    }

    private void Step(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            _game!.Update([]);
        }
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}
