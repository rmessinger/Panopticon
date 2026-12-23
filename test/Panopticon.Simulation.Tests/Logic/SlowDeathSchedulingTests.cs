using System.IO;
using System.Linq;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Checks that exact base SlowDeathBehavior modules park while alive, wake for the next logic tick on OnDie,
/// and keep their dying timeline free of drift.
/// </summary>
public sealed class SlowDeathSchedulingTests : MockedGameTest
{
    private const string SlowDeathTag = "ModuleTag_SlowDeath";

    [Fact]
    public void IdleBase_ParksForever_AfterFirstPass()
    {
        var obj = CreateObject(SlowDeathTag, new SlowDeathBehaviorModuleData());
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var logic = ZeroHour.GameLogic;

        Assert.True(slowDeath.IsPureIdleNoOp);
        Assert.Equal(UpdateSleepTime.SleepForever, slowDeath.IdleWakeDelay.FrameSpan.Value);

        // Created objects first wake at frame 1, so the first pass parks the module.
        logic.Update();
        logic.Update();
        Assert.Equal(UpdateSleepTime.SleepForever, slowDeath.NextCallFrame.Value);

        for (var step = 0; step < 5; step++)
        {
            logic.Update();
            Assert.Equal(UpdateSleepTime.SleepForever, slowDeath.NextCallFrame.Value);
        }
    }

    [Fact]
    public void OnDie_SetsDyingAndInitialSynchronously_WakesForNextTick()
    {
        var obj = CreateObject(SlowDeathTag, new SlowDeathBehaviorModuleData());
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var logic = ZeroHour.GameLogic;
        Advance(2);

        var now = logic.CurrentFrame;
        slowDeath.OnDie(new DamageInfoInput());

        // Synchronous: dying state and the Initial phase are set before any tick runs.
        Assert.Equal(now, logic.CurrentFrame);
        Assert.True(obj.ModelConditionFlags.Get(ModelConditionFlag.Dying));
        Assert.Equal((SlowDeathPhase?)SlowDeathPhase.Initial, Field<SlowDeathPhase?>(slowDeath, "_phase"));
        Assert.False(slowDeath.IsPureIdleNoOp);

        // Parked at Forever, the wake is exactly one frame after the OnDie frame.
        Assert.Equal(now + new LogicFrameSpan(1), slowDeath.NextCallFrame);
    }

    [Fact]
    public void ZeroDelay_DestructionNoLaterThanNextTick()
    {
        var obj = CreateObject(SlowDeathTag, new SlowDeathBehaviorModuleData());
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var logic = ZeroHour.GameLogic;
        Advance(2);

        slowDeath.OnDie(new DamageInfoInput());

        // The tick at the OnDie frame does not process the module: its wake is the following frame.
        logic.Update();
        Assert.False(obj.IsDestroyed);

        // The tick at N+1 runs the module, which destroys the object.
        logic.Update();
        Assert.True(obj.IsDestroyed);
    }

    [Fact]
    public void NonzeroTimes_DoNotDrift_AndDestroyOnScheduledFrame()
    {
        var data = new SlowDeathBehaviorModuleData();
        data.DestructionDelay = new LogicFrameSpan(10);
        SetPrivate(data, "SinkDelay", new LogicFrameSpan(4));
        SetPrivate(data, "SinkRate", 0.5f);

        var obj = CreateObject(SlowDeathTag, data);
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var logic = ZeroHour.GameLogic;
        Advance(2);

        var now = logic.CurrentFrame.Value;
        slowDeath.OnDie(new DamageInfoInput());

        Assert.Equal(now + 5, Field<LogicFrame>(slowDeath, "_midpointTime").Value);
        Assert.Equal(now + 10, Field<LogicFrame>(slowDeath, "_destructionTime").Value);
        Assert.Equal(now + 4, Field<LogicFrame>(slowDeath, "_sinkStartTime").Value);

        for (var frame = now; frame < now + 10; frame++)
        {
            Assert.Equal(frame, logic.CurrentFrame.Value);
            var offsetBefore = obj.VerticalOffset;

            logic.Update();

            Assert.Equal(frame >= now + 5, Field<bool>(slowDeath, "_passedMidpoint"));
            Assert.Equal(frame >= now + 4 ? -0.5f : 0f, obj.VerticalOffset - offsetBefore);
            Assert.True(obj.ModelConditionFlags.Get(ModelConditionFlag.Dying));
            Assert.False(obj.IsDestroyed);

            // Active dying updates run each frame, so the wake is always the next frame.
            if (frame >= now + 1)
            {
                Assert.Equal(logic.CurrentFrame, slowDeath.NextCallFrame);
            }
        }

        // Destruction is processed on its scheduled frame, not later.
        Assert.Equal(now + 10, logic.CurrentFrame.Value);
        logic.Update();
        Assert.True(obj.IsDestroyed);
    }

