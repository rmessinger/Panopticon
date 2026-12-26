using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Checks that AutoFindHealingUpdate sleeps until its countdown resets, and that the countdown derived from the
/// sleeping module matches the per-frame countdown the old module stored on every frame.
/// </summary>
public sealed class AutoFindHealingSleepTests : MockedGameTest
{
    private const string AutoFindTag = "ModuleTag_AutoFindHealing";
    private const uint ScanRate = 5;
    private const uint CreatedAt = 2;

    [Fact]
    public void EnabledObject_CountdownMatchesPerFrameReference_AtEveryBoundary()
    {
        var logic = ZeroHour.GameLogic;
        Advance(ZeroHour, (int)CreatedAt);
        var module = CreateAutoFind(ZeroHour).BehaviorModules.OfType<AutoFindHealingUpdate>().Single();

        for (var boundary = CreatedAt; boundary <= 200; boundary++)
        {
            while (logic.CurrentFrame.Value < boundary)
            {
                logic.Update();
            }

            Assert.Equal(ReferenceCountdown(boundary, _ => true), module.CountdownAfterFrame(boundary).Value);
        }
    }

    [Fact]
    public void SleepingCountdown_RunsOnlyOnResetFrames_AtScanRatePlusOneCadence()
    {
        var logic = ZeroHour.GameLogic;
        Advance(ZeroHour, (int)CreatedAt);
        var module = CreateAutoFind(ZeroHour).BehaviorModules.OfType<AutoFindHealingUpdate>().Single();

        var runs = new List<uint>();
        for (var step = 0; step < 29; step++)
        {
            var now = logic.CurrentFrame;
            var due = module.NextCallFrame == now;
            logic.Update();

            if (due)
            {
                runs.Add(now.Value);
                Assert.Equal(now + new LogicFrameSpan(ScanRate + 1), module.NextCallFrame);
            }
            else
            {
                Assert.True(module.NextCallFrame >= logic.CurrentFrame);
            }
        }

        // First run on creation, then a reset every ScanRate + 1 frames.
        Assert.Equal(new uint[] { 2, 8, 14, 20, 26 }, runs.ToArray());
    }

    [Fact]
    public void SaveAndLoadMidCountdown_ContinuesLikeUninterruptedReference()
    {
        var control = ZeroHour;
        var restored = new TestGame(SageGame.CncGeneralsZeroHour);
        Advance(control, (int)CreatedAt);
        Advance(restored, (int)CreatedAt);
        var controlObject = CreateAutoFind(control);
        var controlModule = controlObject.BehaviorModules.OfType<AutoFindHealingUpdate>().Single();
        var restoredObject = CreateAutoFind(restored);

        // Frame 6 sits inside a countdown, so the save lands between two resets.
        Advance(control, 4);
        Advance(restored, 4);
        Assert.Equal(6u, control.GameLogic.CurrentFrame.Value);

        var saved = SaveObject(control, controlObject);
        LoadObject(restored, restoredObject, saved);
        var restoredModule = restoredObject.BehaviorModules.OfType<AutoFindHealingUpdate>().Single();
        Assert.Equal(ReferenceCountdown(6, _ => true), GetField<LogicFrameSpan>(restoredModule, "_framesUntilNextScan").Value);

        for (var boundary = 7u; boundary <= 40; boundary++)
        {
            control.GameLogic.Update();
            restored.GameLogic.Update();

            var expected = ReferenceCountdown(boundary, _ => true);
            Assert.Equal(expected, controlModule.CountdownAfterFrame(boundary).Value);
            Assert.Equal(expected, restoredModule.CountdownAfterFrame(boundary).Value);
            Assert.Equal(controlModule.NextCallFrame, restoredModule.NextCallFrame);
        }
    }

    [Fact]
    public void DisabledFrames_AreNotCounted_AtEveryBoundaryAfterUnDisable()
    {
        const uint disableAt = 6;
        const uint enableAt = 11;
        var logic = ZeroHour.GameLogic;
        Advance(ZeroHour, (int)CreatedAt);
        var obj = CreateAutoFind(ZeroHour);
        var module = obj.BehaviorModules.OfType<AutoFindHealingUpdate>().Single();

        for (var boundary = CreatedAt; boundary <= 60; boundary++)
        {
            Assert.Equal(boundary, logic.CurrentFrame.Value);
            if (boundary == disableAt)
            {
                obj.Disable(DisabledType.Held, LogicFrame.MaxValue);
            }

            if (boundary == enableAt)
            {
                obj.UnDisable(DisabledType.Held);
            }

            Assert.Equal(ReferenceCountdown(boundary, f => f < disableAt || f >= enableAt), module.CountdownAfterFrame(boundary).Value);
            logic.Update();
        }
    }

    [Fact]
    public void PersistedBytes_HoldReferenceValue_AtSleepingBoundary()
    {
        // Boundary 11 sits asleep after the reset on frame 8. The per-frame countdown there is 3.
        const uint boundary = 11;
        var control = ZeroHour;
        var restored = new TestGame(SageGame.CncGeneralsZeroHour);
        Advance(control, (int)CreatedAt);
        Advance(restored, (int)CreatedAt);
        var controlObject = CreateAutoFind(control);
        var restoredObject = CreateAutoFind(restored);
        Advance(control, (int)(boundary - CreatedAt));
        Advance(restored, (int)(boundary - CreatedAt));

        var saved = SaveObject(control, controlObject);
        LoadObject(restored, restoredObject, saved);

        var restoredModule = restoredObject.BehaviorModules.OfType<AutoFindHealingUpdate>().Single();
        Assert.Equal(ReferenceCountdown(boundary, _ => true), GetField<LogicFrameSpan>(restoredModule, "_framesUntilNextScan").Value);
        Assert.Equal(3u, GetField<LogicFrameSpan>(restoredModule, "_framesUntilNextScan").Value);
    }

    // The per-frame countdown at a boundary: the field starts at zero, and every enabled frame in [CreatedAt, boundary) steps it.
    private static uint ReferenceCountdown(uint boundary, Func<uint, bool> enabledAt)
    {
        var value = 0u;
        for (var frame = CreatedAt; frame < boundary; frame++)
        {
            if (enabledAt(frame))
            {
                value = value == 0 ? ScanRate : value - 1;
            }
        }

        return value;
    }

    private static GameObject CreateAutoFind(TestGame game)
    {
        var definition = new ObjectDefinition("AutoFindHealing_Unit");
        var data = new AutoFindHealingUpdateModuleData();
        SetProperty(data, nameof(AutoFindHealingUpdateModuleData.ScanRate), new LogicFrameSpan(ScanRate));
        definition.Behaviors.Add(AutoFindTag, new ModuleDataContainer(AutoFindTag, data, ModuleInheritanceMode.Default, inherited: false));

        var owner = game.PlayerManager.GetPlayerByIndex(0);
        return game.GameLogic.CreateObject(definition, owner);
    }

    private static void SetProperty(object instance, string name, object value)
    {
        instance.GetType()
            .GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(instance, value);
    }

    private static T GetField<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (T)field.GetValue(instance)!;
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
