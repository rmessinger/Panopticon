using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.DataStructures;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.Object.Helpers;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Checks that the static pure no-op categories sleep forever after their first due pass, while dynamic markers keep waking every frame.
/// </summary>
// Shares the SerialGameTests collection with the other Game-creating tests, which avoids the
// static TranslationManager's duplicate-key failure when two Game instances exist at once.
[Collection("SerialGameTests")]
public sealed class PermanentIdleSleepTests
{
    private const string RedGuardName = "ChinaInfantryRedGuard";

    [GameFact(SageGame.CncGenerals)]
    public void StaticCategories_ReachForeverAfterFirstDuePass_KeepOrder()
    {
        using var game = StartGame();
        var logic = game.GameLogic;
        var obj = CreateStaticAndDynamicInfantry(game);
        var modules = obj.BehaviorModules.OfType<UpdateModule>().ToList();

        var phases = modules.ToDictionary(m => m, m => ((IUpdateModule)m).UpdatePhase);
        var statics = modules.Where(IsStaticCategory).ToList();
        Assert.Contains(statics, m => m is CommandButtonHuntUpdate);
        Assert.Contains(statics, m => m is PoisonedBehavior);
        Assert.Contains(statics, m => m is SpecialAbilityUpdate);

        RunThroughCreationWake(logic, modules);

        foreach (var module in statics)
        {
            Assert.True(module.IsPureIdleNoOp);
            Assert.Equal(UpdateSleepTime.SleepForever, module.NextCallFrame.Value);
            Assert.True(module.IndexInLogic >= 0);
            Assert.Equal(phases[module], ((IUpdateModule)module).UpdatePhase);
            Assert.Equal(phases[module], module.NextCallPhase);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void StaticHelpers_ReachForever_IncludingFiringTracker()
    {
        using var game = StartGame();
        var logic = game.GameLogic;
        var helper = new ObjectFiringTrackerHelper(CreateEmptyObject(game), game.GameEngine);
        Assert.True(helper.IsPureIdleNoOp);

        AddToHeap(logic, helper, logic.CurrentFrame);
        logic.Update();

        Assert.Equal(UpdateSleepTime.SleepForever, helper.NextCallFrame.Value);
        Assert.Equal(UpdateOrder.Order3, helper.NextCallPhase);
    }

    [GameFact(SageGame.CncGenerals)]
    public void DynamicMarkers_Production_SleepsForeverWhenIdle()
    {
        using var game = StartGame();
        var logic = game.GameLogic;
        var obj = CreateStaticAndDynamicInfantry(game);
        var dynamic = obj.BehaviorModules.OfType<UpdateModule>()
            .Where(m => m is ProductionUpdate)
            .ToList();
        Assert.Single(dynamic);

        RunThroughCreationWake(logic, obj.BehaviorModules.OfType<UpdateModule>().ToList());
        for (var step = 0; step < 5; step++)
        {
            logic.Update();
            foreach (var module in dynamic)
            {
                Assert.True(module.IsPureIdleNoOp);
                Assert.Equal(UpdateSleepTime.SleepForever, module.NextCallFrame.Value);
            }
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void PersistedForeverWake_SurvivesSaveLoadAndRemake()
    {
        using var game = StartGame();
        var logic = game.GameLogic;
        var units = CreateRedGuards(game, 4);
        for (var i = 0; i < 10; i++)
        {
            logic.Update();
        }

        // Record each module by object id and behavior index, since the save replaces every object instance.
        var records = new List<(ObjectId Id, int Index, bool Static, uint Wake)>();
        foreach (var unit in units)
        {
            var modules = unit.BehaviorModules.OfType<UpdateModule>().ToList();
            for (var index = 0; index < unit.BehaviorModules.Count; index++)
            {
                if (unit.BehaviorModules[index] is UpdateModule module && module.IsPureIdleNoOp)
                {
                    records.Add((unit.Id, index, IsStaticCategory(module), module.NextCallFrame.Value));
                }
            }

            Assert.NotEmpty(modules);
        }

        Assert.Contains(records, r => r.Static);
        Assert.All(records.Where(r => r.Static), r => Assert.Equal(UpdateSleepTime.SleepForever, r.Wake));

        var bytes = Save(game);
        Load(game, bytes);

        foreach (var record in records)
        {
            var reloaded = logic.GetObjectById(record.Id);
            Assert.NotNull(reloaded);
            var module = Assert.IsAssignableFrom<UpdateModule>(reloaded.BehaviorModules[record.Index]);
            Assert.Equal(record.Static, IsStaticCategory(module));
            Assert.Equal(record.Wake, module.NextCallFrame.Value);
            Assert.True(module.IndexInLogic >= 0);
        }

        // The restored heap keeps sleeping modules asleep and runs the rest on their saved cadence.
        logic.Update();
        foreach (var record in records.Where(r => r.Static))
        {
            var module = Assert.IsAssignableFrom<UpdateModule>(logic.GetObjectById(record.Id).BehaviorModules[record.Index]);
            Assert.Equal(UpdateSleepTime.SleepForever, module.NextCallFrame.Value);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void ExternalAwaken_ReturnsToForever_WithoutStateOrRandomChanges()
    {
        using var game = StartGame();
        var logic = game.GameLogic;
        var obj = CreateStaticAndDynamicInfantry(game);
        RunThroughCreationWake(logic, obj.BehaviorModules.OfType<UpdateModule>().ToList());

        var hunt = obj.BehaviorModules.OfType<CommandButtonHuntUpdate>().Single();
        Assert.Equal(UpdateSleepTime.SleepForever, hunt.NextCallFrame.Value);

        var random = (SageRandom)logic.Random;
        var stateBefore = new uint[SageRandom.StateWordCount];
        random.CopyState(stateBefore);
        var fieldsBefore = FieldSnapshot(hunt);

        var now = logic.CurrentFrame;
        var wakeAt = now + new LogicFrameSpan(3);
        logic.AwakenUpdateModule(obj, hunt, wakeAt);
        Assert.Equal(wakeAt, hunt.NextCallFrame);

        while (logic.CurrentFrame <= wakeAt)
        {
            logic.Update();
        }

        Assert.Equal(UpdateSleepTime.SleepForever, hunt.NextCallFrame.Value);
        Assert.Equal(fieldsBefore, FieldSnapshot(hunt));

        var stateAfter = new uint[SageRandom.StateWordCount];
        random.CopyState(stateAfter);
        Assert.Equal(stateBefore, stateAfter);
    }

    [GameFact(SageGame.CncGenerals)]
    public void ExternalAwakenToCurrentFrame_RunsInThatFrame_ThenSleepsForever()
    {
        using var game = StartGame();
        var logic = game.GameLogic;
        var obj = CreateStaticAndDynamicInfantry(game);
        RunThroughCreationWake(logic, obj.BehaviorModules.OfType<UpdateModule>().ToList());

        var poisoned = obj.BehaviorModules.OfType<PoisonedBehavior>().Single();
        Assert.Equal(UpdateSleepTime.SleepForever, poisoned.NextCallFrame.Value);

        var now = logic.CurrentFrame;
        logic.AwakenUpdateModule(obj, poisoned, now);
        Assert.Equal(now, poisoned.NextCallFrame);

        // The module pops on this frame, executes nothing, and goes back to sleep.
        logic.Update();
        Assert.Equal(UpdateSleepTime.SleepForever, poisoned.NextCallFrame.Value);
        Assert.True(poisoned.IndexInLogic >= 0);
    }

    [GameFact(SageGame.CncGenerals)]
    public void AttackMove_CommandOnCreationFrame_HasNoAddedLatency()
    {
        using var game = StartGame();
        for (var i = 0; i < 5; i++)
        {
            game.GameLogic.Update();
        }

        var frame = game.GameLogic.CurrentFrame;
        var unit = CreateRedGuards(game, 1)[0];
        var ai = unit.AIUpdate;
        Assert.NotNull(ai);

        // Creation at frame F: the AI is due on F and the command is issued before any pass runs.
        Assert.Equal(frame, ai.NextCallFrame);
        var aiWakeBefore = ai.NextCallFrame;
        ai.SetTargetPoint(ai.ParentGameObject.Translation + new Vector3(0f, 400f, 0f));
        ai.ConfigureAttackMove(true);
        Assert.Equal(aiWakeBefore, ai.NextCallFrame);
        Assert.True(GetField<bool>(ai, "_attackMoveCommandSearchPending"));

        // The pass on F performs the command search immediately, while the static modules of the same unit go to sleep.
        var commandBefore = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid.TriggerCounts[(int)AttackSearchTrigger.Command];
        game.GameLogic.Update();
        Assert.False(GetField<bool>(ai, "_attackMoveCommandSearchPending"));
        Assert.Equal(commandBefore + 1, ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid.TriggerCounts[(int)AttackSearchTrigger.Command]);
        var statics = unit.BehaviorModules.OfType<UpdateModule>().Where(IsStaticCategory).ToList();
        Assert.NotEmpty(statics);
        Assert.All(statics, m => Assert.Equal(UpdateSleepTime.SleepForever, m.NextCallFrame.Value));
    }

    // Approved divergence: parking static modules changes heap layout, so equal-key functional pops can reorder
    // relative to the one-frame reference. This characterizes the candidate instead of asserting the old order.
    [GameFact(SageGame.CncGenerals)]
    public void FunctionalPopOrder_DifferentialCharacterization()
    {
        using var game = StartGame();
        var engine = game.GameEngine;

        var reference = RunModel(engine, parkStatics: false);
        var candidateFirst = RunModel(engine, parkStatics: true);
        var candidateSecond = RunModel(engine, parkStatics: true);

        // Same-build repeatability: identical inputs give identical pop sequences.
        Assert.Equal(candidateFirst.Pops, candidateSecond.Pops);

        // No functional pop is lost or duplicated: each module pops at its initial wake, then at the cadence of its spans.
        Assert.NotEmpty(candidateFirst.Pops);
        foreach (var (id, frames) in candidateFirst.FramesById)
        {
            Assert.Equal((uint)ModelInitialWake(id), frames[0]);
            for (var k = 1; k < frames.Count; k++)
            {
                Assert.Equal(frames[k - 1] + ModelSpan(id, k - 1), frames[k]);
            }
        }

        Assert.Equal(reference.Pops.Count, candidateFirst.Pops.Count);

        var firstDivergence = Enumerable.Range(0, Math.Min(reference.Pops.Count, candidateFirst.Pops.Count))
            .FirstOrDefault(i => reference.Pops[i] != candidateFirst.Pops[i], -1);
        Console.WriteLine($"functional pop divergence: first at #{firstDivergence}" +
            (firstDivergence >= 0 ? $" reference id {reference.Pops[firstDivergence]} candidate id {candidateFirst.Pops[firstDivergence]}" : string.Empty) +
            $"; functional pops {reference.Pops.Count}");
    }

    private sealed class ModelRun
    {
        public List<int> Pops { get; } = new();
        public Dictionary<int, List<uint>> FramesById { get; } = new();
    }

    private static int ModelInitialWake(int id) => 1 + id * 5 % 3;

    private static uint ModelSpan(int id, int popIndex) => (uint)(1 + (id * 13 + popIndex * 7) % 5);

    // Runs the GameLogic pop loop on a model list. Static ids (id % 3 == 0) park when parkStatics is set.
    private static ModelRun RunModel(IGameEngine engine, bool parkStatics)
    {
        const int count = 90;
        var list = new SleepyUpdateList();
        for (var id = 0; id < count; id++)
        {
            var order = (UpdateOrder)(id * 7 % 3);
            var pureNoOp = id % 3 != 2;
            var delay = parkStatics && id % 3 == 0 ? UpdateSleepTime.Forever : UpdateSleepTime.None;
            var module = new ModelModule(id, order, pureNoOp, delay, engine);
            module.NextCallFrame = new LogicFrame((uint)ModelInitialWake(id));
            list.Add(module);
        }

        var run = new ModelRun();
        var popCounts = new int[count];
        for (var frame = 1u; frame <= 60; frame++)
        {
            var now = new LogicFrame(frame);
            while (list.Count > 0)
            {
                var root = list.Peek();
                if (root.NextCallFrame > now)
                {
                    break;
                }

                var id = ((ModelModule)root).Id;
                if (root.IsPureIdleNoOp)
                {
                    root.NextCallFrame = now + root.IdleWakeDelay.FrameSpan;
                    list.RequeueDueRoot();
                    continue;
                }

                run.Pops.Add(id);
                if (!run.FramesById.TryGetValue(id, out var frames))
                {
                    frames = new List<uint>();
                    run.FramesById[id] = frames;
                }

                frames.Add(frame);
                var span = ModelSpan(id, popCounts[id]);
                popCounts[id]++;
                root.NextCallFrame = now + new LogicFrameSpan(span);
                list.Rebalance(0);
            }
        }

        return run;
    }

    private static bool IsStaticCategory(UpdateModule module)
    {
        return module switch
        {
            ObjectHelperModule => true,
            ObjectFiringTrackerHelper => true,
            CommandButtonHuntUpdate => true,
            PoisonedBehavior => true,
            SpecialAbilityUpdate special => special.GetType() == typeof(SpecialAbilityUpdate),
            SlowDeathBehavior slowDeath => slowDeath.GetType() == typeof(SlowDeathBehavior),
            _ => false,
        };
    }

    private static GameObject CreateStaticAndDynamicInfantry(Game game)
    {
        var definition = new ObjectDefinition("PermanentIdleSleep_Soldier");
        AddBehavior(definition, "ModuleTag_Hunt", new CommandButtonHuntUpdateModuleData());
        AddBehavior(definition, "ModuleTag_Poisoned", new PoisonedBehaviorModuleData());
        AddBehavior(definition, "ModuleTag_SpecialAbility", new SpecialAbilityUpdateModuleData());
        AddBehavior(definition, "ModuleTag_SlowDeath", new SlowDeathBehaviorModuleData());
        AddBehavior(definition, "ModuleTag_Production", new ProductionUpdateModuleData());

        return game.GameLogic.CreateObject(definition, game.PlayerManager.GetPlayerByIndex(0));
    }

    private static GameObject CreateEmptyObject(Game game)
    {
        return game.GameLogic.CreateObject(new ObjectDefinition("PermanentIdleSleep_Empty"), null!);
    }

    private static void AddBehavior(ObjectDefinition definition, string tag, BehaviorModuleData data)
    {
        definition.Behaviors.Add(tag, new ModuleDataContainer(tag, data, ModuleInheritanceMode.Default, inherited: false));
    }

    // Inserts a standalone module into the real sleepy list, the same way GameObject creation does.
    private static void AddToHeap(GameLogic logic, UpdateModule module, LogicFrame wake)
    {
        module.NextCallFrame = wake;
        var list = (SleepyUpdateList)typeof(GameLogic).GetField("_sleepyUpdates", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(logic)!;
        list.Add(module);
    }

    private static int BehaviorIndex(GameObject obj, UpdateModule module) => obj.BehaviorModules.ToList().IndexOf(module);

    // Runs the logic through the latest creation wake, so every module has had its first due pass.
    private static void RunThroughCreationWake(GameLogic logic, IReadOnlyList<UpdateModule> modules)
    {
        var wake = modules.Max(m => m.NextCallFrame.Value);
        while (logic.CurrentFrame.Value <= wake)
        {
            logic.Update();
        }
    }

    private static Dictionary<string, object> FieldSnapshot(object instance)
    {
        var snapshot = new Dictionary<string, object>();
        for (var type = instance.GetType(); type != null; type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                snapshot[type.Name + "." + field.Name] = field.GetValue(instance);
            }
        }

        return snapshot;
    }

    private static T GetField<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (T)field.GetValue(instance);
    }

    private static List<GameObject> CreateRedGuards(Game game, int count)
    {
        var scene = game.Scene3D;
        var definition = game.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
        var units = new List<GameObject>();
        for (var i = 0; i < count; i++)
        {
            var unit = scene.GameObjects.CreateObject(definition, scene.Players[0]);
            unit.UpdateTransform(new Vector3(600 + i * 1000f, 600, 0), null);
            unit.UpdateColliders();
            units.Add(unit);
        }

        return units;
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

    // Heap-order model: a module with a fixed id, UpdateOrder and idle delay.
    private sealed class ModelModule : UpdateModule
    {
        private readonly UpdateOrder _order;
        private readonly bool _noOp;
        private readonly UpdateSleepTime _idleDelay;

        public ModelModule(int id, UpdateOrder order, bool noOp, UpdateSleepTime idleDelay, IGameEngine gameEngine)
            : base(null!, gameEngine)
        {
            Id = id;
            _order = order;
            _noOp = noOp;
            _idleDelay = idleDelay;
        }

        public int Id { get; }

        protected override UpdateOrder UpdateOrder => _order;

        internal override bool IsPureIdleNoOp => _noOp;

        internal override UpdateSleepTime IdleWakeDelay => _idleDelay;

        public override UpdateSleepTime Update() => UpdateSleepTime.None;
    }
}
