using System;
using System.Collections.Generic;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Logic;

/// <summary>
/// Checks <see cref="SleepyUpdateList"/> against a copy of the original swap-based heap.
/// </summary>
public sealed class SleepyUpdateListTests : MockedGameTest
{
    private const int MaxModules = 2000;
    private const int Operations = 4000;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(0x5EED)]
    public void Differential_MatchesOriginalSwapHeap(int seed)
    {
        var random = new Random(seed);
        var list = new SleepyUpdateList();
        var reference = new ReferenceSleepyList();
        var live = new List<UpdateModule>();
        var removed = new List<UpdateModule>();
        var phases = new HashSet<UpdateOrder>();
        var created = 0;

        for (var op = 0; op < Operations; op++)
        {
            var roll = random.Next(100);
            if (roll < 45 && created < MaxModules)
            {
                var module = CreateModule(random.Next(3));
                created++;
                phases.Add(module.NextCallPhase);
                module.NextCallFrame = RandomWakeFrame(random);

                list.Add(module);
                reference.Add(module);
                live.Add(module);
            }
            else if (roll < 75 && live.Count > 0)
            {
                var module = live[random.Next(live.Count)];
                module.NextCallFrame = RandomWakeFrame(random);

                list.Rebalance(module.IndexInLogic);
                reference.Rebalance(reference.IndexOf(module));
            }
            else if (roll < 92 && live.Count > 0)
            {
                var pick = random.Next(live.Count);
                var module = live[pick];

                list.Remove(module.IndexInLogic);
                reference.Remove(reference.IndexOf(module));

                live[pick] = live[^1];
                live.RemoveAt(live.Count - 1);
                removed.Add(module);

                if (module.IndexInLogic != -1)
                {
                    Assert.Fail($"seed {seed} op {op}: removed module still reports index {module.IndexInLogic}");
                }
            }
            else if (roll < 94 && live.Count > 0)
            {
                // Simulates a load: wake frames change without rebalancing, then Remake restores order.
                var changes = Math.Min(live.Count, 5);
                for (var i = 0; i < changes; i++)
                {
                    live[random.Next(live.Count)].NextCallFrame = RandomWakeFrame(random);
                }

                list.Remake();
                reference.Remake();
            }
            else if (live.Count > 0)
            {
                if (!ReferenceEquals(reference[0], list.Peek()))
                {
                    Assert.Fail($"seed {seed} op {op}: Peek returned a different module than the original heap");
                }
            }

            AssertSameOrder(seed, op, list, reference, live);
        }

        Assert.True(phases.Count >= 2, $"seed {seed}: expected at least two update phases, got {phases.Count}");
        Assert.True(removed.Count > 0, $"seed {seed}: expected some removals");

        foreach (var module in removed)
        {
            Assert.Equal(-1, module.IndexInLogic);
        }
    }

    [Fact]
    public void IndexInLogic_IsMinusOne_BeforeAddAndAfterRemove()
    {
        var list = new SleepyUpdateList();
        var module = CreateModule(0);
        module.NextCallFrame = Frame(3);

        Assert.Equal(-1, module.IndexInLogic);

        list.Add(module);
        Assert.Equal(0, module.IndexInLogic);

        list.Remove(module.IndexInLogic);
        Assert.Equal(-1, module.IndexInLogic);
        Assert.Equal(0, list.Count);
    }

    [Fact]
    public void EqualChildren_PopLeftChildFirst()
    {
        var list = new SleepyUpdateList();
        var a = WithFrame(CreateModule(0), 1);
        var b = WithFrame(CreateModule(0), 3);
        var c = WithFrame(CreateModule(0), 3);
        var d = WithFrame(CreateModule(0), 10);

        list.Add(a);
        list.Add(b);
        list.Add(c);
        list.Add(d);

        // Removing the root moves d to the root. Its children b and c tie, so b (left) must be promoted.
        list.Remove(0);

        Assert.Same(b, list[0]);
        Assert.Same(d, list[1]);
        Assert.Same(c, list[2]);
        AssertHeap(list);
    }

    [Fact]
    public void LowerPhase_PopsBeforeHigherPhase_InSameFrame()
    {
        var list = new SleepyUpdateList();
        var higher = WithFrame(CreateModule(2), 5);
        var lower = WithFrame(CreateModule(0), 5);

        list.Add(higher);
        list.Add(lower);

        Assert.Same(lower, list.Peek());
        AssertHeap(list);
    }

    [Fact]
    public void Remove_RootLastAndMiddle_KeepsHeapOrder()
    {
        var list = new SleepyUpdateList();
        var modules = new List<UpdateModule>();
        for (var frame = 1u; frame <= 7; frame++)
        {
            var module = WithFrame(CreateModule(0), frame);
            modules.Add(module);
            list.Add(module);
        }

        AssertHeap(list);

        var root = list[0];
        list.Remove(0);
        Assert.Equal(-1, root.IndexInLogic);
        AssertHeap(list);
        Assert.Equal(6, list.Count);
        Assert.Equal(2u, list.Peek().Priority >> 2);

        var last = list[list.Count - 1];
        list.Remove(list.Count - 1);
        Assert.Equal(-1, last.IndexInLogic);
        AssertHeap(list);
        Assert.Equal(5, list.Count);

        var middle = list[2];
        list.Remove(2);
        Assert.Equal(-1, middle.IndexInLogic);
        AssertHeap(list);
        Assert.Equal(4, list.Count);
    }

    [Fact]
    public void FreedSlot_IsReused_AndIndexesStayConsistent()
    {
        var list = new SleepyUpdateList();
        var a = WithFrame(CreateModule(0), 1);
        var b = WithFrame(CreateModule(0), 2);
        var c = WithFrame(CreateModule(0), 3);
        list.Add(a);
        list.Add(b);
        list.Add(c);

        var freedSlot = b.SleepySlot;
        list.Remove(b.IndexInLogic);
        Assert.Equal(-1, b.SleepySlot);

        var d = WithFrame(CreateModule(0), 4);
        list.Add(d);

        Assert.Equal(freedSlot, d.SleepySlot);
        Assert.Equal(3, list.Count);
        foreach (var module in new[] { a, c, d })
        {
            Assert.Same(module, list[module.IndexInLogic]);
        }

        AssertHeap(list);
    }

    private static void AssertSameOrder(int seed, int op, SleepyUpdateList list, ReferenceSleepyList reference, List<UpdateModule> live)
    {
        if (list.Count != reference.Count)
        {
            Assert.Fail($"seed {seed} op {op}: count {list.Count} != {reference.Count}");
        }

        if (live.Count != list.Count)
        {
            Assert.Fail($"seed {seed} op {op}: live count {live.Count} != list count {list.Count}");
        }

        for (var i = 0; i < list.Count; i++)
        {
            if (!ReferenceEquals(reference[i], list[i]))
            {
                Assert.Fail($"seed {seed} op {op}: position {i} differs from the original heap");
            }

            if (list[i].IndexInLogic != i)
            {
                Assert.Fail($"seed {seed} op {op}: position {i} reports IndexInLogic {list[i].IndexInLogic}");
            }
        }

        foreach (var module in live)
        {
            var expected = reference.IndexOf(module);
            if (module.IndexInLogic != expected)
            {
                Assert.Fail($"seed {seed} op {op}: live module reports index {module.IndexInLogic}, original heap has {expected}");
            }
        }
    }

    private static void AssertHeap(SleepyUpdateList list)
    {
        for (var i = 0; i < list.Count; i++)
        {
            Assert.Equal(i, list[i].IndexInLogic);
            if (i > 0)
            {
                Assert.True(list[(i - 1) / 2].Priority <= list[i].Priority, $"heap property broken at {i}");
            }
        }
    }

    private static LogicFrame Frame(uint value) => new(value);

    private static LogicFrame RandomWakeFrame(Random random)
    {
        return random.Next(10) == 0 ? Frame(UpdateSleepTime.SleepForever) : Frame((uint)random.Next(1, 9));
    }

    private static UpdateModule WithFrame(UpdateModule module, uint frame)
    {
        module.NextCallFrame = Frame(frame);
        return module;
    }

    private UpdateModule CreateModule(int phase)
    {
        return phase switch
        {
            0 => new Order0Module(null!, ZeroHour.GameEngine),
            1 => new Order1Module(null!, ZeroHour.GameEngine),
            _ => new Order2Module(null!, ZeroHour.GameEngine),
        };
    }

    private sealed class Order0Module(GameObject gameObject, IGameEngine gameEngine) : TestModule(gameObject, gameEngine)
    {
        protected override UpdateOrder UpdateOrder => UpdateOrder.Order0;
    }

    private sealed class Order1Module(GameObject gameObject, IGameEngine gameEngine) : TestModule(gameObject, gameEngine)
    {
        protected override UpdateOrder UpdateOrder => UpdateOrder.Order1;
    }

    private sealed class Order2Module(GameObject gameObject, IGameEngine gameEngine) : TestModule(gameObject, gameEngine)
    {
        protected override UpdateOrder UpdateOrder => UpdateOrder.Order2;
    }

    private abstract class TestModule(GameObject gameObject, IGameEngine gameEngine) : UpdateModule(gameObject, gameEngine)
    {
        public override UpdateSleepTime Update() => UpdateSleepTime.None;
    }

    /// <summary>
    /// The original List-based heap, with a dictionary in place of <c>IndexInLogic</c>.
    /// </summary>
    private sealed class ReferenceSleepyList
    {
        private readonly List<UpdateModule> _inner = new();
        private readonly Dictionary<UpdateModule, int> _index = new(ReferenceEqualityComparer.Instance);

        public int Count => _inner.Count;

        public UpdateModule this[int index] => _inner[index];

        public int IndexOf(UpdateModule module) => _index.TryGetValue(module, out var index) ? index : -1;

        public void Add(UpdateModule updateModule)
        {
            _inner.Add(updateModule);
            _index[updateModule] = _inner.Count - 1;

            RebalanceParent(_inner.Count - 1);
        }

        public void Remove(int index)
        {
            var removed = _inner[index];
            _index.Remove(removed);

            var final = _inner.Count - 1;
            if (index < final)
            {
                _inner[index] = _inner[final];
                _index[_inner[index]] = index;
                _inner.RemoveAt(final);
                Rebalance(index);
            }
            else
            {
                _inner.RemoveAt(final);
            }
        }

        public void Rebalance(int index)
        {
            index = RebalanceParent(index);
            RebalanceChild(index);
        }

        public void Remake()
        {
            if (_inner.Count == 0)
            {
                return;
            }

            var parent = _inner.Count / 2;
            while (true)
            {
                RebalanceChild(parent);
                if (parent == 0)
                {
                    break;
                }

                --parent;
            }
        }

        private int RebalanceParent(int i)
        {
            var parent = ((i + 1) >> 1) - 1;
            while (parent >= 0 && _inner[parent].Priority > _inner[i].Priority)
            {
                var a = _inner[parent];
                var b = _inner[i];

                _inner[i] = a;
                _inner[parent] = b;

                _index[a] = i;
                _index[b] = parent;

                i = parent;
                parent = ((parent + 1) >> 1) - 1;
            }

            return i;
        }

        private int RebalanceChild(int i)
        {
            var count = _inner.Count;
            var child = ((i + 1) << 1) - 1;
            while (child < count)
            {
                if (child < count - 1 && _inner[child].Priority > _inner[child + 1].Priority)
                {
                    ++child;
                }

                if (_inner[i].Priority <= _inner[child].Priority)
                {
                    break;
                }

                var a = _inner[child];
                var b = _inner[i];

                _inner[i] = a;
                _inner[child] = b;

                _index[a] = i;
                _index[b] = child;

                i = child;
                child = ((i + 1) << 1) - 1;
            }

            return i;
        }
    }
}
