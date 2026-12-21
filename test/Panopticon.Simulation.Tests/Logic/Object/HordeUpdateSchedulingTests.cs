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
    public void InitialWake_AddsObjectIdPhaseToCreationWake()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);

        // Consecutive ObjectIds cover every residue modulo the update rate.
        var units = CreateRedGuards(game, SedanUpdateRate * 2);

        var phases = new HashSet<uint>();
        foreach (var unit in units)
        {
            var horde = unit.FindBehavior<HordeUpdate>();
            Assert.NotNull(horde);
            Assert.Equal(SedanUpdateRate, UpdateRate(unit));

            var wake = horde.NextCallFrame.Value;
            Assert.Equal(baseWake + unit.Id.Index % SedanUpdateRate, wake);
            Assert.True(wake >= baseWake);
            phases.Add(wake - baseWake);
        }

        Assert.Equal(SedanUpdateRate, phases.Count);
    }

    [GameFact(SageGame.CncGenerals)]
    public void SubsequentWakes_RepeatEveryUpdateRate_AndInitialDelayIsBounded()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);
        var units = CreateRedGuards(game, SedanUpdateRate);

        var lastWake = units.ToDictionary(unit => unit, unit => unit.FindBehavior<HordeUpdate>().NextCallFrame.Value);
        var callFrames = units.ToDictionary(unit => unit, _ => new List<uint>());

        var endFrame = baseWake + SedanUpdateRate * 4;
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

        var maxInitialDelay = 0u;
        foreach (var unit in units)
        {
            var calls = callFrames[unit];
            Assert.True(calls.Count >= 3, $"Unit {unit.Id.Index} ran {calls.Count} times");

            Assert.Equal(baseWake + unit.Id.Index % SedanUpdateRate, calls[0]);
            maxInitialDelay = System.Math.Max(maxInitialDelay, calls[0] - baseWake);

            for (var i = 1; i < calls.Count; i++)
            {
                Assert.Equal((uint)SedanUpdateRate, calls[i] - calls[i - 1]);
            }
        }

        Assert.Equal(SedanUpdateRate - 1, (int)maxInitialDelay);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Phase_IsStableAcrossConstructions_AndDoesNotConsumeRandom()
    {
        var first = WakeOffsetsForFreshGame();
        var second = WakeOffsetsForFreshGame();
        Assert.Equal(first, second);

        using var game = StartGame();
        var unit = CreateRedGuards(game, 1)[0];
        var horde = unit.FindBehavior<HordeUpdate>();
        var random = (SageRandom)game.GameLogic.Random;

        var wakeBefore = horde.NextCallFrame.Value;
        var stateBefore = new uint[SageRandom.StateWordCount];
        random.CopyState(stateBefore);

        horde.ScheduleInitialWake();

        var stateAfter = new uint[SageRandom.StateWordCount];
        random.CopyState(stateAfter);
        Assert.Equal(stateBefore, stateAfter);
        Assert.Equal(wakeBefore + unit.Id.Index % SedanUpdateRate, horde.NextCallFrame.Value);

        // Restore through the heap-aware path so the sleepy list stays valid.
        game.GameLogic.AwakenUpdateModule(unit, horde, new LogicFrame(wakeBefore));
        Assert.Equal(wakeBefore, horde.NextCallFrame.Value);
    }

    [GameFact(SageGame.CncGenerals)]
    public void DueUnits_RunHordeQuery_AndJoinHorde()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);
        var definition = game.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
        var data = HordeData(definition);

        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        var horde = units.ToDictionary(unit => unit, unit => unit.FindBehavior<HordeUpdate>());
        Assert.All(units, unit => Assert.False(IsInHorde(horde[unit])));

        var lastWake = horde.Values.Max(h => h.NextCallFrame.Value);
        while (game.GameLogic.CurrentFrame.Value <= lastWake)
        {
            game.GameLogic.Update();
        }

        Assert.All(units, unit => Assert.True(IsInHorde(horde[unit]), $"Unit {unit.Id.Index} did not join the horde when due"));
    }

    [GameFact(SageGame.CncGenerals)]
    public void AttackMove_ResetsSearchOnCommandFrame_WithoutAddedLatency()
    {
        using var game = StartGame();
        for (var i = 0; i < 5; i++)
        {
            game.GameLogic.Update();
        }

        var frame = game.GameLogic.CurrentFrame.Value;
        var unit = CreateRedGuards(game, 1)[0];
        var ai = unit.AIUpdate;
        Assert.NotNull(ai);

        // Creation at frame F: the AI wake is the unmodified creation wake, so it is due on F.
        Assert.Equal(frame, ai.NextCallFrame.Value);
        var aiWakeBefore = ai.NextCallFrame.Value;

        ai.ConfigureAttackMove(true);

        Assert.True(GetField<bool>(ai, "_isAttackPath"));
        Assert.Equal(0u, GetField<uint>(ai, "_nextAttackMoveSearchFrame"));
        Assert.Equal(aiWakeBefore, ai.NextCallFrame.Value);
        Assert.True(ai.NextCallFrame.Value <= frame);

        // The AI pass on F performs the search immediately, so the reset is observable on F.
        game.GameLogic.Update();
        Assert.True(GetField<uint>(ai, "_nextAttackMoveSearchFrame") > frame);
    }

    [GameFact(SageGame.CncGenerals)]
    public void PersistedWake_SurvivesSaveLoadAndRemake()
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

        // Run two full cycles on the restored heap: each unit keeps the exact cadence.
        var lastWake = expected.ToDictionary(pair => pair.Key, pair => pair.Value);
        var callFrames = expected.Keys.ToDictionary(id => id, _ => new List<uint>());
        var endFrame = game.GameLogic.CurrentFrame.Value + SedanUpdateRate * 2;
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

    private static int UpdateRate(GameObject unit) => (int)HordeData(unit.Definition).UpdateRate.Value;

    private static bool IsInHorde(HordeUpdate horde) => GetField<bool>(horde, "_isInHorde");

    private static T GetField<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (T)field.GetValue(instance);
    }

    private static List<uint> WakeOffsetsForFreshGame()
    {
        using var game = StartGame();
        var baseWake = CreationWake(game);
        return CreateRedGuards(game, SedanUpdateRate)
            .Select(unit => unit.FindBehavior<HordeUpdate>().NextCallFrame.Value - baseWake)
            .ToList();
    }
}