    [Fact]
    public void KeepCorpse_NeverSinksOrDestroys()
    {
        var data = new SlowDeathBehaviorModuleData();
        data.DestructionDelay = new LogicFrameSpan(10);
        SetPrivate(data, "SinkDelay", new LogicFrameSpan(4));
        SetPrivate(data, "SinkRate", 0.5f);

        var obj = CreateObject(SlowDeathTag, data);
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        slowDeath.KeepCorpse = true;
        Advance(2);

        slowDeath.OnDie(new DamageInfoInput());
        Advance(30);

        Assert.True(Field<bool>(slowDeath, "_passedMidpoint"));
        Assert.True(obj.ModelConditionFlags.Get(ModelConditionFlag.Dying));
        Assert.Equal(0f, obj.VerticalOffset);
        Assert.False(obj.IsDestroyed);
    }

    [Fact]
    public void ActiveDeath_ResumesOneFrameUpdates()
    {
        var data = new SlowDeathBehaviorModuleData();
        data.DestructionDelay = new LogicFrameSpan(20);
        var obj = CreateObject(SlowDeathTag, data);
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var logic = ZeroHour.GameLogic;
        Advance(2);

        slowDeath.OnDie(new DamageInfoInput());
        for (var step = 0; step < 4; step++)
        {
            logic.Update();
            Assert.False(slowDeath.IsPureIdleNoOp);
            Assert.Equal(logic.CurrentFrame, slowDeath.NextCallFrame);
        }
    }

    [Fact]
    public void JetAndHelicopter_StayOneFrame_NotParked()
    {
        var logic = ZeroHour.GameLogic;

        var jetObj = CreateObject("ModuleTag_Jet", new JetSlowDeathBehaviorModuleData());
        var jet = jetObj.BehaviorModules.OfType<JetSlowDeathBehavior>().Single();
        var heliObj = CreateObject("ModuleTag_Helicopter", new HelicopterSlowDeathBehaviorModuleData());
        var heli = heliObj.BehaviorModules.OfType<HelicopterSlowDeathBehavior>().Single();

        Advance(2);

        Assert.False(jet.IsPureIdleNoOp);
        Assert.False(heli.IsPureIdleNoOp);
        Assert.Equal(logic.CurrentFrame, jet.NextCallFrame);
        Assert.Equal(logic.CurrentFrame, heli.NextCallFrame);
    }

    [Fact]
    public void Production_RemainsOneFrame()
    {
        var obj = CreateObject("ModuleTag_Production", new ProductionUpdateModuleData());
        var production = obj.BehaviorModules.OfType<ProductionUpdate>().Single();
        var logic = ZeroHour.GameLogic;

        Advance(2);

        Assert.True(production.IsPureIdleNoOp);
        Assert.Equal(logic.CurrentFrame, production.NextCallFrame);
    }

