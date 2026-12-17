using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Sav;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Simulation.GeneratedBuildings.Integrity;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Panopticon.Tests.Simulation.GeneratedBuildings.Integrity;
using Xunit;

namespace Panopticon.Tests.Logic.Object;

// WP1166 game-level acceptance: loads through AttemptDamage, collapse and destruction events, and save/load mid-propagation.
[Collection("SerialGameTests")]
public sealed class GeneratedBuildingIntegrityGameTests : IDisposable
{
    private const int StoreysPerBuilding = 2;
    private const int DestructionFrameBudget = 2000;

    private static readonly Vector3 Center = new(1200f, 1200f, 0f);

    private Game? _game;

    [GameFact(SageGame.CncGenerals)]
    public void Load_OnStructuredBuilding_CollapsesSectionsAndDestroysObject_WithEventsInOrder()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, StructuredLayer());
        var building = StructuredObjects(game).Single();
        var body = (GeneratedBuildingBody)building.BodyModule;

        var events = new List<(string Kind, int Section, bool ObjectDestroyed)>();
        game.GameLogic.GeneratedBuildingIntegrity.SectionCollapsed += (_, args) => events.Add(("collapse", args.SectionIndex, args.Building.IsDestroyed));
        game.GameLogic.GeneratedBuildingIntegrity.BuildingDestroyed += (_, args) => events.Add(("destroyed", -1, args.Building.IsDestroyed));

        var impact = ImpactAt(storey: 0);
        for (var frame = 0; frame < DestructionFrameBudget && !building.IsDestroyed; frame++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 1_000_000f, ImpactPosition = impact });
            Step(1);
        }

        Assert.True(building.IsDestroyed);
        Assert.Equal(GeneratedBuildingState.Destroyed, body.IntegrityState);
        Assert.Equal(body.IntegritySectionCount, events.Count(e => e.Kind == "collapse"));
        Assert.Equal("destroyed", events[^1].Kind);
        Assert.Equal(1, events.Count(e => e.Kind == "destroyed"));
        Assert.All(events.Where(e => e.Kind == "collapse"), e => Assert.False(e.ObjectDestroyed));

        // The destroyed event fires before the object is removed.
        Assert.False(events[^1].ObjectDestroyed);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Load_ReachingOneSide_LeavesTheOtherSideStanding()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, StructuredLayer());
        var building = StructuredObjects(game).Single();
        var body = (GeneratedBuildingBody)building.BodyModule;

        body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 200f, ImpactPosition = ImpactAt(storey: 0), ShockWaveRadius = 0.1f });
        Step(60);

        Assert.Equal(GeneratedBuildingState.Partial, body.IntegrityState);
        Assert.False(building.IsDestroyed);
        Assert.Contains(Enumerable.Range(0, body.IntegritySectionCount), s => body.GetSectionState(s) == GeneratedSectionState.Standing);
        Assert.Contains(Enumerable.Range(0, body.IntegritySectionCount), s => body.GetSectionState(s) == GeneratedSectionState.Collapsed);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Checkpoint_MidPropagation_RoundTripsAndContinuesIdentically()
    {
        var continuous = RunScenario(checkpointAfterLoad: false);
        var restored = RunScenario(checkpointAfterLoad: true);

        Assert.Equal(continuous, restored);
    }

    [GameFact(SageGame.CncGenerals)]
    public void SameSeed_IdenticalSectionStateSequence()
    {
        Assert.Equal(RunScenario(checkpointAfterLoad: false), RunScenario(checkpointAfterLoad: false));
    }

    [GameFact(SageGame.CncGenerals)]
    public void BuildingWithoutStructure_IsIndestructible()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, UnstructuredLayer());
        var building = game.Scene3D.GameObjects.Objects.Single(o => o.BodyModule is GeneratedBuildingBody);
        var body = (GeneratedBuildingBody)building.BodyModule;

        for (var i = 0; i < 20; i++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 1_000_000f, ImpactPosition = Center });
        }

        Step(5);
        Assert.False(building.IsDestroyed);
        Assert.Equal(GeneratedBuildingState.Standing, body.IntegrityState);
        Assert.Equal(0, body.IntegritySectionCount);
        Assert.Equal(BodyDamageType.Pristine, body.DamageState);
    }

    // WP1161: loads that weaken one storey-0 section report its levels in order, once per change, before it collapses.
    [GameFact(SageGame.CncGenerals)]
    public void Load_ReportsSectionDamageLevelChangesOncePerChange_InOrder()
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, StructuredLayer());
        var building = StructuredObjects(game).Single();
        var body = (GeneratedBuildingBody)building.BodyModule;

        var changes = new List<(int Section, GeneratedSectionDamageLevel Previous, GeneratedSectionDamageLevel Current)>();
        var collapsed = new List<int>();
        game.GameLogic.GeneratedBuildingIntegrity.SectionDamageLevelChanged += (_, args) => changes.Add((args.SectionIndex, args.Previous, args.Current));
        game.GameLogic.GeneratedBuildingIntegrity.SectionCollapsed += (_, args) => collapsed.Add(args.SectionIndex);

        for (var frame = 0; frame < DestructionFrameBudget && collapsed.Count == 0; frame++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 40f, ImpactPosition = ImpactAt(storey: 0), ShockWaveRadius = 0.1f });
            Step(1);
        }

        Assert.NotEmpty(changes);
        Assert.All(changes, change => Assert.True(change.Previous < change.Current));
        Assert.Contains(changes, change => change.Current == GeneratedSectionDamageLevel.Weakened);
        Assert.Equal(changes.Distinct().Count(), changes.Count);
        foreach (var section in changes.Select(change => change.Section).Distinct())
        {
            var sequence = changes.Where(change => change.Section == section).Select(change => change.Current).ToList();
            Assert.Equal(sequence.OrderBy(level => level).ToList(), sequence);
            Assert.Equal(GeneratedSectionDamageLevel.Weakened, changes.First(change => change.Section == section).Current);
        }

        // The section that collapsed passed through Weakened first and reported no level after it collapsed.
        var target = collapsed[0];
        Assert.Contains(changes, change => change.Section == target && change.Current == GeneratedSectionDamageLevel.NearFailure);
    }

    // Loads one wall section, checkpoints with propagation pending when requested, then records section states every frame.
    private string RunScenario(bool checkpointAfterLoad)
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, StructuredLayer());
        var body = (GeneratedBuildingBody)StructuredObjects(game).Single().BodyModule;

        body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 200f, ImpactPosition = ImpactAt(storey: 0), ShockWaveRadius = 0.1f });
        Assert.True(body.HasIntegrityWork);

        if (checkpointAfterLoad)
        {
            Checkpoint(game);
            body = (GeneratedBuildingBody)StructuredObjects(game).Single().BodyModule;
            Assert.True(body.HasIntegrityWork);
            Assert.Equal(1, game.GameLogic.GeneratedBuildingIntegrity.ActiveBuildingCount);
        }

        var lines = new List<string>();
        for (var frame = 0; frame < 60; frame++)
        {
            Step(1);
            var sections = Enumerable.Range(0, body.IntegritySectionCount).Select(s => body.GetSectionState(s) == GeneratedSectionState.Standing ? 'S' : 'C');
            lines.Add($"{game.GameLogic.CurrentFrame.Value}|{body.IntegrityState}|{new string(sections.ToArray())}|{body.HasIntegrityWork}");
        }

        return string.Join("\n", lines);
    }

    private void Checkpoint(Game game)
    {
        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            using (var writer = new StateWriter(stream, game))
            {
                SaveFile.Persist(writer, SaveFile.IsLogicChunk);
            }

            bytes = stream.ToArray();
        }

        using var read = new MemoryStream(bytes, writable: false);
        SaveFile.LoadFromStream(read, game);
    }

    // One building of two storeys, two cells wide, on the test center. Walls are 100 strength; slabs and roofs use the defaults.
    private static BuildingLayerSet StructuredLayer()
    {
        const double HalfLength = 30d;
        const double HalfWidth = 15d;
        var storeyHeight = SyntheticBuildingStructure.StoreyHeightMeters;
        var cellX = (int)Math.Floor(Center.X / SyntheticBuildingStructure.CellSizeMeters);
        var cellY = (int)Math.Floor(Center.Y / SyntheticBuildingStructure.CellSizeMeters);
        var structure = SyntheticBuildingStructure.Row(StoreysPerBuilding, [[100], [100]], firstCellX: cellX, cellY: cellY);

        return new BuildingLayerSet([Building("sedan-test", "S1", Center, HalfLength, HalfWidth, storeyHeight * StoreysPerBuilding, structure)], Array.Empty<BuildingMeshChunk>());
    }

    private static BuildingLayerSet UnstructuredLayer()
    {
        return new BuildingLayerSet([Building("sedan-test", "U1", Center, 30d, 15d, 9d, structure: null)], Array.Empty<BuildingMeshChunk>());
    }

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

    // Impact point inside the building's first cell, at the given storey, in runtime meters.
    private static Vector3 ImpactAt(int storey)
    {
        var cellX = (int)Math.Floor(Center.X / SyntheticBuildingStructure.CellSizeMeters);
        var cellY = (int)Math.Floor(Center.Y / SyntheticBuildingStructure.CellSizeMeters);
        return SyntheticBuildingStructure.CellCentre(cellX, storey, baseZMeters: Center.Z, cellY: cellY);
    }

    private static List<GameObject> StructuredObjects(Game game) =>
        game.Scene3D.GameObjects.Objects.Where(o => o.BodyModule is GeneratedBuildingBody).ToList();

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
