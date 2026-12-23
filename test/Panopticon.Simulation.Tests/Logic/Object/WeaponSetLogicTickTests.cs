#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Content;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Xunit;

namespace Panopticon.Tests.Logic.Object;

// Covers the indexed WeaponSet helpers used by GameObject.LogicTick: target detection across
// all filled slots, ticking of filled slots only, and allocation-free idle ticks.
public class WeaponSetLogicTickTests : MockedGameTest
{
    private static readonly TimeInterval TickTime = default;

    [Fact]
    public void AllEmptySlotsHaveNoTargetAndTickNothing()
    {
        var gameObject = CreateObject(new WeaponTemplate?[WeaponTemplateSet.NumWeaponSlots]);

        Assert.False(gameObject.ActiveWeaponSet.HasAnyWeaponTarget());
        Assert.False(gameObject.ModelConditionFlags.Get(ModelConditionFlag.Attacking));

        gameObject.ActiveWeaponSet.LogicTickFilledSlots();
        gameObject.LogicTick(TickTime);

        Assert.False(gameObject.ActiveWeaponSet.HasAnyWeaponTarget());
    }

    [Fact]
    public void TargetInSecondarySlotIsDetected()
    {
        var gameObject = CreateObject(
            new WeaponTemplate { AttackRange = 100 },
            null,
            new WeaponTemplate { AttackRange = 100 });

        var weapons = gameObject.ActiveWeaponSet.Weapons.ToArray();
        Assert.False(gameObject.ActiveWeaponSet.HasAnyWeaponTarget());

        weapons[2]!.SetTarget(new WeaponTarget(new Vector3(10, 0, 0)));
        gameObject.ModelConditionFlags.Set(ModelConditionFlag.Attacking, false);

        Assert.True(gameObject.ActiveWeaponSet.HasAnyWeaponTarget());

        // The idle gate must admit the object through the target path alone.
        var destroyedTarget = new WeaponTarget(new NoObjectsCollection(), new ObjectId(1));
        weapons[2]!.SetTarget(destroyedTarget);
        gameObject.ModelConditionFlags.Set(ModelConditionFlag.Attacking, false);

        gameObject.LogicTick(TickTime);

        Assert.Null(weapons[2]!.CurrentTarget);
    }

    [Fact]
    public void LogicTickTicksOnlyFilledSlotsInSlotOrder()
    {
        var gameObject = CreateObject(
            new WeaponTemplate { AttackRange = 100 },
            null,
            new WeaponTemplate { AttackRange = 100 });

        var weapons = gameObject.ActiveWeaponSet.Weapons.ToArray();
        var collection = new NoObjectsCollection();
        weapons[0]!.SetTarget(new WeaponTarget(collection, new ObjectId(1)));
        weapons[2]!.SetTarget(new WeaponTarget(collection, new ObjectId(2)));

        // Destroyed targets are cleared by Weapon.LogicTick, which makes each tick observable.
        gameObject.ActiveWeaponSet.LogicTickFilledSlots();

        Assert.Null(weapons[0]!.CurrentTarget);
        Assert.Null(weapons[2]!.CurrentTarget);
    }

    [Fact]
    public void IdleObjectTickAllocatesNothingAfterWarmUp()
    {
        var gameObject = CreateObject(
            new WeaponTemplate { AttackRange = 100 },
            null,
            new WeaponTemplate { AttackRange = 100 });

        const int iterations = 1000;

        // Warm-up so one-time caches do not count against the steady-state measurement.
        gameObject.LogicTick(TickTime);
        Assert.False(gameObject.ActiveWeaponSet.HasAnyWeaponTarget());

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
        {
            gameObject.LogicTick(TickTime);
            _ = gameObject.ActiveWeaponSet.HasAnyWeaponTarget();
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    private GameObject CreateObject(params WeaponTemplate?[] weapons)
    {
        var definition = new ObjectDefinition();
        var templateSet = new WeaponTemplateSet { ObjectDefinition = definition };
        for (var i = 0; i < weapons.Length; i++)
        {
            if (weapons[i] is { } template)
            {
                templateSet.Slots[i] = new WeaponSetSlot { Weapon = new LazyAssetReference<WeaponTemplate>(template) };
            }
        }

        definition.WeaponSets[templateSet.Conditions] = templateSet;

        var gameObject = new GameObject(definition, ZeroHour.GameEngine, null);
        gameObject.ActiveWeaponSet.Update();

        // The headless engine has no quadtree, so the constructor's pending move flush (collider
        // refresh) would throw on the first LogicTick. Clear it; the weapon gate is what is under test.
        typeof(GameObject)
            .GetField("_objectMoved", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(gameObject, false);

        return gameObject;
    }

    private sealed class NoObjectsCollection : IGameObjectCollection
    {
        public IEnumerable<GameObject> Objects => Array.Empty<GameObject>();

        public GameObject CreateObject(ObjectDefinition objectDefinition, Player? player) => throw new NotSupportedException();

        public GameObject? GetObjectById(ObjectId objectId) => null;

        public bool TryGetObjectByName(string name, [NotNullWhen(true)] out GameObject? gameObject)
        {
            gameObject = null;
            return false;
        }

        public void AddNameLookup(GameObject gameObject) => throw new NotSupportedException();

        public void DestroyObject(GameObject gameObject) => throw new NotSupportedException();

        public void DeleteDestroyed() => throw new NotSupportedException();
    }
}
