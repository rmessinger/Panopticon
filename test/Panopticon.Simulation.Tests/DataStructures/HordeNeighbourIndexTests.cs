using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.DataStructures;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.DataStructures;

// Shares the SerialGameTests collection with the other Game-creating tests, since only one Game may exist at a time.
[Collection("SerialGameTests")]
public class HordeNeighbourIndexTests
{
    private const int Seed = 4201;
    private const int RandomPairCount = 10_000;
    private const int RoundCount = 200;
    private const int SedanUpdateRate = 31;
    private const string RedGuardName = "ChinaInfantryRedGuard";
    private const string BattleMasterName = "ChinaTankBattleMaster";
    private const string NonHordeName = "ChinaInfantryHacker";

    private static readonly float[] QueryRadii = { 30f, 60f, 17.5f };

    [Fact]
    public void QueryBounds_AndRoughCircles_MatchCollider()
    {
        var random = new Random(Seed);

        for (var i = 0; i < RandomPairCount; i++)
        {
            var transform = RandomTransform(random);
            var radius = RandomFloat(random, 0f, 100f);
            AssertBitEqual(new SphereCollider(transform, radius).WorldBounds, SphereCollider.QueryBounds(transform, radius));
        }

        var touching = 0;
        var apart = 0;
        for (var i = 0; i < RandomPairCount; i++)
        {
            var first = RandomTransform(random);
            var second = RandomTransform(random);
            second.Translation = first.Translation + new Vector3(RandomFloat(random, -60f, 60f), RandomFloat(random, -60f, 60f), RandomFloat(random, -5f, 5f));
            var a = new SphereCollider(first, RandomFloat(random, 0f, 40f));
            var b = new SphereCollider(second, RandomFloat(random, 0f, 40f));

            foreach (var twoDimensional in new[] { false, true })
            {
                var expected = a.Intersects(b, twoDimensional);
                Assert.Equal(expected, SphereCollider.RoughCirclesTouch(a.WorldBounds, b.WorldBounds, twoDimensional));
                if (expected)
                {
                    touching++;
                }
                else
                {
                    apart++;
                }
            }
        }

        Assert.True(touching > 0 && apart > 0, $"Pairs did not cover both outcomes (touching {touching}, apart {apart})");
    }

    [Fact]
    public void BoundsIntersectsCircle_MatchesRectangleFIntersects_RandomizedCases()
    {
        var random = new Random(Seed);
        var cornerCases = 0;
        var cornerAccepts = 0;
        var cornerRejects = 0;
        var accepts = 0;
        var rejects = 0;

        for (var i = 0; i < RandomPairCount * 2; i++)
        {
            var bounds = new RectangleF(
                RandomFloat(random, -500f, 500f),
                RandomFloat(random, -500f, 500f),
                RandomFloat(random, 1f, 200f),
                RandomFloat(random, 1f, 200f));
            float radius;
            Vector2 center;
            if (i % 4 == 0)
            {
                // Diagonally outside a corner but within the axis reach, the branch the helper optimizes.
                radius = RandomFloat(random, 0.5f, 100f);
                var outwardX = RandomFloat(random, 0.01f, 1f) * radius;
                var outwardY = RandomFloat(random, 0.01f, 1f) * radius;
                center = new Vector2(
                    random.Next(2) == 0 ? bounds.Right + outwardX : bounds.X - outwardX,
                    random.Next(2) == 0 ? bounds.Bottom + outwardY : bounds.Y - outwardY);
            }
            else
            {
                radius = RandomFloat(random, 0f, 150f);
                center = new Vector2(RandomFloat(random, -800f, 800f), RandomFloat(random, -800f, 800f));
            }

            var expected = bounds.Intersects(center, radius);
            var actual = HordeNeighbourIndex.BoundsIntersectsCircle(bounds, center, radius);
            Assert.True(expected == actual, $"Case {i}: bounds {bounds} center {center} radius {radius}: expected {expected}, actual {actual}");

            if (expected)
            {
                accepts++;
            }
            else
            {
                rejects++;
            }

            if (ReachesCornerPath(bounds, center, radius))
            {
                cornerCases++;
                if (expected)
                {
                    cornerAccepts++;
                }
                else
                {
                    cornerRejects++;
                }
            }
        }

        Assert.True(cornerCases > 4000, $"Corner path coverage too low: {cornerCases}");
        Assert.True(cornerAccepts > 0 && cornerRejects > 0, $"Corner outcomes did not cover both sides (accepts {cornerAccepts}, rejects {cornerRejects})");
        Assert.True(accepts > 0 && rejects > 0, $"Outcomes did not cover both sides (accepts {accepts}, rejects {rejects})");
    }

