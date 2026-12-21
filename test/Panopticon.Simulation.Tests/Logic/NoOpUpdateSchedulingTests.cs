using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.Object.Helpers;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Checks the pure no-op update elision in <see cref="GameLogic.Update"/> and <see cref="SleepyUpdateList.RequeueDueRoot"/>.
/// </summary>
public sealed class NoOpUpdateSchedulingTests : MockedGameTest
{
    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(0xBEEF)]
    public void RequeueDueRoot_MatchesRebalanceRoot_HeapLayoutAndPopOrder(int seed)
    {
        var random = new Random(seed);
        var reference = new SleepyUpdateList();
        var candidate = new SleepyUpdateList();
        var referenceModules = new List<TaggedModule>();
        var candidateModules = new List<TaggedModule>();

        for (var frame = 1u; frame <= 400; frame++)
        {
            // Mixed tiny and large ranges create equal frame+phase keys and deep ties.
            var add = 1 + random.Next(3);
            for (var i = 0; i < add && referenceModules.Count < 300; i++)
            {
                var id = referenceModules.Count;
                var order = (UpdateOrder)random.Next(3);
                var noOp = random.Next(2) == 0;
                var wake = (uint)random.Next((int)frame, (int)frame + 4);

                var a = new TaggedModule(id, order, noOp, ZeroHour.GameEngine);
                var b = new TaggedModule(id, order, noOp, ZeroHour.GameEngine);
                a.NextCallFrame = new LogicFrame(wake);
                b.NextCallFrame = new LogicFrame(wake);

                reference.Add(a);
                candidate.Add(b);
                referenceModules.Add(a);
                candidateModules.Add(b);
            }

            // Pop every due root, the same way GameLogic.Update does.
            var now = new LogicFrame(frame);
            while (reference.Count > 0)
            {
                var refRoot = reference.Peek();
                Assert.Equal(0, refRoot.IndexInLogic);
                if (refRoot.NextCallFrame > now)
                {
                    break;
                }

                var candRoot = candidate.Peek();
                Assert.Equal(IdOf(refRoot), IdOf(candRoot));

                var delay = refRoot.IsPureIdleNoOp ? 1u : (uint)random.Next(1, 9);
                if (random.Next(20) == 0)
                {
                    delay = UpdateSleepTime.SleepForever;
                }

                refRoot.NextCallFrame = now + new LogicFrameSpan(delay);
                reference.Rebalance(0);

                // The pop loop only moves a due root later, so RequeueDueRoot must match Rebalance(0).
                candRoot.NextCallFrame = now + new LogicFrameSpan(delay);
                candidate.RequeueDueRoot();

                AssertSameLayout(seed, frame, reference, candidate);
            }

            AssertSameLayout(seed, frame, reference, candidate);
        }

        Assert.True(referenceModules.Count(m => m.IsPureIdleNoOp) > 0, $"seed {seed}: expected no-op modules");
        Assert.True(referenceModules.Count(m => !m.IsPureIdleNoOp) > 0, $"seed {seed}: expected functional modules");
    }

    [Fact]
    public void FunctionalOrder_UnchangedWhenNoOpsUseRequeue()
    {
        var reference = new SleepyUpdateList();
        var candidate = new SleepyUpdateList();
        var referenceModules = new List<TaggedModule>();
        var candidateModules = new List<TaggedModule>();

        // Functional modules tie with no-op modules at the same frame and phase.
        for (var id = 0; id < 12; id++)
        {
            var noOp = id % 3 != 0;
            var a = new TaggedModule(id, UpdateOrder.Order2, noOp, ZeroHour.GameEngine);
            var b = new TaggedModule(id, UpdateOrder.Order2, noOp, ZeroHour.GameEngine);
            a.NextCallFrame = new LogicFrame(1);
            b.NextCallFrame = new LogicFrame(1);
            reference.Add(a);
            candidate.Add(b);
            referenceModules.Add(a);
            candidateModules.Add(b);
        }

        var referenceOrder = new List<int>();
        var candidateOrder = new List<int>();
        for (var frame = 1u; frame <= 20; frame++)
        {
            var now = new LogicFrame(frame);
            while (reference.Count > 0 && reference.Peek().NextCallFrame <= now)
            {
                var refRoot = reference.Peek();
                var candRoot = candidate.Peek();
                referenceOrder.Add(IdOf(refRoot));
                candidateOrder.Add(IdOf(candRoot));

                // Functional modules sleep 3 frames, no-op modules wake the next frame.
                var span = refRoot.IsPureIdleNoOp ? 1u : 3u;
                refRoot.NextCallFrame = now + new LogicFrameSpan(span);
                reference.Rebalance(0);

                candRoot.NextCallFrame = now + new LogicFrameSpan(span);
                if (candRoot.IsPureIdleNoOp)
                {
                    candidate.RequeueDueRoot();
                }
                else
                {
                    candidate.Rebalance(0);
                }
            }
        }

        Assert.Equal(referenceOrder, candidateOrder);
        Assert.Contains(referenceOrder, id => referenceModules[id].IsPureIdleNoOp);
        Assert.Contains(referenceOrder, id => !referenceModules[id].IsPureIdleNoOp);
    }

    [Fact]
    public void IdleMarker_OverriddenOnlyByAccountedTypes()
    {
        var getter = typeof(UpdateModule).GetProperty("IsPureIdleNoOp", BindingFlags.NonPublic | BindingFlags.Instance)!.GetGetMethod(true)!;
        var expected = new HashSet<Type>
        {
            typeof(ObjectHelperModule),
            typeof(ObjectFiringTrackerHelper),
            typeof(CommandButtonHuntUpdate),
            typeof(PoisonedBehavior),
            typeof(SpecialAbilityUpdate),
            typeof(SlowDeathBehavior),
            typeof(ProductionUpdate),
        };

        var overriders = typeof(UpdateModule).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(UpdateModule)))
            .Select(t => t.GetProperty("IsPureIdleNoOp", BindingFlags.NonPublic | BindingFlags.Instance)!.GetGetMethod(true)!.DeclaringType!)
            .Where(declaring => declaring != typeof(UpdateModule))
            .Distinct()
            .ToHashSet();

        Assert.NotNull(getter);
        Assert.True(expected.SetEquals(overriders),
            $"marker overrides differ: unexpected [{string.Join(", ", overriders.Except(expected).Select(t => t.Name))}], missing [{string.Join(", ", expected.Except(overriders).Select(t => t.Name))}]");
    }

    [Fact]
    public void IdleHelpers_SleepForever_AfterFirstPass_IncludingDisabledParent()
    {
        var game = ZeroHour;
        var logic = game.GameLogic;
        var obj = logic.CreateObject(new ObjectDefinition("Shooter"), null!);
        var helpers = IdleModules(obj);
        Assert.NotEmpty(helpers);

        obj.SetDisabled(DisabledType.Held);

        // Created objects first wake at frame 1: run through it, so the first pass parks the helpers.
        logic.Update();
        logic.Update();
        foreach (var helper in helpers)
        {
            Assert.Equal(UpdateSleepTime.SleepForever, helper.NextCallFrame.Value);
        }

        for (var step = 0; step < 6; step++)
        {
            logic.Update();
            foreach (var helper in helpers)
            {
                Assert.Equal(UpdateSleepTime.SleepForever, helper.NextCallFrame.Value);
            }
        }

        Assert.All(helpers, h => Assert.True(h.IndexInLogic >= 0));
    }

    [Fact]
    public void IdleHelpers_FutureLoadedWakeFrame_IsHonored()
    {
        var logic = ZeroHour.GameLogic;
        var obj = logic.CreateObject(new ObjectDefinition("Shooter"), null!);
        var helper = IdleModules(obj)[0];

        logic.Update();
        var now = logic.CurrentFrame;
        logic.AwakenUpdateModule(obj, helper, now + new LogicFrameSpan(3));

        logic.Update();
        logic.Update();
        Assert.Equal(now + new LogicFrameSpan(3), helper.NextCallFrame);

        logic.Update();
        Assert.Equal(logic.CurrentFrame, helper.NextCallFrame);
    }

    [Fact]
    public void IdleHelpers_PastLoadedWakeFrame_RunsOnceThenParks()
    {
        var logic = ZeroHour.GameLogic;
        var obj = logic.CreateObject(new ObjectDefinition("Shooter"), null!);
        var helpers = IdleModules(obj);

        logic.Update();
        logic.Update();
        logic.Update();

        // A loaded wake frame in the past is restored by a Remake, not a Rebalance.
        foreach (var helper in helpers)
        {
            helper.NextCallFrame = new LogicFrame(1);
        }

        InvokeRemake(logic);

        // The stale wake runs once on the next update, then the helper parks again.
        logic.Update();
        foreach (var helper in helpers)
        {
            Assert.Equal(UpdateSleepTime.SleepForever, helper.NextCallFrame.Value);
        }

        logic.Update();
        foreach (var helper in helpers)
        {
            Assert.Equal(UpdateSleepTime.SleepForever, helper.NextCallFrame.Value);
        }
    }

    [Fact]
    public void DestroyedIdleHelpers_LeaveTheHeap()
    {
        var logic = ZeroHour.GameLogic;
        var obj = logic.CreateObject(new ObjectDefinition("Shooter"), null!);
        var helpers = IdleModules(obj);
        logic.Update();

        var before = SleepyCount(logic);

        logic.DestroyObject(obj);
        logic.DeleteDestroyed();

        Assert.All(helpers, h => Assert.Equal(-1, h.IndexInLogic));
        Assert.Equal(before - helpers.Count, SleepyCount(logic));
    }

    [Fact]
    public void Reset_LeavesNoSchedulerEntries()
    {
        var logic = ZeroHour.GameLogic;
        for (var i = 0; i < 3; i++)
        {
            logic.CreateObject(new ObjectDefinition("Shooter"), null!);
        }

        logic.Update();
        Assert.True(SleepyCount(logic) > 0);

        logic.Reset();

        Assert.Equal(0, SleepyCount(logic));
    }

    private static int IdOf(UpdateModule module) => ((TaggedModule)module).Id;

    private static List<UpdateModule> IdleModules(GameObject obj)
    {
        return obj.BehaviorModules.OfType<UpdateModule>().Where(m => m.IsPureIdleNoOp).ToList();
    }

    private static object SleepyList(GameLogic logic)
    {
        return typeof(GameLogic).GetField("_sleepyUpdates", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(logic)!;
    }

    private static int SleepyCount(GameLogic logic)
    {
        var list = SleepyList(logic);
        return (int)list.GetType().GetProperty("Count")!.GetValue(list)!;
    }

    private static void InvokeRemake(GameLogic logic)
    {
        var list = SleepyList(logic);
        list.GetType().GetMethod("Remake")!.Invoke(list, null);
    }

    private static void AssertSameLayout(int seed, uint frame, SleepyUpdateList reference, SleepyUpdateList candidate)
    {
        Assert.Equal(reference.Count, candidate.Count);
        for (var i = 0; i < reference.Count; i++)
        {
            var r = reference[i];
            var c = candidate[i];
            Assert.True(IdOf(r) == IdOf(c) && r.Priority == c.Priority && c.IndexInLogic == i,
                $"seed {seed} frame {frame}: heap position {i} differs (ref id {IdOf(r)}, cand id {IdOf(c)})");
        }
    }

    private sealed class TaggedModule : UpdateModule
    {
        private readonly UpdateOrder _order;
        private readonly bool _noOp;

        public TaggedModule(int id, UpdateOrder order, bool noOp, IGameEngine gameEngine)
            : base(null!, gameEngine)
        {
            Id = id;
            _order = order;
            _noOp = noOp;
        }

        public int Id { get; }

        protected override UpdateOrder UpdateOrder => _order;

        internal override bool IsPureIdleNoOp => _noOp;

        public override UpdateSleepTime Update() => UpdateSleepTime.None;
    }
}
