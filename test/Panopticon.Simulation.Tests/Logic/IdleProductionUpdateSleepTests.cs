using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Checks that an idle ProductionUpdate sleeps Forever, and that each input that ends the idle state wakes it
/// for the frame on which the per-frame module would have run.
/// </summary>
public sealed class IdleProductionUpdateSleepTests : MockedGameTest
{
    private const uint UnitBuildTimeFrames = 3;
    private const string ProductionTag = "ModuleTag_Production";
    private const string ExitTag = "ModuleTag_Exit";

    [Fact]
    public void IdleProducer_SleepsForever_AfterFirstPass_WithoutReevaluation()
    {
        var logic = ZeroHour.GameLogic;
        var producer = CreateProducer(ZeroHour);
        var production = producer.ProductionUpdate!;

        // Created objects first wake at frame 1, so the first idle pass happens on the second Update.
        Advance(ZeroHour, 2);
        Assert.True(production.IsPureIdleNoOp);
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);
        var firstPass = production.LastIdleSleepFrame;

        for (var step = 0; step < 10; step++)
        {
            logic.Update();
            Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);
            Assert.True(production.IndexInLogic >= 0);
        }

        // No idle pass ran while asleep, so the record of the last pass did not move.
        Assert.Equal(firstPass, production.LastIdleSleepFrame);
    }

    // SpawnPayload is not listed: it inserts at index 1, which throws on an empty queue (pre-existing), so an idle module cannot receive it.
    [Theory]
    [InlineData("QueueProduction")]
    [InlineData("Spawn")]
    [InlineData("QueueUpgrade")]
    public void Input_AtFrameBoundary_WakesSleepingProducer_AndTurnRunsOnThatFrame(string input)
    {
        var logic = ZeroHour.GameLogic;
        var producer = CreateProducer(ZeroHour);
        var production = producer.ProductionUpdate!;
        Advance(ZeroHour, 3);
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);

        var now = logic.CurrentFrame;
        ApplyInput(production, input);
        Assert.Equal(now, production.NextCallFrame);

        // The flag is only set by Update(), so it proves the queue was processed on this frame.
        logic.Update();
        Assert.True(producer.ModelConditionFlags.Get(ModelConditionFlag.ActivelyConstructing));
        Assert.Equal(now + LogicFrameSpan.One, production.NextCallFrame);
    }

    [Fact]
    public void Input_AfterTurnOnSameFrame_WakesNextFrame()
    {
        var logic = ZeroHour.GameLogic;
        var producer = CreateProducer(ZeroHour);
        var production = producer.ProductionUpdate!;
        Advance(ZeroHour, 3);

        // Models an input issued after the module's idle pass on the current frame.
        var now = logic.CurrentFrame;
        production.LastIdleSleepFrame = now;
        production.QueueProduction(CreateUnitDefinition("IdleProduction_SameFrameUnit"));
        Assert.Equal(now + LogicFrameSpan.One, production.NextCallFrame);
    }

    [Fact]
    public void Input_AfterTurnOnEarlierFrame_WakesCurrentFrame()
    {
        var logic = ZeroHour.GameLogic;
        var producer = CreateProducer(ZeroHour);
        var production = producer.ProductionUpdate!;
        Advance(ZeroHour, 3);

        // The module slept on the previous frame, so its turn for this frame is still pending.
        var now = logic.CurrentFrame;
        production.LastIdleSleepFrame = new LogicFrame(now.Value - 1);
        production.QueueProduction(CreateUnitDefinition("IdleProduction_EarlierFrameUnit"));
        Assert.Equal(now, production.NextCallFrame);
    }

    [Fact]
    public void CloseDoor_FromOutsideUpdate_WakesSleepingProducer_AndDoorClosesOnSchedule()
    {
        var logic = ZeroHour.GameLogic;
        var data = new ProductionUpdateModuleData();
        SetProperty(data, nameof(ProductionUpdateModuleData.DoorCloseTime), new LogicFrameSpan(2));
        var producer = CreateProducer(ZeroHour, data);
        var production = producer.ProductionUpdate!;
        Advance(ZeroHour, 3);
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);

        var now = logic.CurrentFrame;
        production.CloseDoor(0);
        Assert.Equal(now, production.NextCallFrame);
        Assert.True(producer.ModelConditionFlags.Get(ModelConditionFlag.Door1Closing));

        // Closing lasts DoorCloseTime frames: awake through the closing window, then Closed on the end frame.
        logic.Update();
        Assert.Equal(now + LogicFrameSpan.One, production.NextCallFrame);
        logic.Update();
        Assert.Equal(now + new LogicFrameSpan(2), production.NextCallFrame);
        Assert.True(producer.ModelConditionFlags.Get(ModelConditionFlag.Door1Closing));

        logic.Update();
        Assert.False(producer.ModelConditionFlags.Get(ModelConditionFlag.Door1Closing));
        Assert.Equal(now + new LogicFrameSpan(3), production.NextCallFrame);

        logic.Update();
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);
    }

    [Fact]
    public void CloseDoor_FromInsideUpdate_DoesNotAwakenItself()
    {
        var logic = ZeroHour.GameLogic;
        var producer = CreateProducer(ZeroHour);
        var production = producer.ProductionUpdate!;
        Advance(ZeroHour, 3);

        // WaitingOpen expires on this frame, so Update() closes the door itself.
        var now = logic.CurrentFrame;
        SetDoorState(production, "WaitingOpen", now.Value);
        logic.AwakenUpdateModule(producer, production, now);

        logic.Update();
        Assert.True(producer.ModelConditionFlags.Get(ModelConditionFlag.Door1Closing));

        // The module stays awake on the frame after the door started closing, from its own return value.
        Assert.Equal(now + LogicFrameSpan.One, production.NextCallFrame);

        logic.Update();
        Assert.False(producer.ModelConditionFlags.Get(ModelConditionFlag.Door1Closing));
    }

    [Fact]
    public void ActivelyConstructingSetByDozer_WakesSleepingProducer_AndIsClearedOnThatFrame()
    {
        var logic = ZeroHour.GameLogic;
        var producer = CreateProducer(ZeroHour);
        var production = producer.ProductionUpdate!;
        Advance(ZeroHour, 3);
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);

        // DozerAndWorkerState sets the flag and then makes the same wake call. The dozer itself is not constructed here.
        var now = logic.CurrentFrame;
        producer.ModelConditionFlags.Set(ModelConditionFlag.ActivelyConstructing, true);
        production.WakeForInputChange();
        Assert.Equal(now, production.NextCallFrame);

        logic.Update();
        Assert.False(producer.ModelConditionFlags.Get(ModelConditionFlag.ActivelyConstructing));
        Assert.Equal(now + LogicFrameSpan.One, production.NextCallFrame);

        logic.Update();
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);
    }

    [Fact]
    public void SleepingProducer_SaveAndLoad_StaysAsleep_AndWakesOnInput()
    {
        var control = ZeroHour;
        var restored = new TestGame(SageGame.CncGeneralsZeroHour);
        var controlProducer = CreateProducer(control);
        var restoredProducer = CreateProducer(restored);
        Advance(control, 3);
        Advance(restored, 3);
        Assert.Equal(UpdateSleepTime.SleepForever, controlProducer.ProductionUpdate!.NextCallFrame.Value);

        var saved = SaveObject(control, controlProducer);
        LoadObject(restored, restoredProducer, saved);

        var production = restoredProducer.ProductionUpdate!;
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);
        Assert.True(production.IndexInLogic >= 0);

        Advance(restored, 2);
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);

        var now = restored.GameLogic.CurrentFrame;
        production.QueueProduction(CreateUnitDefinition("IdleProduction_RestoredUnit"));
        Assert.Equal(now, production.NextCallFrame);
        restored.GameLogic.Update();
        Assert.True(restoredProducer.ModelConditionFlags.Get(ModelConditionFlag.ActivelyConstructing));
    }

    [Fact]
    public void ProducerSavedWhileProducing_LoadsAwake_AndFinishes()
    {
        var control = ZeroHour;
        var restored = new TestGame(SageGame.CncGeneralsZeroHour);
        var controlProducer = CreateProducer(control);
        var restoredProducer = CreateProducer(restored);
        Advance(control, 1);
        // Load resolves the queued unit by name in the asset store, so both games register it.
        var savedUnit = CreateUnitDefinition("IdleProduction_SavedUnit");
        control.AssetStore.ObjectDefinitions.Add(savedUnit);
        restored.AssetStore.ObjectDefinitions.Add(CreateUnitDefinition("IdleProduction_SavedUnit"));
        controlProducer.ProductionUpdate!.QueueProduction(savedUnit);
        Advance(control, 1);
        Assert.False(controlProducer.ProductionUpdate!.IsPureIdleNoOp);

        // The restored game sits on the checkpoint frame before the load, as the control does.
        Advance(restored, 2);

        var saved = SaveObject(control, controlProducer);
        LoadObject(restored, restoredProducer, saved);

        var production = restoredProducer.ProductionUpdate!;
        Assert.Equal(controlProducer.ProductionUpdate!.NextCallFrame, production.NextCallFrame);
        Assert.NotEqual(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);

        for (var step = 0; step < 50 && production.ProductionQueue.Count > 0; step++)
        {
            restored.GameLogic.Update();
        }

        Assert.Empty(production.ProductionQueue);
    }

    [Fact]
    public void CancelLastJob_RunsOnce_ThenSleepsForever()
    {
        var logic = ZeroHour.GameLogic;
        var producer = CreateProducer(ZeroHour);
        var production = producer.ProductionUpdate!;
        Advance(ZeroHour, 3);

        production.QueueProduction(CreateUnitDefinition("IdleProduction_CancelledUnit"));
        logic.Update();
        Assert.True(producer.ModelConditionFlags.Get(ModelConditionFlag.ActivelyConstructing));

        production.CancelProduction(0);
        Assert.Empty(production.ProductionQueue);

        // The flag is still set, so the next pass is a full Update that clears it. The pass after that is the idle pass.
        logic.Update();
        Assert.False(producer.ModelConditionFlags.Get(ModelConditionFlag.ActivelyConstructing));
        Assert.NotEqual(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);

        logic.Update();
        Assert.Equal(UpdateSleepTime.SleepForever, production.NextCallFrame.Value);
    }

    [Fact]
    public void QueuedUnit_CompletesOnSameFrames_AsPerFrameWake()
    {
        var control = ZeroHour;
        var reference = new TestGame(SageGame.CncGeneralsZeroHour);
        var controlProducer = CreateProducer(control);
        var referenceProducer = CreateProducer(reference);
        Advance(control, 3);
        Advance(reference, 3);

        var controlUnit = CreateUnitDefinition("IdleProduction_TimedUnit");
        var referenceUnit = CreateUnitDefinition("IdleProduction_TimedUnit");
        controlProducer.ProductionUpdate!.QueueProduction(controlUnit);
        referenceProducer.ProductionUpdate!.QueueProduction(referenceUnit);

        var controlTrace = new List<(uint Frame, int Queue, bool Constructing, int Owned)>();
        var referenceTrace = new List<(uint Frame, int Queue, bool Constructing, int Owned)>();
        var ownedBefore = Snapshot(control, controlProducer).Owned;
        for (var step = 0; step < 12; step++)
        {
            // The reference wakes the module on every frame, which is the old per-frame schedule.
            var referenceModule = referenceProducer.ProductionUpdate!;
            reference.GameLogic.AwakenUpdateModule(referenceProducer, referenceModule, reference.GameLogic.CurrentFrame);

            control.GameLogic.Update();
            reference.GameLogic.Update();

            controlTrace.Add(Snapshot(control, controlProducer));
            referenceTrace.Add(Snapshot(reference, referenceProducer));
        }

        Assert.Equal(referenceTrace, controlTrace);
        Assert.Contains(controlTrace, s => s.Queue == 0);
        Assert.True(controlTrace[^1].Owned > ownedBefore);
    }

    private static (uint Frame, int Queue, bool Constructing, int Owned) Snapshot(TestGame game, GameObject producer)
    {
        return (
            game.GameLogic.CurrentFrame.Value,
            producer.ProductionUpdate!.ProductionQueue.Count,
            producer.ModelConditionFlags.Get(ModelConditionFlag.ActivelyConstructing),
            game.PlayerManager.GetPlayerByIndex(0).OwnedObjects.Count);
    }

    private static void ApplyInput(ProductionUpdate production, string input)
    {
        switch (input)
        {
            case "QueueProduction":
                production.QueueProduction(CreateUnitDefinition("IdleProduction_Unit"));
                break;
            case "Spawn":
                production.Spawn(CreateUnitDefinition("IdleProduction_SpawnUnit"));
                break;
            case "SpawnPayload":
                production.SpawnPayload(CreateUnitDefinition("IdleProduction_PayloadUnit"), new LogicFrameSpan(UnitBuildTimeFrames));
                break;
            case "QueueUpgrade":
                production.QueueUpgrade(CreateUpgradeTemplate("IdleProduction_Upgrade"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(input), input, null);
        }
    }

    private static GameObject CreateProducer(TestGame game, ProductionUpdateModuleData? data = null)
    {
        var definition = new ObjectDefinition("IdleProduction_Producer");
        definition.Behaviors.Add(ProductionTag, new ModuleDataContainer(ProductionTag, data ?? new ProductionUpdateModuleData(), ModuleInheritanceMode.Default, inherited: false));

        var exitData = new DefaultProductionExitUpdateModuleData();
        SetProperty(exitData, nameof(DefaultProductionExitUpdateModuleData.UnitCreatePoint), new Vector3(10, 0, 0));
        SetProperty(exitData, nameof(DefaultProductionExitUpdateModuleData.NaturalRallyPoint), new Vector3(20, 0, 0));
        definition.Behaviors.Add(ExitTag, new ModuleDataContainer(ExitTag, exitData, ModuleInheritanceMode.Default, inherited: false));

        var owner = game.PlayerManager.GetPlayerByIndex(0);
        return game.GameLogic.CreateObject(definition, owner);
    }

    private static ObjectDefinition CreateUnitDefinition(string name)
    {
        var definition = new ObjectDefinition(name);
        SetProperty(definition, nameof(ObjectDefinition.BuildTime), new LogicFrameSpan(UnitBuildTimeFrames));
        return definition;
    }

    private static UpgradeTemplate CreateUpgradeTemplate(string name)
    {
        var template = new UpgradeTemplate();
        typeof(BaseAsset)
            .GetMethod("SetNameAndInstanceId", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(template, ["Upgrade", name]);
        SetProperty(template, nameof(UpgradeTemplate.BuildTime), new LogicFrameSpan(2));
        SetProperty(template, nameof(UpgradeTemplate.Type), UpgradeType.Object);
        return template;
    }

    // Writes the private door state used by Update(). Closed resets the door status.
    private static void SetDoorState(ProductionUpdate production, string stateName, uint endFrame)
    {
        var doorStateType = typeof(ProductionUpdate).GetNestedType("DoorState", BindingFlags.NonPublic)!;
        var state = System.Enum.Parse(doorStateType, stateName);
        typeof(ProductionUpdate)
            .GetMethod("SetDoorStateEndFrame", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(production, [state, new LogicFrame(endFrame)]);
    }

    private static void SetProperty(object instance, string name, object value)
    {
        instance.GetType()
            .GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(instance, value);
    }

    private static void Advance(TestGame game, int frames)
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
}