    [Fact]
    public void LoadedNearWake_RunsOnce_ThenParks()
    {
        var obj = CreateObject(SlowDeathTag, new SlowDeathBehaviorModuleData());
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var logic = ZeroHour.GameLogic;
        Advance(3);

        var now = logic.CurrentFrame;
        SetWakeInHeap(logic, slowDeath, now + new LogicFrameSpan(1));

        logic.Update();
        Assert.Equal(now + new LogicFrameSpan(1), slowDeath.NextCallFrame);

        logic.Update();
        Assert.Equal(UpdateSleepTime.SleepForever, slowDeath.NextCallFrame.Value);
        Assert.True(slowDeath.IsPureIdleNoOp);
    }

    [Fact]
    public void LoadedPastWake_RunsOnce_ThenParks()
    {
        var obj = CreateObject(SlowDeathTag, new SlowDeathBehaviorModuleData());
        var slowDeath = obj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var logic = ZeroHour.GameLogic;
        Advance(3);

        var now = logic.CurrentFrame;
        SetWakeInHeap(logic, slowDeath, new LogicFrame(now.Value - 1));

        logic.Update();
        Assert.Equal(UpdateSleepTime.SleepForever, slowDeath.NextCallFrame.Value);
        Assert.True(slowDeath.IndexInLogic >= 0);
    }

    // Control run and restored run share the same frame and object layout. The control keeps
    // dying while the restored copy is loaded from real StateWriter/StateReader bytes at the checkpoint.
    [Theory]
    [InlineData(4)]  // Before midpoint: midpoint at +10, sink at +14, destruction at +20.
    [InlineData(11)] // After midpoint, before sink.
    [InlineData(16)] // During sink, before destruction.
    public void SaveDuringSlowDeath_RestoresDyingState(int framesAfterOnDie)
    {
        const int destructionDelay = 20;
        var data = new SlowDeathBehaviorModuleData();
        data.DestructionDelay = new LogicFrameSpan(destructionDelay);
        SetPrivate(data, "SinkDelay", new LogicFrameSpan(14));
        SetPrivate(data, "SinkRate", 0.5f);

        var control = ZeroHour;
        var restored = new TestGame(SageGame.CncGeneralsZeroHour);
        var controlObj = CreateSlowDeathObjectIn(control, data);
        var restoredObj = CreateSlowDeathObjectIn(restored, data);
        var controlModule = controlObj.BehaviorModules.OfType<SlowDeathBehavior>().Single();
        var restoredModule = restoredObj.BehaviorModules.OfType<SlowDeathBehavior>().Single();

        AdvanceGame(control, 2);
        AdvanceGame(restored, 2);

        controlModule.OnDie(new DamageInfoInput());
        var onDieFrame = control.GameLogic.CurrentFrame.Value;
        AdvanceGame(control, framesAfterOnDie);
        var checkpointFrame = control.GameLogic.CurrentFrame.Value;
        var saved = SaveObject(control, controlObj);

        AdvanceGame(restored, framesAfterOnDie);
        Assert.Equal(checkpointFrame, restored.GameLogic.CurrentFrame.Value);
        LoadObject(restored, restoredObj, saved);

        // The restored module must match the control's dying state, absolute timers and wake frame.
        Assert.True(restoredObj.ModelConditionFlags.Get(ModelConditionFlag.Dying));
        Assert.False(restoredModule.IsPureIdleNoOp);
        Assert.Equal(Field<SlowDeathPhase?>(controlModule, "_phase"), Field<SlowDeathPhase?>(restoredModule, "_phase"));
        Assert.Equal(Field<bool>(controlModule, "_passedMidpoint"), Field<bool>(restoredModule, "_passedMidpoint"));
        Assert.Equal(Field<LogicFrame>(controlModule, "_midpointTime").Value, Field<LogicFrame>(restoredModule, "_midpointTime").Value);
        Assert.Equal(Field<LogicFrame>(controlModule, "_sinkStartTime").Value, Field<LogicFrame>(restoredModule, "_sinkStartTime").Value);
        Assert.Equal(onDieFrame + destructionDelay, Field<LogicFrame>(restoredModule, "_destructionTime").Value);
        Assert.Equal(controlModule.NextCallFrame.Value, restoredModule.NextCallFrame.Value);

        // Step both runs in lockstep. Destruction must land on the absolute frame in both.
        uint controlDestroyedAt = uint.MaxValue;
        uint restoredDestroyedAt = uint.MaxValue;
        for (var step = 0; step < destructionDelay + 5; step++)
        {
            var frame = control.GameLogic.CurrentFrame.Value;
            Assert.Equal(frame, restored.GameLogic.CurrentFrame.Value);

            var controlBefore = controlObj.VerticalOffset;
            var restoredBefore = restoredObj.VerticalOffset;

            control.GameLogic.Update();
            restored.GameLogic.Update();

            Assert.Equal(controlObj.VerticalOffset - controlBefore, restoredObj.VerticalOffset - restoredBefore);
            Assert.Equal(controlObj.IsDestroyed, restoredObj.IsDestroyed);

            if (controlObj.IsDestroyed && controlDestroyedAt == uint.MaxValue)
            {
                controlDestroyedAt = frame;
            }

            if (restoredObj.IsDestroyed && restoredDestroyedAt == uint.MaxValue)
            {
                restoredDestroyedAt = frame;
            }
        }

        Assert.True(restoredObj.IsDestroyed);
        Assert.Equal(onDieFrame + destructionDelay, controlDestroyedAt);
        Assert.Equal(controlDestroyedAt, restoredDestroyedAt);
    }

