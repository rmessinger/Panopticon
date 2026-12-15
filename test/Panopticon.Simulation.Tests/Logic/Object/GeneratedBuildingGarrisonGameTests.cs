using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Client;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Sav;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.Orders;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Simulation.GeneratedBuildings.Integrity;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Panopticon.Tests.Simulation.GeneratedBuildings.Integrity;
using Xunit;

namespace Panopticon.Tests.Logic.Object;

// Garrison of generated buildings: occupancy, ownership through GarrisonContain, ejection on destruction, save/load, and sleep.
[Collection("SerialGameTests")]
public sealed class GeneratedBuildingGarrisonGameTests : IDisposable
{
    private const string InfantryTemplate = "AmericaInfantryRanger";
    private const int StoreysPerBuilding = 2;
    private const int DestructionFrameBudget = 2000;

    private static readonly Vector3 Center = new(1200f, 1200f, 0f);

    private Game? _game;

    [GameFact(SageGame.CncGenerals)]
    public void Garrison_OccupantTakesBuildingOwner_AndBuildingRevertsWhenEmptied()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var usa = game.Scene3D.Players[0];
        var civilian = game.PlayerManager.GetCivilianPlayer();
        var unit = Spawn(InfantryTemplate, Center + new Vector3(0f, 0f, 0f), usa);

        Assert.Equal(civilian, building.Owner);
        Assert.True(garrison.CanAddUnit(unit));
        garrison.Add(unit, initial: true);
        Step(2);

        Assert.Equal(usa, building.Owner);
        Assert.Equal(unit.Id, garrison.ContainedObjectIds.Single());

        garrison.Evacuate();
        Step(3);

        Assert.Empty(garrison.ContainedObjectIds);
        Assert.Equal(civilian, building.Owner);
        Assert.False(unit.ContainerId.IsValid);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Garrison_EjectedOccupant_ExitsOutsideTheFootprint()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var unit = Spawn(InfantryTemplate, Center, game.Scene3D.Players[0]);
        garrison.Add(unit, initial: true);
        Step(1);

        garrison.Evacuate();
        Step(3);