    [Fact]
    public void BoundsIntersectsCircle_MatchesRectangleFIntersects_RawFloatBitCases()
    {
        var random = new Random(Seed + 1);

        for (var i = 0; i < RandomPairCount / 2; i++)
        {
            var bounds = new RectangleF(RandomBits(random), RandomBits(random), RandomBits(random), RandomBits(random));
            var center = new Vector2(RandomBits(random), RandomBits(random));
            var radius = RandomBits(random);

            var expected = bounds.Intersects(center, radius);
            var actual = HordeNeighbourIndex.BoundsIntersectsCircle(bounds, center, radius);
            Assert.True(
                expected == actual,
                $"Case {i}: bounds X {BitString(bounds.X)} Y {BitString(bounds.Y)} width {BitString(bounds.Width)} height {BitString(bounds.Height)} "
                + $"center X {BitString(center.X)} Y {BitString(center.Y)} radius {BitString(radius)}: expected {expected}, actual {actual}");
        }
    }

    [Fact]
    public void BoundsIntersectsCircle_MatchesRectangleFIntersects_AdjacentFloatTangencies()
    {
        // Exact float tangencies: dx * dx + dy * dy == radius * radius without rounding.
        var tangencies = new[]
        {
            (0.75f, 1f, 1.25f),
            (1.5f, 2f, 2.5f),
            (3f, 4f, 5f),
            (6f, 8f, 10f),
            (5f, 12f, 13f),
            (9f, 12f, 15f),
            (7f, 24f, 25f),
            (20f, 21f, 29f),
            (30f, 40f, 50f),
            (60f, 80f, 100f),
            (300f, 400f, 500f),
            (3000f, 4000f, 5000f),
        };
        var ulpSteps = new[] { -32, -2, -1, 0, 1, 2, 32 };
        var cases = 0;
        var accepts = 0;
        var rejects = 0;

        foreach (var (dx, dy, radius) in tangencies)
        {
            foreach (var signX in new[] { 1f, -1f })
            {
                foreach (var signY in new[] { 1f, -1f })
                {
                    foreach (var axis in new[] { 0, 1, 2 })
                    {
                        foreach (var ulps in ulpSteps)
                        {
                            var cornerX = Nudge(dx, axis == 0 ? ulps : 0);
                            var cornerY = Nudge(dy, axis == 1 ? ulps : 0);
                            var cornerRadius = Nudge(radius, axis == 2 ? ulps : 0);
                            if (cornerX <= 0f || cornerY <= 0f || cornerRadius <= 0f)
                            {
                                continue;
                            }

                            var bounds = new RectangleF(0f, 0f, 64f, 64f);
                            var center = new Vector2(
                                signX > 0 ? bounds.Right + cornerX : bounds.X - cornerX,
                                signY > 0 ? bounds.Bottom + cornerY : bounds.Y - cornerY);

                            var expected = bounds.Intersects(center, cornerRadius);
                            var actual = HordeNeighbourIndex.BoundsIntersectsCircle(bounds, center, cornerRadius);
                            cases++;
                            if (expected)
                            {
                                accepts++;
                            }
                            else
                            {
                                rejects++;
                            }

                            Assert.True(
                                expected == actual,
                                $"dx {BitString(cornerX)} dy {BitString(cornerY)} radius {BitString(cornerRadius)} "
                                + $"signX {signX} signY {signY} axis {axis} ulps {ulps}: expected {expected}, actual {actual}");
                        }
                    }
                }
            }
        }

        Assert.True(cases >= 1000, $"Tangency case count too low: {cases}");
        Assert.True(accepts > 0 && rejects > 0, $"Tangency outcomes did not cover both sides (accepts {accepts}, rejects {rejects})");
    }

