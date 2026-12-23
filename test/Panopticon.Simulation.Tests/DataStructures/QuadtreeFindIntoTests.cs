using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.DataStructures;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.DataStructures;

public class QuadtreeFindIntoTests
{
    private const int Seed = 1190;
    private const int ItemCount = 2000;
    private const int QueryCount = 600;

    private static QuadtreeTests.MockQuadtreeItem RandomItem(Random random, int id, float width, float height)
    {
        var x = (float)(random.NextDouble() * width);
        var y = (float)(random.NextDouble() * height);
        var w = (float)(random.NextDouble() * Math.Min(width - x, 40));
        var h = (float)(random.NextDouble() * Math.Min(height - y, 40));
        return new QuadtreeTests.MockQuadtreeItem(id, new RectangleF(x, y, w, h));
    }

    private static Transform TransformAt(float x, float y) => new(new Vector3(x, y, 0), Quaternion.Identity);

    private static void AssertSameSequence(QuadtreeTests.MockQuadtreeItem[] expected, List<QuadtreeTests.MockQuadtreeItem> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(ReferenceEquals(expected[i], actual[i]), $"Mismatch at position {i}: expected item {expected[i].Id}, got {actual[i].Id}");
        }
    }

    [Fact]
    public void FindNearbyInto_MatchesFindNearby_OverRandomChurnedTree()
    {
        var random = new Random(Seed);
        const float width = 1000;
        const float height = 700;
        var tree = new Quadtree<QuadtreeTests.MockQuadtreeItem>(new RectangleF(0, 0, width, height));

        var live = new List<QuadtreeTests.MockQuadtreeItem>();
        var nextId = 0;
        for (var i = 0; i < ItemCount; i++)
        {
            var item = RandomItem(random, nextId++, width, height);
            if (tree.Insert(item))
            {
                live.Add(item);
            }
        }

        // Churn: remove, re-insert under a new rectangle, and insert new items, so nodes split and parents keep data.
        for (var i = 0; i < ItemCount; i++)
        {
            var index = random.Next(live.Count);
            var old = live[index];
            tree.Remove(old);
            live.RemoveAt(index);

            var replacement = RandomItem(random, old.Id, width, height);
            if (tree.Insert(replacement))
            {
                live.Add(replacement);
            }
        }

        var results = new List<QuadtreeTests.MockQuadtreeItem>();
        for (var q = 0; q < QueryCount; q++)
        {
            var searcher = live[random.Next(live.Count)];
            var center = TransformAt(
                (float)(-0.2 * width + random.NextDouble() * 1.4 * width),
                (float)(-0.2 * height + random.NextDouble() * 1.4 * height));
            var radius = q switch
            {
                _ when q % 10 == 0 => 0f,
                _ when q % 10 == 1 => (float)(random.NextDouble() * 2 * Math.Max(width, height)),
                _ => (float)(random.NextDouble() * 120),
            };
            var filter = q % 2 == 0 ? null : new Predicate<QuadtreeTests.MockQuadtreeItem>(item => item.Id % 2 == 0);

            var expected = filter == null
                ? tree.FindNearby(searcher, center, radius).ToArray()
                : tree.FindNearby(searcher, center, radius, filter).ToArray();

            results.Clear();
            tree.FindNearbyInto(searcher, center, radius, filter, results);

            AssertSameSequence(expected, results);
        }
    }

    [Fact]
    public void FindNearbyInto_CandidateFilterReentersSameTree()
    {
        var random = new Random(Seed + 1);
        const float width = 500;
        const float height = 500;
        var tree = new Quadtree<QuadtreeTests.MockQuadtreeItem>(new RectangleF(0, 0, width, height));
        for (var i = 0; i < 400; i++)
        {
            tree.Insert(RandomItem(random, i, width, height));
        }

        var searcher = RandomItem(random, -1, width, height);
        var center = TransformAt(width / 2, height / 2);
        const float radius = 300;

        var expectedOuter = tree.FindNearby(searcher, center, radius, item => item.Id % 2 == 0).ToArray();
        var expectedInner = tree.FindNearby(searcher, center, 60).ToArray();
        Assert.NotEmpty(expectedOuter);
        Assert.NotEmpty(expectedInner);

        var inner = new List<QuadtreeTests.MockQuadtreeItem>();
        var reentered = false;
        var outer = new List<QuadtreeTests.MockQuadtreeItem>();
        tree.FindNearbyInto(searcher, center, radius, item =>
        {
            if (!reentered)
            {
                reentered = true;
                tree.FindNearbyInto(searcher, center, 60, null, inner);
            }

            return item.Id % 2 == 0;
        }, outer);

        Assert.True(reentered);
        AssertSameSequence(expectedInner, inner);
        AssertSameSequence(expectedOuter, outer);
    }

    [Fact]
    public void FindNearbyInto_QueryOutsideBoundsReturnsNothing()
    {
        var random = new Random(Seed + 2);
        var tree = new Quadtree<QuadtreeTests.MockQuadtreeItem>(new RectangleF(0, 0, 300, 300));
        for (var i = 0; i < 200; i++)
        {
            tree.Insert(RandomItem(random, i, 300, 300));
        }

        var searcher = RandomItem(random, -1, 300, 300);
        var center = TransformAt(-5000, -5000);

        Assert.Empty(tree.FindNearby(searcher, center, 10));

        var results = new List<QuadtreeTests.MockQuadtreeItem>();
        tree.FindNearbyInto(searcher, center, 10, null, results);
        Assert.Empty(results);
    }
}