        Assert.True(IsOutsideFootprint(building, unit.Translation), $"exit at {unit.Translation} is inside the footprint");
        Assert.True(Vector3.Distance(unit.Translation, Center) < 60f, "exit should stay near the building");
    }

    // Fire from inside: an occupant's weapon, positioned at the building centre, damages an enemy just outside the footprint.
    [GameFact(SageGame.CncGenerals)]
    public void Garrison_OccupantFiresAtEnemyInRangeFromInside()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var usa = game.Scene3D.Players[0];
        var unit = Spawn(InfantryTemplate, Center, usa);
        garrison.Add(unit, initial: true);
        // Rifle range is 30.48 m. The target sits 20 m from the centre, outside the 15 m half-width footprint.
        var enemy = Spawn("ChinaTankBattleMaster", Center + new Vector3(0f, 20f, 0f), game.Scene3D.Players[1]);
        Step(2);

        var weapon = unit.CurrentWeapon ?? throw new InvalidOperationException("Occupant has no weapon.");
        var before = enemy.BodyModule.Health;
        weapon.SetTarget(new WeaponTarget(game.GameLogic, enemy.Id));
        Step(300);

        Assert.True(enemy.BodyModule.Health < before, $"enemy health stayed at {enemy.BodyModule.Health}; occupant did not fire from inside");
        Assert.Equal(unit.Id, garrison.ContainedObjectIds.Single());
    }

    // A save written before WP1162 has no garrison block for generated buildings. It loads, the object keeps its integrity state,
    // and the garrison stays at its default zero slots.
    [GameFact(SageGame.CncGenerals)]
    public void PreWp1162Save_WithoutGarrisonBlock_LoadsWithZeroSlots()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, StructuredGarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var body = (GeneratedBuildingBody)building.BodyModule;
        body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 200f, ImpactPosition = ImpactAt(storey: 0), ShockWaveRadius = 0.1f });
        Step(3);
        var stateBefore = body.IntegrityState;
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;

        var modules = (List<ModuleBase>)typeof(GameObject).GetField("_modules", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(building)!;
        var index = modules.IndexOf(garrison);
        modules.RemoveAt(index);
        byte[] bytes;
        try
        {
            bytes = SaveBytes(game);
        }
        finally
        {
            modules.Insert(index, garrison);
        }

        LoadBytes(game, bytes);

        var restored = GarrisonedObjects(game).Single();
        Assert.Equal(stateBefore, ((GeneratedBuildingBody)restored.BodyModule).IntegrityState);
        Assert.Equal(0, restored.FindBehavior<GeneratedBuildingGarrisonContain>()!.TotalSlots);
        Step(2);
        Assert.False(restored.IsDestroyed);
    }

    // An occupant that leaves is uncontained, revealed, placed at the exit on terrain height, and has a visible drawable.
    [GameFact(SageGame.CncGenerals)]
    public void Garrison_OccupantAfterExit_IsUncontained_OnTerrain_WithVisibleDrawable()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var unit = Spawn(InfantryTemplate, Center, game.Scene3D.Players[0]);
        garrison.Add(unit, initial: true);
        Step(1);

        garrison.Evacuate();
        Step(3);

        Assert.Null(unit.ContainedBy);
        Assert.False(unit.ContainerId.IsValid);
        Assert.False(unit.Hidden);
        Assert.True(unit.IsSelectable);
        Assert.False(unit.TestStatus(ObjectStatus.Masked));
        Assert.False(unit.TestStatus(ObjectStatus.InsideGarrison));
        Assert.False(unit.IsDisabledByType(DisabledType.Held));
        Assert.True(IsOutsideFootprint(building, unit.Translation), $"exit at {unit.Translation} is inside the footprint");

        var terrain = game.GameEngine.Terrain.HeightMap.GetHeight(unit.Translation.X, unit.Translation.Y);
        Assert.True(Math.Abs(terrain - building.Translation.Z) > 0.5f, "The exit must sit at a different height from the building base for this test to discriminate.");
        Assert.Equal(terrain, unit.Translation.Z, 2);

        var drawable = Assert.IsType<Drawable>(unit.Client);
        Assert.True(drawable.IsVisible);
    }

    // The +X exit is blocked: the occupant leaves on another side, and that point is passable.
    [GameFact(SageGame.CncGenerals)]
    public void Garrison_OccupantExits_OnAnotherSide_WhenPlusXIsBlocked()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayerAt(MapInteriorCenter));
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var unit = Spawn(InfantryTemplate, MapInteriorCenter, game.Scene3D.Players[0]);
        garrison.Add(unit, initial: true);
        Step(1);

        SetPassable(game, LocalPoint(building, 1f, 0f, ExitClearance), false);
        SetPassable(game, LocalPoint(building, -1f, 0f, ExitClearance), true);
        SetPassable(game, LocalPoint(building, 0f, 1f, ExitClearance), true);
        SetPassable(game, LocalPoint(building, 0f, -1f, ExitClearance), true);
        garrison.Evacuate();
        Step(3);

        var local = ToLocal(building, unit.Translation);
        var shape = building.Geometry.Shapes[0];
        Assert.True(local.X < shape.MajorRadius, $"exit at local {local} is on the blocked +X side");
        Assert.True(IsOutsideFootprint(building, unit.Translation), $"exit at {unit.Translation} is inside the footprint");
        Assert.True(game.Scene3D.Navigation.IsPassable(unit.Translation), "exit must be passable");
    }

    // Every edge midpoint is impassable: the exit falls back to the +X point.
    [GameFact(SageGame.CncGenerals)]
    public void Garrison_OccupantExits_OnPlusX_WhenNoSideIsPassable()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayerAt(MapInteriorCenter));
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var unit = Spawn(InfantryTemplate, MapInteriorCenter, game.Scene3D.Players[0]);
        garrison.Add(unit, initial: true);
        Step(1);

        SetPassable(game, LocalPoint(building, 1f, 0f, ExitClearance), false);
        SetPassable(game, LocalPoint(building, -1f, 0f, ExitClearance), false);
        SetPassable(game, LocalPoint(building, 0f, 1f, ExitClearance), false);
        SetPassable(game, LocalPoint(building, 0f, -1f, ExitClearance), false);
        garrison.Evacuate();
        Step(3);

        var local = ToLocal(building, unit.Translation);
        Assert.True(local.X > building.Geometry.Shapes[0].MajorRadius, $"fallback exit at local {local} is not on the +X side");
    }

    private const float ExitClearance = 1.5f;

    // Inside the alpine test map's navigation graph; the default centre is outside it.
    private static readonly Vector3 MapInteriorCenter = new(100f, 100f, 0f);

    private static BuildingLayerSet GarrisonLayerAt(Vector3 center) =>
        new([Building("sedan-test", "G1", center, 30d, 15d, SyntheticBuildingStructure.StoreyHeightMeters * StoreysPerBuilding, structure: null)], Array.Empty<BuildingMeshChunk>());

    // Edge midpoint at the given side (sideX, sideY in {-1, 0, 1}) of the box's local frame, outside the footprint by clearance.
    private static Vector3 LocalPoint(GameObject building, float sideX, float sideY, float clearance)
    {
        var shape = building.Geometry.Shapes[0];
        var local = new Vector3(sideX * (sideX != 0f ? shape.MajorRadius + clearance : 0f), sideY * (sideY != 0f ? shape.MinorRadius + clearance : 0f), 0f);
        return building.Translation + Vector3.Transform(local, building.Transform.Rotation);
    }

    private static Vector3 ToLocal(GameObject building, Vector3 point) =>
        Vector3.Transform(point - building.Translation, Quaternion.Inverse(building.Transform.Rotation));

    private static void SetPassable(Game game, Vector3 point, bool passable)
    {
        var node = game.Scene3D.Navigation.GetNodeAt(point) ?? throw new InvalidOperationException($"No navigation node at {point}.");
        node.Passability = passable ? Panopticon.Navigation.Passability.Passable : Panopticon.Navigation.Passability.Impassable;
    }

    [GameFact(SageGame.CncGenerals)]
    public void Shed_BelowThreshold_RefusesOccupants()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, ShedLayer());
        var shed = GarrisonedObjects(game).Single();
        var garrison = shed.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var unit = Spawn(InfantryTemplate, Center, game.Scene3D.Players[0]);

        Assert.Equal(0, garrison.TotalSlots);
        Assert.False(garrison.CanAddUnit(unit));
    }

    [GameFact(SageGame.CncGenerals)]
    public void Destruction_EjectsOccupantsOutsideTheFootprint_AndClearsContainer()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, StructuredGarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var body = (GeneratedBuildingBody)building.BodyModule;
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var unit = Spawn(InfantryTemplate, Center, game.Scene3D.Players[0]);
        garrison.Add(unit, initial: true);
        Step(1);

        for (var frame = 0; frame < DestructionFrameBudget && !building.IsDestroyed; frame++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 1_000_000f, ImpactPosition = ImpactAt(storey: 0) });
            Step(1);
        }

        Assert.True(building.IsDestroyed);
        Assert.False(unit.IsDestroyed);
        Assert.False(unit.ContainerId.IsValid);
        Assert.True(IsOutsideFootprint(building, unit.Translation), $"exit at {unit.Translation} is inside the footprint");
    }

    [GameFact(SageGame.CncGenerals)]
    public void Unoccupied_GarrisonModule_SleepsForever()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayer());
        var garrison = GarrisonedObjects(game).Single().FindBehavior<GeneratedBuildingGarrisonContain>()!;

        Step(3);

        Assert.True(garrison.NextCallFrame >= new LogicFrame(UpdateSleepTime.SleepForever));
    }

    [GameFact(SageGame.CncGenerals)]
    public void Checkpoint_WithOccupantAndOwner_RoundTrips()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var usa = game.Scene3D.Players[0];
        var unit = Spawn(InfantryTemplate, Center, usa);
        garrison.Add(unit, initial: true);
        Step(2);
        var unitId = unit.Id;
        var capacity = garrison.TotalSlots;
        var ownerIndex = PlayerIndex(game, building.Owner);

        Checkpoint(game);

        var restoredBuilding = GarrisonedObjects(game).Single();
        var restored = restoredBuilding.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        Assert.Equal(unitId, restored.ContainedObjectIds.Single());
        Assert.Equal(capacity, restored.TotalSlots);
        Assert.Equal(ownerIndex, PlayerIndex(game, restoredBuilding.Owner));
        Assert.Equal(PlayerIndex(game, usa), ownerIndex);

        Step(2);
        Assert.Equal(PlayerIndex(game, usa), PlayerIndex(game, restoredBuilding.Owner));
    }

    [GameFact(SageGame.CncGenerals)]
    public void SameSeed_IdenticalGarrisonSequence_WithAndWithoutCheckpoint()
    {
        var continuous = RunScenario(checkpointAfterLoad: false);
        var repeated = RunScenario(checkpointAfterLoad: false);
        var restored = RunScenario(checkpointAfterLoad: true);

        Assert.Equal(continuous, repeated);
        Assert.Equal(continuous, restored);
    }

    // Enter, leave, and re-enter, one line per frame: owner side, occupant count, and occupant position.
    private string RunScenario(bool checkpointAfterLoad)
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, GarrisonLayer());
        var building = GarrisonedObjects(game).Single();
        var garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
        var unit = Spawn(InfantryTemplate, Center, game.Scene3D.Players[0]);
        var lines = new List<string>();

        void Record() => lines.Add($"{game.GameLogic.CurrentFrame.Value}|{PlayerIndex(game, building.Owner)}|{garrison.ContainedObjectIds.Count}|{unit.Translation}");

        garrison.Add(unit, initial: true);
        for (var frame = 0; frame < 4; frame++)
        {
            Step(1);
            Record();
        }

        if (checkpointAfterLoad)
        {
            Checkpoint(game);
            building = GarrisonedObjects(game).Single();
            garrison = building.FindBehavior<GeneratedBuildingGarrisonContain>()!;
            unit = game.GameLogic.GetObjectById(unit.Id);
        }

        garrison.Evacuate();
        for (var frame = 0; frame < 4; frame++)
        {
            Step(1);
            Record();
        }

        return string.Join("\n", lines);
    }

    private static int PlayerIndex(Game game, Player player) => game.Scene3D.Players.ToList().IndexOf(player);

    // Footprint test: transform into the box's local frame and check it lies outside the half extents.
    private static bool IsOutsideFootprint(GameObject building, Vector3 point)
    {
        var shape = building.Geometry.Shapes[0];
        var local = Vector3.Transform(point - building.Translation, Quaternion.Inverse(building.Transform.Rotation));
        return Math.Abs(local.X) > shape.MajorRadius || Math.Abs(local.Y) > shape.MinorRadius;
    }

    // One building of 60 x 30 m, two storeys: capacity 20. Walls are 100 strength; slabs and roofs use the defaults.
    private static BuildingLayerSet GarrisonLayer() =>
        new([Building("sedan-test", "G1", Center, 30d, 15d, SyntheticBuildingStructure.StoreyHeightMeters * StoreysPerBuilding, structure: null)], Array.Empty<BuildingMeshChunk>());

    private static BuildingLayerSet StructuredGarrisonLayer()
    {
        var cellX = (int)Math.Floor(Center.X / SyntheticBuildingStructure.CellSizeMeters);
        var cellY = (int)Math.Floor(Center.Y / SyntheticBuildingStructure.CellSizeMeters);
        var structure = SyntheticBuildingStructure.Row(StoreysPerBuilding, [[100], [100]], firstCellX: cellX, cellY: cellY);
        return new BuildingLayerSet([Building("sedan-test", "G2", Center, 30d, 15d, SyntheticBuildingStructure.StoreyHeightMeters * StoreysPerBuilding, structure)], Array.Empty<BuildingMeshChunk>());
    }

    // Footprint 4 x 4 m: below the garrison threshold.
    private static BuildingLayerSet ShedLayer() =>
        new([Building("sedan-test", "S1", Center, 2d, 2d, 3d, structure: null)], Array.Empty<BuildingMeshChunk>());

    // Arguments are runtime meters; the package stores footprints and vertical bounds in legacy game units.
    private static GeneratedBuilding Building(string sourceId, string featureId, Vector3 center, double halfLength, double halfWidth, double heightMeters, BuildingStructure? structure)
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
            heightMeters: heightMeters,
            heightSource: "SourceAttribute",
            heightGameUnits: ToGameUnits(heightMeters),
            roofRule: "Flat",
            roofFallbackReason: null,
            materialVariant: 0,
            seatMethod: "Test",
            supportMinZ: ToGameUnits(center.Z),
            supportMaxZ: ToGameUnits(center.Z),
            sinkGameUnits: 1,
            baseZ: ToGameUnits(center.Z),
            eaveZ: ToGameUnits(center.Z + heightMeters),
            parts: [part],
            structure: structure);
    }

    private static Vector3 ImpactAt(int storey)
    {
        var cellX = (int)Math.Floor(Center.X / SyntheticBuildingStructure.CellSizeMeters);
        var cellY = (int)Math.Floor(Center.Y / SyntheticBuildingStructure.CellSizeMeters);
        return SyntheticBuildingStructure.CellCentre(cellX, storey, baseZMeters: Center.Z, cellY: cellY);
    }

    private static List<GameObject> GarrisonedObjects(Game game) =>
        game.Scene3D.GameObjects.Objects.Where(o => o.BodyModule is GeneratedBuildingBody).ToList();

    private GameObject Spawn(string definition, Vector3 position, Player owner)
    {
        var def = _game!.AssetStore.ObjectDefinitions.GetByName(definition)
            ?? throw new InvalidOperationException($"{definition} not found");
        var obj = _game.Scene3D.GameObjects.CreateObject(def, owner);
        obj.UpdateTransform(position, null);
        return obj;
    }

    private void Checkpoint(Game game)
    {
        LoadBytes(game, SaveBytes(game));
    }

    private static byte[] SaveBytes(Game game)
    {
        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, game))
        {
            SaveFile.Persist(writer, SaveFile.IsLogicChunk);
        }

        return stream.ToArray();
    }

    private static void LoadBytes(Game game, byte[] bytes)
    {
        using var read = new MemoryStream(bytes, writable: false);
        SaveFile.LoadFromStream(read, game);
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