    [Fact]
    public void BoundsIntersectsCircle_MatchesRectangleFIntersects_ExceptionalValues()
    {
        var exceptional = new[]
        {
            float.NaN,
            float.PositiveInfinity,
            float.NegativeInfinity,
            float.MaxValue,
            float.MinValue,
            float.Epsilon,
            0f,
            -0f,
            1f,
            -1f,
            4f,
            -4f,
        };

        // Baselines: exact tangency (band fallback), fast accept, fast reject, both corner sides, huge magnitudes.
        var baselines = new[]
        {
            (Bounds: new RectangleF(0f, 0f, 64f, 64f), Center: new Vector2(67f, 68f), Radius: 5f),
            (Bounds: new RectangleF(0f, 0f, 64f, 64f), Center: new Vector2(70f, 72f), Radius: 100f),
            (Bounds: new RectangleF(0f, 0f, 64f, 64f), Center: new Vector2(68f, 68f), Radius: 10f),
            (Bounds: new RectangleF(-30f, -30f, 64f, 64f), Center: new Vector2(40f, -42f), Radius: 14f),
            (Bounds: new RectangleF(0f, 0f, 64f, 64f), Center: new Vector2(1e19f, 1e19f), Radius: 1e19f),
        };

        var cases = 0;

        void AssertMatches(RectangleF bounds, Vector2 center, float radius)
        {
            cases++;
            var expected = bounds.Intersects(center, radius);
            var actual = HordeNeighbourIndex.BoundsIntersectsCircle(bounds, center, radius);
            Assert.True(expected == actual, $"bounds {bounds} center {center} radius {BitString(radius)}: expected {expected}, actual {actual}");
        }

        foreach (var baseline in baselines)
        {
            foreach (var value in exceptional)
            {
                AssertMatches(new RectangleF(value, baseline.Bounds.Y, baseline.Bounds.Width, baseline.Bounds.Height), baseline.Center, baseline.Radius);
                AssertMatches(new RectangleF(baseline.Bounds.X, value, baseline.Bounds.Width, baseline.Bounds.Height), baseline.Center, baseline.Radius);
                AssertMatches(new RectangleF(baseline.Bounds.X, baseline.Bounds.Y, value, baseline.Bounds.Height), baseline.Center, baseline.Radius);
                AssertMatches(new RectangleF(baseline.Bounds.X, baseline.Bounds.Y, baseline.Bounds.Width, value), baseline.Center, baseline.Radius);
                AssertMatches(baseline.Bounds, new Vector2(value, baseline.Center.Y), baseline.Radius);
                AssertMatches(baseline.Bounds, new Vector2(baseline.Center.X, value), baseline.Radius);
                AssertMatches(baseline.Bounds, baseline.Center, value);
            }
        }

        // Targeted fallbacks: negative radius or negative dimensions that reach the corner branch, signed zero radius,
        // and NaN coordinate combinations where the axis early-outs cannot decide.
        AssertMatches(new RectangleF(0f, 0f, 64f, 64f), new Vector2(float.NaN, float.NaN), -10f);
        AssertMatches(new RectangleF(0f, 0f, 64f, 64f), new Vector2(float.NaN, 68f), -0f);
        AssertMatches(new RectangleF(0f, 0f, -64f, 64f), new Vector2(-66f, 68f), 100f);
        AssertMatches(new RectangleF(0f, 0f, 64f, -64f), new Vector2(68f, -66f), 100f);
        AssertMatches(new RectangleF(0f, 0f, -64f, -64f), new Vector2(float.NaN, float.NaN), float.MinValue);

        Assert.True(cases >= 400, $"Exceptional case count too low: {cases}");
    }

