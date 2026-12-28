using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Panopticon.Tests;

public sealed class DisposableRegistryTests
{
    private sealed class Probe(string name, List<string> log) : IDisposable
    {
        public string Name { get; } = name;

        public void Dispose()
        {
            log.Add(Name);
        }
    }

    private static (DisposableRegistry<Probe> Registry, Probe[] Items, List<string> Log) Create(int count)
    {
        var log = new List<string>();
        var registry = new DisposableRegistry<Probe>();
        var items = new Probe[count];
        for (var i = 0; i < count; i++)
        {
            items[i] = new Probe($"item{i}", log);
            registry.Add(items[i]);
        }

        return (registry, items, log);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void Remove_KeepsOthers_AndDisposesThemInReverseOrder(int removeIndex)
    {
        var (registry, items, log) = Create(5);

        Assert.True(registry.Remove(items[removeIndex]));
        Assert.Equal(4, registry.Count);
        Assert.False(registry.Contains(items[removeIndex]));

        registry.Dispose();

        var expected = Enumerable.Range(0, 5).Where(i => i != removeIndex).Reverse().Select(i => $"item{i}");
        Assert.Equal(expected, log);
    }

    [Fact]
    public void Remove_UnknownItem_ReturnsFalseAndLeavesItemsUntouched()
    {
        var (registry, _, log) = Create(3);
        var stranger = new Probe("stranger", log);

        Assert.False(registry.Remove(stranger));
        Assert.False(registry.Remove(null));
        Assert.Equal(3, registry.Count);
    }

    [Fact]
    public void Remove_SameItemTwice_SecondCallReturnsFalse()
    {
        var (registry, items, _) = Create(3);

        Assert.True(registry.Remove(items[1]));
        Assert.False(registry.Remove(items[1]));
        Assert.Equal(2, registry.Count);
    }

    [Fact]
    public void Add_AfterRemove_AppendsAtEnd()
    {
        var (registry, items, log) = Create(3);
        registry.Remove(items[1]);

        var added = new Probe("added", log);
        registry.Add(added);
        registry.Dispose();

        Assert.Equal(["added", "item2", "item0"], log);
    }

    [Fact]
    public void Dispose_DisposesEachRemainingItemOnce_InReverseOrder()
    {
        var (registry, _, log) = Create(5);

        registry.Dispose();
        registry.Dispose();

        Assert.Equal(["item4", "item3", "item2", "item1", "item0"], log);
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void Remove_MostItems_CompactsAndKeepsOrder()
    {
        const int count = 100;
        var (registry, items, log) = Create(count);

        // Removing 60 of 100 leaves more holes than live items, which triggers compaction.
        for (var i = 0; i < 60; i++)
        {
            Assert.True(registry.Remove(items[i]));
        }

        Assert.Equal(40, registry.Count);
        for (var i = 60; i < count; i++)
        {
            Assert.True(registry.Contains(items[i]));
        }

        registry.Dispose();

        Assert.Equal(Enumerable.Range(60, 40).Reverse().Select(i => $"item{i}"), log);
    }

    [Fact]
    public void Add_DuplicateItem_Throws()
    {
        var (registry, items, _) = Create(2);

        Assert.Throws<ArgumentException>(() => registry.Add(items[0]));
        Assert.Equal(2, registry.Count);
    }

    [Fact]
    public void RandomOperations_MatchPlainListReference()
    {
        var random = new Random(1341);
        var log = new List<string>();
        var registry = new DisposableRegistry<Probe>();
        var reference = new List<Probe>();
        var next = 0;

        for (var step = 0; step < 4000; step++)
        {
            if (reference.Count == 0 || random.Next(3) != 0)
            {
                var item = new Probe($"p{next++}", log);
                registry.Add(item);
                reference.Add(item);
            }
            else
            {
                var victim = reference[random.Next(reference.Count)];
                reference.Remove(victim);
                Assert.True(registry.Remove(victim));
            }

            Assert.Equal(reference.Count, registry.Count);
        }

        foreach (var item in reference)
        {
            Assert.True(registry.Contains(item));
        }

        registry.Dispose();

        Assert.Equal(reference.AsEnumerable().Reverse().Select(p => p.Name), log);
    }
}
