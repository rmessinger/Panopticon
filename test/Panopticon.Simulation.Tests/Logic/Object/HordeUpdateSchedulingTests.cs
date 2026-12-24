using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic.Object;

// Shares the SerialGameTests collection with the other Game-creating tests, which avoids the
// static TranslationManager's duplicate-key failure when two Game instances exist at once.
[Collection("SerialGameTests")]
public class HordeUpdateSchedulingTests
{
    private const string RedGuardName = "ChinaInfantryRedGuard";
    private const int SedanUpdateRate = 31;

    [GameFact(SageGame.CncGenerals)]
    public void FirstWake_StaysOnTheCreationFrame()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);
        var units = CreateRedGuards(game, SedanUpdateRate);

        Assert.All(units, unit => Assert.Equal(baseWake, unit.FindBehavior<HordeUpdate>().NextCallFrame.Value));
    }

    [GameFact(SageGame.CncGenerals)]
    public void StationaryUnits_KeepExactCadence()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);
        var units = CreateRedGuards(game, SedanUpdateRate);

        var callFrames = RecordCalls(game, units, baseWake + SedanUpdateRate * 4L);

        foreach (var unit in units)
        {
            var calls = callFrames[unit];
            Assert.True(calls.Count >= 4, $"Unit {unit.Id.Index} ran {calls.Count} times");

            Assert.Equal(baseWake, calls[0]);

            // The first delay lands on the tile's phase frame, so it is not necessarily a full period.
            Assert.InRange(calls[1] - calls[0], 1u, (uint)SedanUpdateRate);
            for (var i = 2; i < calls.Count; i++)
            {
                Assert.Equal((uint)SedanUpdateRate, calls[i] - calls[i - 1]);
            }
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void MovingToAnotherTile_RephasesWithinOneUpdateRate()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);
        var unit = CreateRedGuards(game, 1)[0];

        // The creation-frame pass schedules the next wake from the old tile.
        game.GameLogic.Update();

        unit.UpdateTransform(new Vector3(5000, 5000, 0), null);
        unit.UpdateColliders();

        var calls = RecordCalls(game, new List<GameObject> { unit }, baseWake + SedanUpdateRate * 5L)[unit];
        Assert.True(calls.Count >= 3, $"Unit ran {calls.Count} times after the move");

        for (var i = 1; i < calls.Count; i++)
        {
            var interval = calls[i] - calls[i - 1];
            Assert.InRange(interval, 1u, (uint)SedanUpdateRate);
        }

        // Tile (20, 20) has phase 22 for the Red Guard tile side (240).
        for (var i = 1; i < calls.Count; i++)
        {
            Assert.Equal(22u, calls[i] % (uint)SedanUpdateRate);
        }

        for (var i = 2; i < calls.Count; i++)
        {
            Assert.Equal((uint)SedanUpdateRate, calls[i] - calls[i - 1]);
        }
    }

    [Fact]
    public void TilePhase_SharedWithinTile_AndAdjacentTilesDiffer()
    {
        const int radius = 30;
        const uint rate = 31;

        Assert.Equal(30u, HordeUpdate.TilePhase(600, 600, radius, rate));
        Assert.Equal(21u, HordeUpdate.TilePhase(800, 600, radius, rate));
        Assert.Equal(14u, HordeUpdate.TilePhase(600, 800, radius, rate));

        // Positions in the same 240-wide tile (2, 2) share a phase.
        Assert.Equal(HordeUpdate.TilePhase(481, 482, radius, rate), HordeUpdate.TilePhase(719, 719, radius, rate));
        Assert.Equal(30u, HordeUpdate.TilePhase(719, 719, radius, rate));
        Assert.Equal(22u, HordeUpdate.TilePhase(5000, 5000, radius, rate));

        // Radius 0 falls back to the 128 floor for the tile side.
        Assert.Equal(0u, HordeUpdate.TilePhase(0, 0, 0, rate));
        Assert.Equal(0u, HordeUpdate.TilePhase(127.9f, 0, 0, rate));
        Assert.Equal(19u, HordeUpdate.TilePhase(128, 0, 0, rate));

        var phases = new HashSet<uint>();
        for (var tileX = 0; tileX < 16; tileX++)
        {
            for (var tileY = 0; tileY < 16; tileY++)
            {
                phases.Add(HordeUpdate.TilePhase(tileX * 240f + 1f, tileY * 240f + 1f, radius, rate));
            }
        }

        Assert.Equal(31, phases.Count);

        Assert.Equal(HordeUpdate.TilePhase(600, 600, radius, rate), HordeUpdate.TilePhase(600, 600, radius, rate));
    }

    [GameFact(SageGame.CncGenerals)]
    public void Phase_DependsOnPositionNotObjectId_AndDoesNotConsumeRandom()
    {
        // Each game is disposed before the next starts, since two live Game instances are not supported here.
        List<uint> wakesA;
        uint idA;
        using (var gameA = StartGame())
        {
            var unitsA = CreateRedGuards(gameA, SedanUpdateRate, spacing: 5f);
            gameA.GameLogic.Update();
            wakesA = Wakes(unitsA);
            idA = unitsA[0].Id.Index;

            var random = (SageRandom)gameA.GameLogic.Random;
            var stateBefore = new uint[SageRandom.StateWordCount];
            random.CopyState(stateBefore);

            unitsA[0].FindBehavior<HordeUpdate>().NextDelay();

            var stateAfter = new uint[SageRandom.StateWordCount];
            random.CopyState(stateAfter);
            Assert.Equal(stateBefore, stateAfter);
        }

        List<uint> wakesB;
        uint idB;
        using (var gameB = StartGame())
        {
            // One extra unit far away takes the lowest object id, shifting every id in the group by one.
            var definition = gameB.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
            var extra = gameB.Scene3D.GameObjects.CreateObject(definition, gameB.Scene3D.Players[0]);
            extra.UpdateTransform(new Vector3(20000, 20000, 0), null);
            extra.UpdateColliders();

            var unitsB = CreateRedGuards(gameB, SedanUpdateRate, spacing: 5f);
            gameB.GameLogic.Update();
            wakesB = Wakes(unitsB);
            idB = unitsB[0].Id.Index;
        }

        Assert.NotEqual(idA, idB);
        Assert.Equal(wakesA, wakesB);
    }

    [GameFact(SageGame.CncGenerals)]
    public void DueUnits_JoinHordeOnTheirPassFrame()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);
        var definition = game.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
        var data = HordeData(definition);

        // All five units sit in tile (2, 2), so they share one pass frame.
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        var horde = units.ToDictionary(unit => unit, unit => unit.FindBehavior<HordeUpdate>());
        Assert.All(units, unit => Assert.False(IsInHorde(horde[unit])));

        while (game.GameLogic.CurrentFrame.Value <= baseWake + SedanUpdateRate)
        {
            game.GameLogic.Update();
        }

        Assert.All(units, unit => Assert.True(IsInHorde(horde[unit]), $"Unit {unit.Id.Index} did not join the horde when due"));
    }

    [GameFact(SageGame.CncGenerals)]
    public void PersistedWake_SurvivesSaveLoadAndKeepsCadence()
    {
        using var game = StartGame();
        var units = CreateRedGuards(game, SedanUpdateRate);
        for (var i = 0; i < 10; i++)
        {
            game.GameLogic.Update();
        }

        var expected = units.ToDictionary(unit => unit.Id, unit => unit.FindBehavior<HordeUpdate>().NextCallFrame.Value);
        var bytes = Save(game);

        Load(game, bytes);

        foreach (var (id, wake) in expected)
        {
            var reloaded = game.GameLogic.GetObjectById(id);
            Assert.NotNull(reloaded);
            Assert.Equal(wake, reloaded.FindBehavior<HordeUpdate>().NextCallFrame.Value);
        }

        // Run two full cycles on the restored heap: the first call is the persisted wake and each unit keeps the exact cadence.
        var lastWake = expected.ToDictionary(pair => pair.Key, pair => pair.Value);
        var callFrames = expected.Keys.ToDictionary(id => id, _ => new List<uint>());
        var endFrame = (long)game.GameLogic.CurrentFrame.Value + SedanUpdateRate * 2;
        while (game.GameLogic.CurrentFrame.Value < endFrame)
        {
            var frame = game.GameLogic.CurrentFrame.Value;
            game.GameLogic.Update();

            foreach (var id in expected.Keys)
            {
                var wake = game.GameLogic.GetObjectById(id).FindBehavior<HordeUpdate>().NextCallFrame.Value;
                if (wake != lastWake[id])
                {
                    callFrames[id].Add(frame);
                    lastWake[id] = wake;
                }
            }
        }

        foreach (var id in expected.Keys)
        {
            var calls = callFrames[id];
            Assert.True(calls.Count >= 2, $"Unit {id.Index} ran {calls.Count} times after load");
            Assert.Equal(expected[id], calls[0]);
            for (var i = 1; i < calls.Count; i++)
            {
                Assert.Equal((uint)SedanUpdateRate, calls[i] - calls[i - 1]);
            }
        }
    }

    private static Dictionary<GameObject, List<uint>> RecordCalls(Game game, List<GameObject> units, long endFrame)
    {
        var lastWake = units.ToDictionary(unit => unit, unit => unit.FindBehavior<HordeUpdate>().NextCallFrame.Value);
        var callFrames = units.ToDictionary(unit => unit, _ => new List<uint>());

        while (game.GameLogic.CurrentFrame.Value < endFrame)
        {
            var frame = game.GameLogic.CurrentFrame.Value;
            game.GameLogic.Update();

            foreach (var unit in units)
            {
                var wake = unit.FindBehavior<HordeUpdate>().NextCallFrame.Value;
                if (wake != lastWake[unit])
                {
                    callFrames[unit].Add(frame);
                    lastWake[unit] = wake;
                }
            }
        }

        return callFrames;
    }

    private static List<uint> Wakes(List<GameObject> units) =>
        units.Select(unit => unit.FindBehavior<HordeUpdate>().NextCallFrame.Value).ToList();

    private static byte[] Save(Game game)
    {
        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, game))
        {
            game.GameLogic.Persist(writer);
        }

        return stream.ToArray();
    }

    private static void Load(Game game, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new StateReader(stream, game);
        game.GameLogic.Persist(reader);
    }

    private static Game StartGame()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);

        var playerSettings = new PlayerSetting[]
        {
            new(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.IsLogicRunning = false;
        return game;
    }

    private static List<GameObject> CreateRedGuards(Game game, int count, float spacing = 1000f)
    {
        var scene = game.Scene3D;
        var definition = game.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
        var units = new List<GameObject>();
        for (var i = 0; i < count; i++)
        {
            var unit = scene.GameObjects.CreateObject(definition, scene.Players[0]);
            unit.UpdateTransform(new Vector3(600 + i * spacing, 600, 0), null);
            unit.UpdateColliders();
            units.Add(unit);
        }

        return units;
    }

    private static uint CreationWake(Game game)
    {
        var now = game.GameLogic.CurrentFrame;
        return now == LogicFrame.Zero ? 1u : now.Value;
    }

    private static HordeUpdateModuleData HordeData(ObjectDefinition definition) =>
        definition.Behaviors.Values.Select(m => m.Data).OfType<HordeUpdateModuleData>().Single();

    private static bool IsInHorde(HordeUpdate horde) => GetField<bool>(horde, "_isInHorde");

    private static T GetField<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (T)field.GetValue(instance);
    }
}