    [Fact]
    public void BoundsIntersectsCircle_DoesNotAllocate()
    {
        var bounds = new RectangleF(0f, 0f, 64f, 64f);
        (RectangleF Bounds, Vector2 Center, float Radius)[] cases =
        {
            // Ordinary: decisive accept and reject on both corner sides and the axis early-outs.
            (bounds, new Vector2(68f, 68f), 10f),
            (bounds, new Vector2(-5f, 68f), 10f),
            (bounds, new Vector2(500f, 500f), 10f),
            // Boundary: exact tangency and adjacent floats through the band fallback.
            (bounds, new Vector2(67f, 68f), MathF.BitDecrement(5f)),
            (bounds, new Vector2(67f, 68f), 5f),
            (bounds, new Vector2(67f, 68f), MathF.BitIncrement(5f)),
            // Exceptional: corner-branch fallback inputs.
            (bounds, new Vector2(float.NaN, 68f), 10f),
            (bounds, new Vector2(1e19f, 1e19f), 1e19f),
            (new RectangleF(0f, 0f, -64f, 64f), new Vector2(-66f, 68f), 100f),
            (bounds, new Vector2(70f, 70f), float.MaxValue),
        };

        var warmupHits = 0;
        for (var warmup = 0; warmup < 2; warmup++)
        {
            warmupHits = 0;
            foreach (var (caseBounds, caseCenter, caseRadius) in cases)
            {
                if (HordeNeighbourIndex.BoundsIntersectsCircle(caseBounds, caseCenter, caseRadius))
                {
                    warmupHits++;
                }
            }
        }

        var hits = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var iteration = 0; iteration < 64; iteration++)
        {
            foreach (var (caseBounds, caseCenter, caseRadius) in cases)
            {
                if (HordeNeighbourIndex.BoundsIntersectsCircle(caseBounds, caseCenter, caseRadius))
                {
                    hits++;
                }
            }
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(warmupHits * 64, hits);
        Assert.True(hits > 0 && hits < cases.Length * 64, $"Case set did not cover both outcomes (hits {hits} of {cases.Length * 64})");
    }