    private static GameObject CreateSlowDeathObjectIn(TestGame game, BehaviorModuleData data)
    {
        var definition = new ObjectDefinition("SlowDeathScheduling_Unit");
        definition.Behaviors.Add(SlowDeathTag, new ModuleDataContainer(SlowDeathTag, data, ModuleInheritanceMode.Default, inherited: false));
        var owner = game.PlayerManager.GetPlayerByIndex(0);
        return game.GameLogic.CreateObject(definition, owner);
    }

    private static void AdvanceGame(TestGame game, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            game.GameLogic.Update();
        }
    }

    private static byte[] SaveObject(TestGame game, GameObject gameObject)
    {
        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, game))
        {
            writer.PersistObject(gameObject, "Object");
        }

        return stream.ToArray();
    }

    private static void LoadObject(TestGame game, GameObject gameObject, byte[] bytes)
    {
        using (var reader = new StateReader(new MemoryStream(bytes), game))
        {
            reader.PersistObject(gameObject, "Object");
        }

        // GameLogic.Persist remakes the sleepy heap after restoring objects; mirror that step here.
        var list = (SleepyUpdateList)typeof(GameLogic).GetField("_sleepyUpdates", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(game.GameLogic)!;
        list.Remake();
    }

    private GameObject CreateObject(string tag, BehaviorModuleData data)
    {
        var definition = new ObjectDefinition("SlowDeathScheduling_Unit");
        definition.Behaviors.Add(tag, new ModuleDataContainer(tag, data, ModuleInheritanceMode.Default, inherited: false));
        var owner = ZeroHour.PlayerManager.GetPlayerByIndex(0);
        return ZeroHour.GameLogic.CreateObject(definition, owner);
    }

    private void Advance(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            ZeroHour.GameLogic.Update();
        }
    }

    // Writes a wake frame the way a loaded save does, then restores heap order.
    private static void SetWakeInHeap(GameLogic logic, UpdateModule module, LogicFrame wake)
    {
        module.NextCallFrame = wake;
        var list = (SleepyUpdateList)typeof(GameLogic).GetField("_sleepyUpdates", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(logic)!;
        list.Rebalance(module.IndexInLogic);
    }

    private static void SetPrivate(object instance, string name, object value)
    {
        var property = instance.GetType().GetProperty(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!;
        property.SetValue(instance, value);
    }

    private static T Field<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (T)field.GetValue(instance)!;
    }
}
