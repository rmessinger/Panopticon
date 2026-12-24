using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Rendering;
using Xunit;

namespace Panopticon.Tests.Graphics.Rendering;

public sealed class RenderListOrderingTests
{
    private sealed record Entry(int Id, int Key);

    private sealed record Owner(string Name);

    [Fact]
    public void InsertStable_RandomKeys_YieldsAscendingSignedOrder()
    {
        var random = new Random(1241);
        var list = new List<Entry>();

        for (var i = 0; i < 500; i++)
        {
            var key = random.Next(-50, 50) * 16777216 + random.Next(-8, 8);
            RenderListOrdering.InsertStable(list, new Entry(i, key), key, static e => e.Key);
        }

        Assert.Equal(list.Select(e => e.Key).OrderBy(k => k), list.Select(e => e.Key));
        Assert.Contains(list, e => e.Key < 0);
        Assert.Contains(list, e => e.Key > 0);
    }

    [Fact]
    public void InsertStable_EqualKeys_KeepInsertionOrder()
    {
        var list = new List<Entry>();

        for (var i = 0; i < 10; i++)
        {
            RenderListOrdering.InsertStable(list, new Entry(i, 7), 7, static e => e.Key);
        }

        Assert.Equal(Enumerable.Range(0, 10), list.Select(e => e.Id));
    }

    [Fact]
    public void InsertStable_EqualKeysAroundOthers_KeepInsertionOrderWithinKey()
    {
        var list = new List<Entry>();
        var inputs = new[] { new Entry(0, 5), new Entry(1, -3), new Entry(2, 5), new Entry(3, -3), new Entry(4, 5) };

        foreach (var entry in inputs)
        {
            RenderListOrdering.InsertStable(list, entry, entry.Key, static e => e.Key);
        }

        Assert.Equal(new[] { 1, 3, 0, 2, 4 }, list.Select(e => e.Id));
    }

    [Fact]
    public void InsertStable_EmptyList_InsertsSingleItem()
    {
        var list = new List<Entry>();

        var index = RenderListOrdering.InsertStable(list, new Entry(0, 42), 42, static e => e.Key);

        Assert.Equal(0, index);
        Assert.Single(list);
        Assert.Equal(0, list[0].Id);
    }

    [Fact]
    public void InsertStable_NewMinimumAndMaximum_InsertAtBothEnds()
    {
        var list = new List<Entry> { new(0, 0), new(1, 10) };

        var low = RenderListOrdering.InsertStable(list, new Entry(2, -100), -100, static e => e.Key);
        var high = RenderListOrdering.InsertStable(list, new Entry(3, int.MaxValue), int.MaxValue, static e => e.Key);

        Assert.Equal(0, low);
        Assert.Equal(3, high);
        Assert.Equal(new[] { 2, 0, 1, 3 }, list.Select(e => e.Id));
    }

    [Fact]
    public void InsertStable_RandomInputs_MatchStableOrderBy()
    {
        var random = new Random(20261221);
        var inputs = Enumerable.Range(0, 400)
            .Select(i => new Entry(i, random.Next(-18, 19)))
            .ToList();

        var list = new List<Entry>();
        foreach (var entry in inputs)
        {
            RenderListOrdering.InsertStable(list, entry, entry.Key, static e => e.Key);
        }

        var expected = inputs.OrderBy(e => e.Key).Select(e => e.Id).ToList();
        Assert.Equal(expected, list.Select(e => e.Id));
    }

    [Fact]
    public void InsertStable_NullList_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            RenderListOrdering.InsertStable<Entry>(null!, new Entry(0, 0), 0, static e => e.Key));
    }

    [Fact]
    public void IndexOfReferencePair_ValueEqualButDistinctReference_MatchesOnlyTheSameReference()
    {
        var first = new Owner("same");
        var firstCopy = new Owner("same");
        var material = new Owner("material");
        var list = new List<(Owner, Owner)> { (firstCopy, material), (first, material) };

        var index = RenderListOrdering.IndexOfReferencePair(list, first, material);

        Assert.Equal(1, index);
    }

    [Fact]
    public void IndexOfReferencePair_MatchingFirstButNotSecond_ReturnsMinusOne()
    {
        var owner = new Owner("owner");
        var list = new List<(Owner, Owner)> { (owner, new Owner("a")) };

        var index = RenderListOrdering.IndexOfReferencePair(list, owner, new Owner("a"));

        Assert.Equal(-1, index);
    }

    [Fact]
    public void IndexOfReferencePair_DuplicatePairs_ReturnsFirstOccurrence()
    {
        var owner = new Owner("owner");
        var material = new Owner("material");
        var list = new List<(Owner, Owner)> { (new Owner("x"), material), (owner, material), (owner, material) };

        var index = RenderListOrdering.IndexOfReferencePair(list, owner, material);

        Assert.Equal(1, index);
    }
}
