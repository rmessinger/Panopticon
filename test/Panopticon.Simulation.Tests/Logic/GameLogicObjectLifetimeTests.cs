using System.Linq;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Object registration, deletion and sleepy wake-ups on the id-indexed path that replaced the full-list scans.
/// </summary>
public sealed class GameLogicObjectLifetimeTests : MockedGameTest
{
    [Fact]
    public void DeleteDestroyed_UnregistersDeletedObject_AndKeepsTheRest()
    {
        var logic = Generals.GameLogic;
        var first = CreateSoldier(logic);
        var second = CreateSoldier(logic);
        var third = CreateSoldier(logic);
        Assert.Equal(3, logic.RegisteredObjectCount);

        logic.DestroyObject(second);
        logic.DeleteDestroyed();

        Assert.Equal(2, logic.RegisteredObjectCount);
        Assert.False(logic.IsObjectRegisteredForDisposal(second));
        Assert.True(logic.IsObjectRegisteredForDisposal(first));
        Assert.True(logic.IsObjectRegisteredForDisposal(third));
        Assert.True(IsDisposed(second));
    }

    [Fact]
    public void Dispose_DisposesObjectsDeletedAndRemaining_ExactlyOnce()
    {
        var logic = Generals.GameLogic;
        var deleted = CreateSoldier(logic);
        var remaining = Enumerable.Range(0, 3).Select(_ => CreateSoldier(logic)).ToArray();

        logic.DestroyObject(deleted);
        logic.DeleteDestroyed();
        logic.Dispose();

        Assert.True(IsDisposed(deleted));
        Assert.All(remaining, gameObject => Assert.True(IsDisposed(gameObject)));
        Assert.Equal(0, logic.RegisteredObjectCount);
    }

    [Fact]
    public void Reset_DeletesAllObjects_AndRestartsIds()
    {
        var logic = Generals.GameLogic;
        var before = Enumerable.Range(0, 4).Select(_ => CreateSoldier(logic)).ToArray();

        logic.Reset();

        Assert.Equal(0, logic.RegisteredObjectCount);
        Assert.All(before, gameObject => Assert.True(IsDisposed(gameObject)));

        var after = CreateSoldier(logic);
        Assert.Equal(new ObjectId(1), after.Id);
        Assert.Equal(1, logic.RegisteredObjectCount);
        Assert.Same(after, logic.GetObjectById(after.Id));
    }

    [Fact]
    public void AwakenUpdateModule_LiveObject_RebalancesTheSleepyEntry()
    {
        var logic = Generals.GameLogic;
        var soldier = CreateSoldier(logic);
        var module = soldier.BehaviorModules.OfType<SpecialAbilityUpdate>().Single();
        var wake = logic.CurrentFrame + new LogicFrameSpan(7);

        logic.AwakenUpdateModule(soldier, module, wake);

        Assert.Equal(wake, module.NextCallFrame);
        Assert.True(module.IndexInLogic >= 0);
    }

    [Fact]
    public void AwakenUpdateModule_DuringConstruction_SetsWakeFrameWithoutSleepyEntry()
    {
        var logic = Generals.GameLogic;
        var definition = SoldierDefinition();
        var constructing = new GameObject(definition, Generals.GameEngine, PlayerFor());
        var module = constructing.BehaviorModules.OfType<SpecialAbilityUpdate>().Single();
        var wake = logic.CurrentFrame + new LogicFrameSpan(4);

        logic.AwakenUpdateModule(constructing, module, wake);

        Assert.Equal(wake, module.NextCallFrame);
        Assert.Equal(-1, module.IndexInLogic);
    }

    [Fact]
    public void AwakenUpdateModule_AfterIdChange_FindsObjectAtNewId()
    {
        var logic = Generals.GameLogic;
        var soldier = CreateSoldier(logic);
        var module = soldier.BehaviorModules.OfType<SpecialAbilityUpdate>().Single();
        var moved = new ObjectId(5000);

        soldier.Id = moved;
        Assert.Same(soldier, logic.GetObjectById(moved));

        var wake = logic.CurrentFrame + new LogicFrameSpan(9);
        logic.AwakenUpdateModule(soldier, module, wake);

        Assert.Equal(wake, module.NextCallFrame);
        Assert.True(module.IndexInLogic >= 0);
    }

    // DisposableBase.IsDisposed is protected internal in Panopticon.Core, which this assembly cannot see.
    private static bool IsDisposed(GameObject gameObject)
    {
        var property = typeof(DisposableBase).GetProperty("IsDisposed", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (bool)property.GetValue(gameObject)!;
    }

    private GameObject CreateSoldier(GameLogic logic)
    {
        return logic.CreateObject(SoldierDefinition(), PlayerFor());
    }

    private Panopticon.Logic.Player PlayerFor()
    {
        return Generals.PlayerManager.GetPlayerByIndex(0);
    }

    private static ObjectDefinition SoldierDefinition()
    {
        var definition = new ObjectDefinition("GameLogicLifetime_Soldier");
        definition.Behaviors.Add("ModuleTag_SpecialAbility", new ModuleDataContainer(
            "ModuleTag_SpecialAbility",
            new SpecialAbilityUpdateModuleData(),
            ModuleInheritanceMode.Default,
            inherited: false));
        return definition;
    }
}
