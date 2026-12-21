using System.Linq;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Checks the idle elision markers of the infantry update modules against real module instances and their state.
/// </summary>
public sealed class InfantryIdleElisionTests : MockedGameTest
{
    [Fact]
    public void Hunt_AndPoisoned_AreAlwaysElidable()
    {
        var infantry = CreateInfantry();

        Assert.True(Module<CommandButtonHuntUpdate>(infantry).IsPureIdleNoOp);
        Assert.True(Module<PoisonedBehavior>(infantry).IsPureIdleNoOp);
    }

    [Fact]
    public void SpecialAbility_ExactBaseElidable_DerivedNever()
    {
        var infantry = CreateInfantry();

        Assert.True(Module<SpecialAbilityUpdate>(infantry).IsPureIdleNoOp);

        var derived = new DerivedSpecialAbilityUpdate(infantry, ZeroHour.GameEngine);
        Assert.False(derived.IsPureIdleNoOp);
    }

    [Fact]
    public void SlowDeath_BaseTransitionsIdleDyingIdle()
    {
        var infantry = CreateInfantry();
        var slowDeath = Module<SlowDeathBehavior>(infantry);
        Assert.True(slowDeath.IsPureIdleNoOp);

        // Created objects first wake at frame 1, so advance once before dying.
        ZeroHour.GameLogic.Update();
        slowDeath.OnDie(new DamageInfoInput());
        Assert.False(slowDeath.IsPureIdleNoOp);

        // Destruction delay is zero, so the next update finishes dying and clears _isDying.
        ZeroHour.GameLogic.Update();
        Assert.True(slowDeath.IsPureIdleNoOp);
    }

    [Fact]
    public void SlowDeath_JetAndHelicopter_NeverElidedThroughBaseMarker()
    {
        var infantry = CreateInfantry();

        var jet = new JetSlowDeathBehavior(infantry, ZeroHour.GameEngine, new JetSlowDeathBehaviorModuleData());
        var helicopter = new HelicopterSlowDeathBehavior(infantry, ZeroHour.GameEngine, new HelicopterSlowDeathBehaviorModuleData());

        Assert.False(jet.IsPureIdleNoOp);
        Assert.False(helicopter.IsPureIdleNoOp);
    }

    [Fact]
    public void Production_ElidableOnlyWhenQueueEmptyDoorClosedAndNotConstructing()
    {
        var infantry = CreateInfantry();
        var production = Module<ProductionUpdate>(infantry);
        var unit = NewUnitDefinition();

        Assert.True(production.IsPureIdleNoOp);

        production.QueueProduction(unit);
        Assert.False(production.IsPureIdleNoOp);

        production.CancelProduction(0);
        Assert.True(production.IsPureIdleNoOp);

        foreach (var doorState in new[] { "Opening", "WaitingOpen", "Closing" })
        {
            SetDoorState(production, doorState, 1000u);
            Assert.False(production.IsPureIdleNoOp);

            SetDoorState(production, "Closed", 0u);
            Assert.True(production.IsPureIdleNoOp);
        }

        infantry.SetModelConditionState(ModelConditionFlag.ActivelyConstructing);
        Assert.False(production.IsPureIdleNoOp);

        infantry.ClearModelConditionState(ModelConditionFlag.ActivelyConstructing);
        Assert.True(production.IsPureIdleNoOp);
    }

    [Fact]
    public void Production_QueuedJob_IsNotElided_UpdateRuns()
    {
        var infantry = CreateInfantry();
        var production = Module<ProductionUpdate>(infantry);

        // Created objects first wake at frame 1, so advance once before queueing.
        ZeroHour.GameLogic.Update();
        production.QueueProduction(NewUnitDefinition());
        ZeroHour.GameLogic.Update();

        // Update() sets ActivelyConstructing while the queue is non-empty, so the module must have run.
        Assert.True(infantry.ModelConditionFlags.Get(ModelConditionFlag.ActivelyConstructing));
        Assert.False(production.IsPureIdleNoOp);
    }

