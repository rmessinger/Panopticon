using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.DataStructures;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.DataStructures;

public class QuadtreeSingleColliderTests
{
    private const int Seed = 1232;
    private const int ItemCount = 400;
    private const int QueryCount = 400;
    private const float TreeSize = 1000;

    private static readonly RectangleF TreeBounds = new(0, 0, TreeSize, TreeSize);

    // Records every collider passed to Intersects(Collider, bool) with this instance as the query side.
    private sealed class CountingBox : BoxCollider
    {
        public CountingBox(RectangleF rect) : base(rect)
        {
        }

        public List<Collider> Others { get; } = new();

        public override bool Intersects(Collider other, bool twoDimensional = false)
        {
            Others.Add(other);
            return base.Intersects(other, twoDimensional);
        }
    }

    private sealed class TestItem : ICollidable
    {
        public TestItem(int id, Collider roughCollider, List<Collider> colliders)
        {
            Id = id;
            RoughCollider = roughCollider;
            Colliders = colliders;
        }

        public int Id { get; }
        public Collider RoughCollider { get; }
        public List<Collider> Colliders { get; }
        public Vector3 Translation => Vector3.Zero;

        // Mirrors GameObject.CollidesWith.
        public bool CollidesWith(ICollidable other, bool twoDimensional)
        {
            if (!RoughCollider.Intersects(other.RoughCollider, twoDimensional))
            {
                return false;
            }

            foreach (var collider in Colliders)
            {
                foreach (var otherCollider in other.Colliders)
                {
                    if (collider.Intersects(otherCollider, twoDimensional))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    // Reference for the pre-change predicate: rough test and per-collider loop run unconditionally.
    private static bool OldMatch(TestItem item, Collider collider, TestItem? searcher, bool twoDimensional, bool hasToCollideWithSearcher, Predicate<TestItem>? filter)
    {
        if (filter != null && !filter(item))
        {
            return false;
        }

        if (!collider.Intersects(item.RoughCollider.AxisAlignedBoundingArea))
        {
            return false;
        }

        if (searcher != null)
        {
            if (ReferenceEquals(item, searcher))
            {
                return false;
            }

            if (hasToCollideWithSearcher)
            {
                return searcher.CollidesWith(item, twoDimensional);
            }
        }

        if (collider.Intersects(item.RoughCollider))
        {
            foreach (var c in item.Colliders)
            {
                if (collider.Intersects(c, twoDimensional))
                {
                    return true;
                }
            }
        }

        return false;
    }

    [Fact]
    public void SameInstanceSoleCollider_RunsOnePreciseTest()
    {
        var box = new BoxCollider(new RectangleF(10, 10, 10, 10));
        var item = new TestItem(1, box, new List<Collider> { box });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(item));

        var query = new CountingBox(new RectangleF(15, 15, 1, 1));
        var results = tree.Find(query, null!).ToList();

        Assert.Single(results);
        Assert.Same(item, results[0]);
        Assert.Single(query.Others);
        Assert.Same(box, query.Others[0]);
    }

    [Fact]
    public void SameInstanceSoleCollider_RoughMissRunsNoSecondTest()
    {
        // Sphere of radius 5 at (100, 100): the query lies inside its axis-aligned area but outside the sphere.
        var sphere = new SphereCollider(new Transform(new Vector3(100, 100, 0), Quaternion.Identity), 5f);
        var item = new TestItem(1, sphere, new List<Collider> { sphere });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(item));

        var query = new CountingBox(new RectangleF(104.5f, 104.5f, 0.5f, 0.5f));
        var results = tree.Find(query, null!).ToList();

        Assert.Empty(results);
        Assert.Single(query.Others);
        Assert.Same(sphere, query.Others[0]);
    }

    [Fact]
    public void SoleDifferentCollider_StillRunsChildTest()
    {
        var rough = new BoxCollider(new RectangleF(10, 10, 10, 10));
        var sole = new BoxCollider(new RectangleF(10, 10, 10, 10));
        var item = new TestItem(1, rough, new List<Collider> { sole });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(item));

        var query = new CountingBox(new RectangleF(15, 15, 1, 1));
        var results = tree.Find(query, null!).ToList();

        Assert.Single(results);
        Assert.Equal(2, query.Others.Count);
        Assert.Same(rough, query.Others[0]);
        Assert.Same(sole, query.Others[1]);
    }

