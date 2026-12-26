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