    [Fact]
    public void IdleInfantry_StaticModules_SleepForeverAfterFirstPass_AndStayInHeap()
    {
        var infantry = CreateInfantry();
        var modules = IdleCandidates(infantry);

        // Created objects first wake at frame 1, so run through that frame and the first pass sleeps them.
        ZeroHour.GameLogic.Update();
        ZeroHour.GameLogic.Update();
        foreach (var module in modules.Where(m => m.IdleWakeDelay.FrameSpan.Value == UpdateSleepTime.SleepForever))
        {
            Assert.Equal(UpdateSleepTime.SleepForever, module.NextCallFrame.Value);
            Assert.True(module.IndexInLogic >= 0);
        }

        for (var step = 0; step < 5; step++)
        {
            ZeroHour.GameLogic.Update();
            foreach (var module in modules)
            {
                Assert.True(module.IndexInLogic >= 0);
                if (module is SlowDeathBehavior or ProductionUpdate)
                {
                    Assert.Equal(ZeroHour.GameLogic.CurrentFrame, module.NextCallFrame);
                }
                else
                {
                    Assert.Equal(UpdateSleepTime.SleepForever, module.NextCallFrame.Value);
                }
            }
        }
    }

    [Fact]
    public void IdleInfantry_FutureWakeFrame_IsHonored()
    {
        var infantry = CreateInfantry();
        var specialAbility = Module<SpecialAbilityUpdate>(infantry);
        var logic = ZeroHour.GameLogic;

        logic.Update();
        var now = logic.CurrentFrame;
        logic.AwakenUpdateModule(infantry, specialAbility, now + new LogicFrameSpan(3));

        logic.Update();
        logic.Update();
        Assert.Equal(now + new LogicFrameSpan(3), specialAbility.NextCallFrame);

        logic.Update();
        Assert.Equal(logic.CurrentFrame, specialAbility.NextCallFrame);
    }

    private sealed class DerivedSpecialAbilityUpdate : SpecialAbilityUpdate
    {
        public DerivedSpecialAbilityUpdate(GameObject gameObject, IGameEngine gameEngine)
            : base(gameObject, gameEngine)
        {
        }
    }

    private GameObject CreateInfantry()
    {
        var definition = new ObjectDefinition("InfantryIdleElision_Soldier");
        AddBehavior(definition, "ModuleTag_Hunt", new CommandButtonHuntUpdateModuleData());
        AddBehavior(definition, "ModuleTag_Poisoned", new PoisonedBehaviorModuleData());
        AddBehavior(definition, "ModuleTag_SpecialAbility", new SpecialAbilityUpdateModuleData());
        AddBehavior(definition, "ModuleTag_SlowDeath", new SlowDeathBehaviorModuleData());
        AddBehavior(definition, "ModuleTag_Production", new ProductionUpdateModuleData());

        var owner = ZeroHour.PlayerManager.GetPlayerByIndex(0);
        return ZeroHour.GameLogic.CreateObject(definition, owner);
    }

    private static void AddBehavior(ObjectDefinition definition, string tag, BehaviorModuleData data)
    {
        definition.Behaviors.Add(tag, new ModuleDataContainer(tag, data, ModuleInheritanceMode.Default, inherited: false));
    }

    private static ObjectDefinition NewUnitDefinition()
    {
        var definition = new ObjectDefinition("InfantryIdleElision_Unit");
        typeof(ObjectDefinition)
            .GetProperty(nameof(ObjectDefinition.BuildTime))!
            .SetValue(definition, new LogicFrameSpan(3));
        return definition;
    }

    private static T Module<T>(GameObject gameObject) where T : UpdateModule =>
        gameObject.BehaviorModules.OfType<T>().Single();

    private static UpdateModule[] IdleCandidates(GameObject gameObject) =>
        gameObject.BehaviorModules.OfType<UpdateModule>().Where(m => m.IsPureIdleNoOp).ToArray();

    // Writes the private door state used by Update(). Closed resets the door status.
    private static void SetDoorState(ProductionUpdate production, string stateName, uint endFrame)
    {
        var doorStateType = typeof(ProductionUpdate).GetNestedType("DoorState", BindingFlags.NonPublic)!;
        var state = System.Enum.Parse(doorStateType, stateName);
        typeof(ProductionUpdate)
            .GetMethod("SetDoorStateEndFrame", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(production, [state, new LogicFrame(endFrame)]);
    }
}