    [Fact]
    public void SoleDifferentCollider_ChildMissReturnsNothing()
    {
        var rough = new BoxCollider(new RectangleF(10, 10, 40, 40));
        var sole = new BoxCollider(new RectangleF(10, 10, 2, 2));
        var item = new TestItem(1, rough, new List<Collider> { sole });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(item));

        var query = new CountingBox(new RectangleF(40, 40, 1, 1));
        var results = tree.Find(query, null!).ToList();

        Assert.Empty(results);
        Assert.Equal(2, query.Others.Count);
        Assert.Same(rough, query.Others[0]);
        Assert.Same(sole, query.Others[1]);
    }

    [Fact]
    public void MultiCollider_ShortCircuitsAfterFirstHit()
    {
        var rough = new BoxCollider(new RectangleF(10, 10, 40, 40));
        var first = new BoxCollider(new RectangleF(40, 40, 2, 2));
        var second = new BoxCollider(new RectangleF(40, 40, 2, 2));
        var item = new TestItem(1, rough, new List<Collider> { first, second });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(item));

        var query = new CountingBox(new RectangleF(40, 40, 1, 1));
        var results = tree.Find(query, null!).ToList();

        Assert.Single(results);
        Assert.Equal(2, query.Others.Count);
        Assert.Same(rough, query.Others[0]);
        Assert.Same(first, query.Others[1]);
    }

    [Fact]
    public void MultiCollider_TestsEachColliderUntilHit()
    {
        var rough = new BoxCollider(new RectangleF(10, 10, 40, 40));
        var miss = new BoxCollider(new RectangleF(10, 10, 2, 2));
        var hit = new BoxCollider(new RectangleF(40, 40, 2, 2));
        var item = new TestItem(1, rough, new List<Collider> { miss, hit });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(item));

        var query = new CountingBox(new RectangleF(40, 40, 1, 1));
        var results = tree.Find(query, null!).ToList();

        Assert.Single(results);
        Assert.Equal(3, query.Others.Count);
        Assert.Same(rough, query.Others[0]);
        Assert.Same(miss, query.Others[1]);
        Assert.Same(hit, query.Others[2]);
    }

    [Fact]
    public void MultiCollider_RoughMissSkipsColliderLoop()
    {
        // Sphere of radius 5 at (100, 100): its axis-aligned area is 95..105, but the query lies outside the sphere.
        var rough = new SphereCollider(new Transform(new Vector3(100, 100, 0), Quaternion.Identity), 5f);
        var inside = new BoxCollider(new RectangleF(104, 104, 1, 1));
        var item = new TestItem(1, rough, new List<Collider> { inside, new BoxCollider(new RectangleF(104, 104, 1, 1)) });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(item));

        var query = new CountingBox(new RectangleF(104.5f, 104.5f, 0.5f, 0.5f));
        var results = tree.Find(query, null!).ToList();

        Assert.Empty(results);
        Assert.Single(query.Others);
        Assert.Same(rough, query.Others[0]);
    }

    [Fact]
    public void SearcherIsExcludedFromResults()
    {
        var searcherBox = new BoxCollider(new RectangleF(10, 10, 20, 20));
        var searcher = new TestItem(1, searcherBox, new List<Collider> { searcherBox });
        var otherBox = new BoxCollider(new RectangleF(20, 20, 20, 20));
        var other = new TestItem(2, otherBox, new List<Collider> { otherBox });
        var tree = new Quadtree<TestItem>(TreeBounds);
        Assert.True(tree.Insert(searcher));
        Assert.True(tree.Insert(other));

        var withoutCollision = tree.Find(searcher.RoughCollider, searcher, false, false).ToList();
        Assert.Single(withoutCollision);
        Assert.Same(other, withoutCollision[0]);

        var withCollision = tree.Find(searcher.RoughCollider, searcher, false, true).ToList();
        Assert.Single(withCollision);
        Assert.Same(other, withCollision[0]);
    }

    [Fact]
    public void RandomizedQueries_MatchOldPredicateReference()
    {
        var random = new Random(Seed);
        var tree = new Quadtree<TestItem>(TreeBounds);
        var inserted = new List<TestItem>();
        for (var id = 0; id < ItemCount; id++)
        {
            var item = RandomItem(random, id);
            if (tree.Insert(item))
            {
                inserted.Add(item);
            }
        }

        Assert.NotEmpty(inserted);

        var results = new List<TestItem>();
        for (var q = 0; q < QueryCount; q++)
        {
            var twoDimensional = random.Next(2) == 0;
            var hasToCollide = random.Next(2) == 0;
            var searcher = random.Next(4) == 0 ? null : inserted[random.Next(inserted.Count)];
            var transform = new Transform(new Vector3(RandomFloat(random, -100, TreeSize + 100), RandomFloat(random, -100, TreeSize + 100), 0), Quaternion.Identity);
            var radius = RandomFloat(random, 0, 150);
            var filter = q % 3 == 0 ? new Predicate<TestItem>(item => item.Id % 2 == 0) : null;

            Collider query = q % 2 == 0
                ? new SphereCollider(transform, radius)
                : new BoxCollider(RandomRect(random, 200));

            var expected = inserted.Where(item => OldMatch(item, query, searcher, twoDimensional, hasToCollide, null));
            AssertSameItems(expected, tree.Find(query, searcher!, twoDimensional, hasToCollide));

            var obj = inserted[random.Next(inserted.Count)];
            var sphere = new SphereCollider(transform, radius);
            var nearbyExpected = inserted.Where(item => OldMatch(item, sphere, obj, true, false, filter));

            AssertSameItems(nearbyExpected, tree.FindNearby(obj, transform, radius, filter!));

            results.Clear();
            tree.FindNearbyInto(obj, transform, radius, filter!, results);
            AssertSameItems(nearbyExpected, results);
        }
    }

    private static void AssertSameItems(IEnumerable<TestItem> expected, IEnumerable<TestItem> actual)
    {
        var expectedIds = expected.Select(item => item.Id).OrderBy(id => id).ToList();
        var actualIds = actual.Select(item => item.Id).OrderBy(id => id).ToList();
        Assert.Equal(expectedIds, actualIds);
    }

    private static TestItem RandomItem(Random random, int id)
    {
        var rect = RandomRect(random, 40);
        var kind = random.Next(10);
        if (kind < 4)
        {
            var box = new BoxCollider(rect);
            return new TestItem(id, box, new List<Collider> { box });
        }

        var center = new Vector3(rect.X + rect.Width / 2, rect.Y + rect.Height / 2, 0);
        var radius = MathF.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) / 2;
        var rough = new SphereCollider(new Transform(center, Quaternion.Identity), radius);
        if (kind == 4)
        {
            return new TestItem(id, rough, new List<Collider> { rough });
        }

        if (kind < 7)
        {
            return new TestItem(id, rough, new List<Collider> { SubBox(random, rect) });
        }

        var colliders = new List<Collider>();
        var count = 2 + random.Next(2);
        for (var i = 0; i < count; i++)
        {
            colliders.Add(SubBox(random, rect));
        }

        return new TestItem(id, rough, colliders);
    }

    private static BoxCollider SubBox(Random random, RectangleF rect)
    {
        var halfWidth = rect.Width / 2;
        var halfHeight = rect.Height / 2;
        return new BoxCollider(new RectangleF(
            rect.X + RandomFloat(random, 0, halfWidth),
            rect.Y + RandomFloat(random, 0, halfHeight),
            halfWidth,
            halfHeight));
    }

    private static RectangleF RandomRect(Random random, float maxSide)
    {
        var width = 2 + RandomFloat(random, 0, maxSide);
        var height = 2 + RandomFloat(random, 0, maxSide);
        var x = RandomFloat(random, 0, TreeSize - width);
        var y = RandomFloat(random, 0, TreeSize - height);
        return new RectangleF(x, y, width, height);
    }

    private static float RandomFloat(Random random, float min, float max) => min + (float)(random.NextDouble() * (max - min));
}