    private static float RandomBits(Random random) => BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue));

    private static string BitString(float value) => $"0x{BitConverter.SingleToInt32Bits(value):X8}";

    private static float Nudge(float value, int ulps)
    {
        var result = value;
        for (var i = 0; i < Math.Abs(ulps); i++)
        {
            result = ulps > 0 ? MathF.BitIncrement(result) : MathF.BitDecrement(result);
        }

        return result;
    }

    // Test-side instrumentation mirroring the two axis early-outs, so the coverage counters can verify that the
    // randomized differential reaches the optimized corner branch.
    private static bool ReachesCornerPath(RectangleF bounds, Vector2 center, float radius)
    {
        var halfWidth = bounds.Width / 2.0f;
        var halfHeight = bounds.Height / 2.0f;
        var circleDistanceX = MathF.Abs(center.X - (bounds.X + halfWidth));
        var circleDistanceY = MathF.Abs(center.Y - (bounds.Y + halfHeight));
        return circleDistanceX <= halfWidth + radius
            && circleDistanceY <= halfHeight + radius
            && circleDistanceX > halfWidth
            && circleDistanceY > halfHeight;
    }

    [GameFact(SageGame.CncGenerals)]
    public void FindNeighbours_MatchesQuadtreeAndHordeFilters_RandomizedWorld()
    {
        using var game = StartGame();
        var random = new Random(Seed);
        SpawnPopulation(game, random, 40, allowTwoShapes: true);

        var datas = HordeDatas(game);
        AssertIndexMatchesQuadtree(game, datas);

        for (var round = 0; round < RoundCount; round++)
        {
            RandomOperations(game, random);
            game.GameLogic.Update();
            AssertIndexMatchesQuadtree(game, datas);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void Index_MatchesQuadtree_AfterSaveLoad()
    {
        using var game = StartGame();
        var random = new Random(Seed + 1);
        // The save format holds exactly one geometry shape per object, so two-shape variants are not saved here.
        SpawnPopulation(game, random, 40, allowTwoShapes: false);
        for (var i = 0; i < 10; i++)
        {
            game.GameLogic.Update();
        }

        var datas = HordeDatas(game);
        var bytes = Save(game);
        Load(game, bytes);

        AssertIndexMatchesQuadtree(game, datas);
        for (var frame = 0; frame < SedanUpdateRate * 3; frame++)
        {
            game.GameLogic.Update();
            AssertIndexMatchesQuadtree(game, datas);
        }
    }

    private static void AssertIndexMatchesQuadtree(Game game, HordeUpdateModuleData[] datas)
    {
        var quadtree = (HordeNeighbourQuadtree)game.Scene3D.Quadtree;
        var hordes = game.Scene3D.GameObjects.Objects.Where(o => o.HordeUpdate != null && !o.IsDestroyed).ToList();

        Assert.Equal(hordes.Count, quadtree.Index.Count);
        foreach (var horde in hordes)
        {
            var entry = quadtree.Index.GetEntry(horde);
            Assert.NotNull(entry);
            Assert.Same(horde.Owner, entry.Value.Owner);
        }

        var quadtreeResults = new List<GameObject>();
        var indexResults = new List<HordeUpdate>();
        foreach (var searcher in hordes)
        {
            foreach (var radius in QueryRadii)
            {
                foreach (var data in datas)
                {
                    quadtreeResults.Clear();
                    quadtree.FindNearbyInto(searcher, searcher.Transform, radius, null, quadtreeResults);
                    var expected = new HashSet<HordeUpdate>();
                    foreach (var candidate in quadtreeResults)
                    {
                        if (OracleMatches(candidate, searcher, data))
                        {
                            expected.Add(candidate.FindBehavior<HordeUpdate>());
                        }
                    }

                    quadtree.Index.FindNeighbours(searcher, data, radius, indexResults);
                    Assert.Equal(indexResults.Count, indexResults.Distinct().Count());
                    Assert.True(
                        expected.SetEquals(indexResults),
                        $"Searcher {searcher.Id.Index} radius {radius} exact {data.ExactMatch}: expected {expected.Count}, actual {indexResults.Count}");
                }
            }
        }
    }

    // Written from HordeUpdate.MatchesAlliance and MatchesType, not from the index helpers under test.
    private static bool OracleMatches(GameObject candidate, GameObject searcher, HordeUpdateModuleData data)
    {
        var alliance = !data.AlliesOnly || candidate.Owner == searcher.Owner || candidate.Owner.Allies.Contains(searcher.Owner);
        var type = data.ExactMatch
            ? candidate.Definition == searcher.Definition
            : candidate.FindBehavior<HordeUpdate>() != null && candidate.Definition.KindOf.Intersects(data.KindOf);
        return alliance && type;
    }

    private static void SpawnPopulation(Game game, Random random, int count, bool allowTwoShapes)
    {
        var redGuard = game.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
        var battleMaster = game.AssetStore.ObjectDefinitions.GetByName(BattleMasterName);
        var nonHorde = game.AssetStore.ObjectDefinitions.GetByName(NonHordeName);

        for (var i = 0; i < count; i++)
        {
            var owner = RandomPlayer(game, random);
            var position = ClusterPosition(random);
            switch (i % 8)
            {
                case 0:
                case 1:
                case 2:
                case 3:
                    Spawn(game, redGuard, owner, position);
                    break;

                case 4:
                case 5:
                    Spawn(game, battleMaster, owner, position);
                    break;

                case 6:
                    Spawn(game, nonHorde, owner, position);
                    break;

                default:
                    CreateVariant(game, redGuard, owner, position, twoShapes: allowTwoShapes && i % 16 == 15);
                    break;
            }
        }
    }

    private static void RandomOperations(Game game, Random random)
    {
        var scene = game.Scene3D;
        var players = scene.Players;

        for (var op = 0; op < 3; op++)
        {
            // Destroyed objects must not be moved back into the quadtree, so the live set is read per operation.
            var live = scene.GameObjects.Objects.Where(o => !o.IsDestroyed).ToList();
            switch (random.Next(7))
            {
                case 0:
                    var redGuard = game.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
                    var master = game.AssetStore.ObjectDefinitions.GetByName(BattleMasterName);
                    Spawn(game, random.Next(2) == 0 ? redGuard : master, RandomPlayer(game, random), ClusterPosition(random));
                    break;

                case 1:
                    if (live.Count > 0)
                    {
                        var mover = live[random.Next(live.Count)];
                        mover.UpdateTransform(mover.Translation + new Vector3(RandomFloat(random, -12f, 12f), RandomFloat(random, -12f, 12f), 0), null);
                        mover.UpdateColliders();
                    }

                    break;

                case 2:
                    if (live.Count > 0)
                    {
                        var teleported = live[random.Next(live.Count)];
                        var bounds = ((HordeNeighbourQuadtree)scene.Quadtree).Bounds;
                        teleported.UpdateTransform(
                            new Vector3(
                                RandomFloat(random, bounds.X + 20f, bounds.Right - 20f),
                                RandomFloat(random, bounds.Y + 20f, bounds.Bottom - 20f),
                                0),
                            null);
                        teleported.UpdateColliders();
                    }

                    break;

                case 3:
                    if (live.Count > 0)
                    {
                        scene.GameObjects.DestroyObject(live[random.Next(live.Count)]);
                    }

                    break;

                case 4:
                    if (live.Count > 0)
                    {
                        live[random.Next(live.Count)].Owner = RandomPlayer(game, random);
                    }

                    break;

                case 5:
                    var allyFrom = players[random.Next(players.Count)];
                    var allyTo = players[random.Next(players.Count)];
                    if (!ReferenceEquals(allyFrom, allyTo))
                    {
                        allyFrom.Allies.Add(allyTo);
                    }

                    break;

                default:
                    var dropFrom = players[random.Next(players.Count)];
                    var dropTo = players[random.Next(players.Count)];
                    dropFrom.Allies.Remove(dropTo);
                    break;
            }
        }

        scene.GameObjects.DeleteDestroyed();
    }

    private static void CreateVariant(Game game, ObjectDefinition definition, Player owner, Vector3 position, bool twoShapes)
    {
        var scene = game.Scene3D;
        var obj = scene.GameObjects.CreateObject(definition, owner);

        // The object is not yet placed at its final position, so the quadtree must not hold its creation-time bounds.
        scene.Quadtree.Remove(obj);
        if (twoShapes)
        {
            var extra = obj.Geometry.Shapes[0].Clone();
            extra.Geometry = obj.Geometry;
            extra.Offset = new Vector3(6f, 0f, 0f);
            obj.Geometry.Shapes.Add(extra);
        }
        else
        {
            obj.Geometry.Shapes[0].Type = GeometryType.Sphere;
        }

        obj.RebuildColliders();
        obj.UpdateTransform(position, null);
        obj.UpdateColliders();
    }

    private static void Spawn(Game game, ObjectDefinition definition, Player owner, Vector3 position)
    {
        var obj = game.Scene3D.GameObjects.CreateObject(definition, owner);
        obj.UpdateTransform(position, null);
        obj.UpdateColliders();
    }

    private static Player RandomPlayer(Game game, Random random)
    {
        var players = game.Scene3D.Players;
        return players[random.Next(players.Count)];
    }

    private static Vector3 ClusterPosition(Random random) => new(RandomFloat(random, 600f, 760f), RandomFloat(random, 600f, 760f), 0f);

    private static HordeUpdateModuleData[] HordeDatas(Game game)
    {
        var datas = new[]
        {
            HordeData(game.AssetStore.ObjectDefinitions.GetByName(RedGuardName)),
            HordeData(game.AssetStore.ObjectDefinitions.GetByName(BattleMasterName)),
        };
        Assert.NotEqual(datas[0].ExactMatch, datas[1].ExactMatch);
        return datas;
    }

    private static HordeUpdateModuleData HordeData(ObjectDefinition definition) =>
        definition.Behaviors.Values.Select(m => m.Data).OfType<HordeUpdateModuleData>().Single();

    private static Transform RandomTransform(Random random)
    {
        var translation = new Vector3(RandomFloat(random, -400f, 400f), RandomFloat(random, -400f, 400f), RandomFloat(random, -10f, 40f));
        var rotation = Quaternion.CreateFromYawPitchRoll(RandomFloat(random, -3.2f, 3.2f), RandomFloat(random, -3.2f, 3.2f), RandomFloat(random, -3.2f, 3.2f));
        var scale = random.Next(4) == 0 ? 1f : RandomFloat(random, 0.5f, 3f);
        return new Transform(translation, rotation, scale);
    }

    private static float RandomFloat(Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);

    private static void AssertBitEqual(BoundingSphere expected, BoundingSphere actual)
    {
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Center.X), BitConverter.SingleToInt32Bits(actual.Center.X));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Center.Y), BitConverter.SingleToInt32Bits(actual.Center.Y));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Center.Z), BitConverter.SingleToInt32Bits(actual.Center.Z));
        Assert.Equal(BitConverter.SingleToInt32Bits(expected.Radius), BitConverter.SingleToInt32Bits(actual.Radius));
    }

    private static byte[] Save(Game game)
    {
        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, game))
        {
            game.GameLogic.Persist(writer);
        }

        return stream.ToArray();
    }

    private static void Load(Game game, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new StateReader(stream, game);
        game.GameLogic.Persist(reader);
    }

    private static Game StartGame()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);

        var playerSettings = new PlayerSetting[]
        {
            new(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.IsLogicRunning = false;
        return game;
    }
}
