using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.DataStructures;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.DataStructures;

// Compares the attack-move search through the attack-awareness grid with the base quadtree search it replaces.
// Shares the SerialGameTests collection with the other Game-creating tests, since only one Game may exist at a time.
[Collection("SerialGameTests")]
public sealed class AttackAwarenessGridTests
{
    private const int Seed = 5301;
    private const int Rounds = 240;
    private const int ComparisonsPerRound = 12;
    private const int InitialPopulation = 40;
    private const int MaximumLive = 160;
    private const int MinimumMatches = 200;
    private const uint ExtraPlayerId = 64;
    private const float LongRange = 1200f;
    private const string InfantryName = "ChinaInfantryRedGuard";
    private const string TankName = "AmericaTankCrusader";
    private const string StructureName = "AmericaBarracks";
    private const string AircraftName = "ChinaJetMiG";

    private static readonly float[] SearchRanges = { 60f, 120f, 200f, 300f, 600f, 1200f, 2000f };
    private static readonly string[] DefinitionNames = { InfantryName, TankName, StructureName, AircraftName };
    private static readonly Vector3 SpotterPosition = new(301f, 650f, 0f);
    private const int NearestFirstSeeds = 4;
    private const int NearestFirstRounds = 40;
    private const string LargeName = "AmericaCommandCenter";
    private static readonly float[] NearestFirstRanges = { 60f, 120f, 200f, 300f, 600f, 1200f, 2000f, 6000f };

    [GameFact(SageGame.CncGenerals)]
    public void GridSearch_MatchesQuadtreeSearch_RandomizedDifferential()
    {
        using var game = StartGame();
        var random = new Random(Seed);
        var owners = WireHostilities(game, includeExtraPlayer: true);
        var quadtree = (HordeNeighbourQuadtree)game.GameEngine.Quadtree;
        var grid = quadtree.AttackGrid;
        var fallbacksBefore = grid.QuadtreeFallbacks;
        var gridSearchesBefore = grid.SearchCounts.Sum();

        for (var i = 0; i < InitialPopulation; i++)
        {
            Spawn(game, RandomDefinitionName(random), Pick(owners, random), RandomPosition(game, random));
        }

        var comparisons = 0;
        var matches = 0;
        for (var round = 0; round < Rounds; round++)
        {
            for (var op = 0; op < 3; op++)
            {
                RandomOperation(game, random, owners);
            }

            game.Scene3D.GameObjects.DeleteDestroyed();

            for (var c = 0; c < ComparisonsPerRound; c++)
            {
                var searcher = PickSearcher(game, random);
                if (searcher is null)
                {
                    break;
                }

                var range = SearchRanges[random.Next(SearchRanges.Length)];
                var expected = BaseSearch(searcher, range);
                var actual = GridSearch(searcher, range);
                comparisons++;
                if (expected != ObjectId.Invalid)
                {
                    matches++;
                }

                Assert.True(
                    expected == actual,
                    $"Round {round}: searcher {searcher.Id.Index} range {range}: quadtree chose {expected.Index}, grid chose {actual.Index}.");
            }

            game.GameLogic.Update();
        }

        var fallbacks = grid.QuadtreeFallbacks - fallbacksBefore;
        var gridSearches = grid.SearchCounts.Sum() - gridSearchesBefore;
        Assert.True(matches >= MinimumMatches, $"Only {matches} of {comparisons} comparisons found a target; expected at least {MinimumMatches}.");
        Assert.True(fallbacks > 0, "The run never reached a quadtree fallback.");
        Assert.True(gridSearches > fallbacks, $"Grid answered no search directly ({gridSearches} searches, {fallbacks} fallbacks).");
    }

    [GameFact(SageGame.CncGenerals)]
    public void OutOfBoundsEnemy_InReach_FallsBackToQuadtree()
    {
        using var game = StartGame();
        var owners = WireHostilities(game, includeExtraPlayer: false);
        var quadtree = (HordeNeighbourQuadtree)game.GameEngine.Quadtree;
        var bounds = quadtree.Bounds;
        var y = bounds.Y + bounds.Height / 2f;

        var searcher = Spawn(game, InfantryName, owners[0], new Vector3(bounds.Right - 150f, y, 0f));

        // 40 m past the quadtree bounds, so the quadtree refuses the enemy and the grid keeps it out of the tree.
        var enemy = Spawn(game, InfantryName, owners[1], new Vector3(bounds.Right + 40f, y, 0f));
        Assert.True(enemy.Translation.X > bounds.Right);

        var expected = BaseSearch(searcher, 300f);
        var grid = quadtree.AttackGrid;
        var fallbacksBefore = grid.QuadtreeFallbacks;
        var actual = GridSearch(searcher, 300f);

        Assert.Equal(fallbacksBefore + 1, grid.QuadtreeFallbacks);
        Assert.Equal(expected, actual);
    }

    [GameFact(SageGame.CncGenerals)]
    public void ExtraPlayerWithHighId_IsFoundByGrid()
    {
        using var game = StartGame();
        var players = game.Scene3D.Players;
        var extra = new Player(ExtraPlayerId, null, new ColorRgb(0, 0, 255), game);
        Assert.True(extra.Id >= 64);

        var searcher = Spawn(game, InfantryName, players[2], SpotterPosition);
        players[2].Enemies.Clear();
        players[2].Enemies.Add(extra);
        var enemy = Spawn(game, InfantryName, extra, SpotterPosition + new Vector3(200f, 0f, 0f));

        var grid = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;
        var soloBefore = grid.SearchCounts[(int)AttackSearchSource.Solo];
        var fallbacksBefore = grid.QuadtreeFallbacks;

        var expected = BaseSearch(searcher, 300f);
        var actual = GridSearch(searcher, 300f);

        Assert.Equal(enemy.Id, expected);
        Assert.Equal(expected, actual);
        Assert.Equal(soloBefore + 1, grid.SearchCounts[(int)AttackSearchSource.Solo]);
        Assert.Equal(fallbacksBefore, grid.QuadtreeFallbacks);
    }

    [GameFact(SageGame.CncGenerals)]
    public void GridMatchesQuadtree_AfterSaveLoad()
    {
        using var game = StartGame();
        var random = new Random(Seed + 1);
        var owners = WireHostilities(game, includeExtraPlayer: false);

        // JetAIUpdate state is not persistable yet, so aircraft are left out of the save round trip.
        for (var i = 0; i < 60; i++)
        {
            Spawn(game, i % 3 == 0 ? TankName : InfantryName, Pick(owners, random), RandomPosition(game, random));
        }

        for (var frame = 0; frame < 3; frame++)
        {
            game.GameLogic.Update();
        }

        var bytes = Save(game);
        Load(game, bytes);

        var meaningful = AssertGridMatchesQuadtree(game);
        Assert.True(meaningful > 0, "No post-load comparison found a target.");

        for (var frame = 0; frame < 3; frame++)
        {
            game.GameLogic.Update();
        }

        Assert.True(AssertGridMatchesQuadtree(game) > 0, "No post-load-update comparison found a target.");
    }

    [GameFact(SageGame.CncGenerals)]
    public void Reset_EmptiesAttackGrid()
    {
        using var game = StartGame();
        var random = new Random(Seed + 2);
        var owners = WireHostilities(game, includeExtraPlayer: false);
        for (var i = 0; i < InitialPopulation; i++)
        {
            Spawn(game, RandomDefinitionName(random), Pick(owners, random), RandomPosition(game, random));
        }

        game.GameLogic.Update();
        var quadtree = (HordeNeighbourQuadtree)game.GameEngine.Quadtree;
        var grid = quadtree.AttackGrid;
        Assert.True(IndexedCount(grid) > 0, "The grid held no objects before Reset.");

        game.GameLogic.Reset();

        Assert.Same(quadtree, game.GameEngine.Quadtree);
        Assert.Equal(0, IndexedCount(grid));
    }

    // The nearest-first search must return what a scan of every cell within reach returns (Pruning off).
    [GameFact(SageGame.CncGenerals)]
    public void NearestFirst_MatchesFullScan_RandomizedDifferential()
    {
        for (var seed = 0; seed < NearestFirstSeeds; seed++)
        {
            using var game = StartGame();
            var random = new Random(Seed + 100 + seed);
            var owners = WireHostilities(game, includeExtraPlayer: true);
            var grid = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;

            // Even seeds are sparse, odd seeds dense.
            var population = seed % 2 == 0 ? 25 : 90;
            for (var i = 0; i < population; i++)
            {
                SpawnRandom(game, random, owners, large: i % 6 == 0);
            }

            var meaningful = 0;
            for (var round = 0; round < NearestFirstRounds; round++)
            {
                for (var op = 0; op < 3; op++)
                {
                    RandomOperation(game, random, owners);
                }

                SpawnRandom(game, random, owners, large: round % 3 == 0);
                game.Scene3D.GameObjects.DeleteDestroyed();

                for (var c = 0; c < 8; c++)
                {
                    var searcher = PickSearcher(game, random);
                    if (searcher is null)
                    {
                        break;
                    }

                    if (random.Next(4) == 0)
                    {
                        // Search centre beyond the map edge.
                        searcher.UpdateTransform(OutsideBounds(((HordeNeighbourQuadtree)game.GameEngine.Quadtree).Bounds, random), null);
                        searcher.UpdateColliders();
                    }

                    if (random.Next(3) == 0)
                    {
                        SpawnEqualPair(game, random, searcher);
                    }

                    var range = NearestFirstRanges[random.Next(NearestFirstRanges.Length)];
                    var expected = GridSearchWithPruning(searcher, range, grid, pruning: false);
                    var actual = GridSearchWithPruning(searcher, range, grid, pruning: true);
                    if (expected != ObjectId.Invalid)
                    {
                        meaningful++;
                    }

                    Assert.True(
                        expected == actual,
                        $"Seed {seed} round {round}: searcher {searcher.Id.Index} range {range}: full scan chose {expected.Index}, nearest-first chose {actual.Index}.");
                }

                game.GameLogic.Update();
            }

            Assert.True(meaningful > 0, $"Seed {seed}: no comparison found a target.");
            Assert.True(OverflowCount(grid) > 0, $"Seed {seed}: no large object reached the overflow list.");
        }
    }

    // Moved objects keep their old stored centre until refreshed. The nearest-first search must still match a full scan.
    [GameFact(SageGame.CncGenerals)]
    public void MovedAfterPlacement_MatchesFullScan()
    {
        using var game = StartGame();
        var random = new Random(Seed + 4);
        var owners = WireHostilities(game, includeExtraPlayer: false);
        var grid = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;
        for (var i = 0; i < InitialPopulation * 2; i++)
        {
            Spawn(game, RandomDefinitionName(random), Pick(owners, random), RandomPosition(game, random));
        }

        game.GameLogic.Update();

        // Moves without UpdateColliders, so each stored centre stays where the object was refreshed. Lengths cover
        // no move, small moves, moves at the limit and large moves.
        var moved = 0;
        foreach (var unit in game.Scene3D.GameObjects.Objects.Where(o => !o.IsDestroyed && !o.IsEffectivelyDead).ToList())
        {
            var length = (moved % 4) switch
            {
                0 => 0f,
                1 => RandomFloat(random, 0f, AttackAwarenessGrid.MaximumCentreOffset),
                2 => AttackAwarenessGrid.MaximumCentreOffset + RandomFloat(random, -0.5f, 0.5f),
                _ => RandomFloat(random, 17f, 400f),
            };
            var angle = RandomFloat(random, 0f, MathF.Tau);
            var step = new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0f) * length;
            unit.UpdateTransform(unit.Translation + step, null);
            moved++;
        }

        Assert.True(moved > 0, "No object was moved.");
        Assert.True(UnboundedCount(grid) > 0, "No moved object went to the unbounded list.");

        var meaningful = 0;
        foreach (var searcher in game.Scene3D.GameObjects.Objects.Where(IsArmedSearcher).ToList())
        {
            foreach (var range in new[] { 200f, 600f, 1200f, 2000f })
            {
                var expected = GridSearchWithPruning(searcher, range, grid, pruning: false);
                var actual = GridSearchWithPruning(searcher, range, grid, pruning: true);
                Assert.True(expected == actual, $"Searcher {searcher.Id.Index} range {range}: full scan chose {expected.Index}, nearest-first chose {actual.Index}.");
                if (expected != ObjectId.Invalid)
                {
                    meaningful++;
                }
            }
        }

        Assert.True(meaningful > 0, "No comparison found a target.");
    }

    // Far cells are not read when a near enemy exists: the counters show the pruned walk reads a fraction of the entries.
    [GameFact(SageGame.CncGenerals)]
    public void NearbyEnemy_SkipsFarCells()
    {
        using var game = StartGame();
        var random = new Random(Seed + 5);
        var owners = WireHostilities(game, includeExtraPlayer: false);
        var grid = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;

        var bounds = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).Bounds;
        var searcher = Spawn(game, InfantryName, owners[0], SpotterPosition);
        var near = Spawn(game, InfantryName, owners[1], SpotterPosition + new Vector3(150f, 0f, 0f));
        for (var i = 0; i < 200; i++)
        {
            // Far enemies stay inside the grid, so the quadtree fallback does not answer the search.
            Vector3 position;
            do
            {
                var angle = RandomFloat(random, 0f, MathF.Tau);
                var distance = RandomFloat(random, 700f, 1100f);
                position = SpotterPosition + new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0f) * distance;
            }
            while (position.X < bounds.X + 20f || position.X > bounds.Right - 20f || position.Y < bounds.Y + 20f || position.Y > bounds.Bottom - 20f);

            Spawn(game, InfantryName, owners[1], position);
        }

        game.GameLogic.Update();

        var fallbacksBefore = grid.QuadtreeFallbacks;
        var readsBefore = grid.EntriesRead;
        var cellsBefore = grid.CellsVisited;
        var expected = GridSearchWithPruning(searcher, 1200f, grid, pruning: false);
        var fullReads = grid.EntriesRead - readsBefore;
        var fullCells = grid.CellsVisited - cellsBefore;

        readsBefore = grid.EntriesRead;
        cellsBefore = grid.CellsVisited;
        Assert.Equal(fallbacksBefore, grid.QuadtreeFallbacks);
        var actual = GridSearchWithPruning(searcher, 1200f, grid, pruning: true);
        var prunedReads = grid.EntriesRead - readsBefore;
        var prunedCells = grid.CellsVisited - cellsBefore;

        Assert.Equal(near.Id, expected);
        Assert.Equal(expected, actual);
        Assert.True(prunedReads * 10 < fullReads, $"Nearest-first read {prunedReads} entries; a full scan read {fullReads}.");
        Assert.True(prunedCells < fullCells, $"Nearest-first visited {prunedCells} cells; a full scan visited {fullCells}.");
    }

    // A direct Transform.Translation mutation with no movement notification must be visible to the next scan.
    [GameFact(SageGame.CncGenerals)]
    public void DirectTranslationMutation_IsVisibleToGridSearch()
    {
        using var game = StartGame();
        var owners = WireHostilities(game, includeExtraPlayer: false);
        var grid = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;

        var searcher = Spawn(game, InfantryName, owners[0], SpotterPosition);
        var near = Spawn(game, InfantryName, owners[1], SpotterPosition + new Vector3(150f, 0f, 0f));
        var other = Spawn(game, InfantryName, owners[1], SpotterPosition + new Vector3(400f, 0f, 0f));

        game.GameLogic.Update();

        const float range = 1200f;
        Assert.Equal(near.Id, GridSearchWithPruning(searcher, range, grid, pruning: false));

        // Mutate the transform directly: no UpdateTransform, SetTranslation, UpdateColliders or OnEntityMoved, so
        // the entry keeps its stored centre and cell while the live Translation moves away.
        var cellBefore = near.AttackCell;
        near.Transform.Translation = SpotterPosition + new Vector3(1000f, 0f, 0f);
        Assert.Equal(cellBefore, near.AttackCell);

        Assert.Equal(other.Id, GridSearchWithPruning(searcher, range, grid, pruning: false));
    }

    [GameFact(SageGame.CncGenerals)]
    public void NearestFirstSearch_DoesNotAllocate()
    {
        using var game = StartGame();
        var random = new Random(Seed + 6);
        var owners = WireHostilities(game, includeExtraPlayer: false);
        for (var i = 0; i < InitialPopulation; i++)
        {
            Spawn(game, RandomDefinitionName(random), Pick(owners, random), RandomPosition(game, random));
        }

        game.GameLogic.Update();
        var grid = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;
        var searcher = PickSearcher(game, random);
        Assert.NotNull(searcher);

        var bounds = SphereCollider.QueryBounds(searcher.Transform, 1200f);
        var enemies = searcher.Owner.Enemies;
        var filter = new AcceptAll();
        for (var i = 0; i < 100; i++)
        {
            grid.TryFindNearest(enemies, bounds, searcher.Translation, AttackSearchSource.Solo, ref filter, out _);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            grid.TryFindNearest(enemies, bounds, searcher.Translation, AttackSearchSource.Solo, ref filter, out _);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1024, $"1000 searches allocated {allocated} bytes.");
    }

    private struct AcceptAll : AttackAwarenessGrid.IQuery
    {
        public bool Accept(GameObject candidate) => true;
    }

    // Compares every armed living searcher at several ranges. Returns how many comparisons found a target.
    private static int AssertGridMatchesQuadtree(Game game)
    {
        var meaningful = 0;
        var searchers = game.Scene3D.GameObjects.Objects.Where(IsArmedSearcher).ToList();
        Assert.NotEmpty(searchers);
        foreach (var searcher in searchers)
        {
            foreach (var range in new[] { 200f, 600f, 1200f, 2000f })
            {
                var expected = BaseSearch(searcher, range);
                var actual = GridSearch(searcher, range);
                Assert.True(expected == actual, $"Searcher {searcher.Id.Index} range {range}: quadtree chose {expected.Index}, grid chose {actual.Index}.");
                if (expected != ObjectId.Invalid)
                {
                    meaningful++;
                }
            }
        }

        return meaningful;
    }

    private static void SpawnRandom(Game game, Random random, Player[] owners, bool large)
    {
        var bounds = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).Bounds;
        var name = large ? LargeName : RandomDefinitionName(random);
        var position = random.Next(3) == 0 ? EdgePosition(bounds, random) : RandomPosition(game, random);
        Spawn(game, name, Pick(owners, random), position);
    }

    // Two objects at one position: equal distances, so the lower ObjectId must win.
    private static void SpawnEqualPair(Game game, Random random, GameObject searcher)
    {
        var enemies = searcher.Owner?.Enemies;
        if (enemies == null || enemies.Count == 0)
        {
            return;
        }

        var enemy = enemies.ElementAt(random.Next(enemies.Count));
        var angle = RandomFloat(random, 0f, MathF.Tau);
        var distance = RandomFloat(random, 80f, 900f);
        var position = searcher.Translation + new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0f) * distance;
        var name = RandomDefinitionName(random);
        Spawn(game, name, enemy, position);
        Spawn(game, name, enemy, position);
    }

    private static Vector3 EdgePosition(RectangleF bounds, Random random)
    {
        var x = random.Next(2) == 0
            ? bounds.X + RandomFloat(random, -40f, 40f)
            : bounds.Right + RandomFloat(random, -40f, 40f);
        return new Vector3(x, RandomFloat(random, bounds.Y, bounds.Bottom), 0f);
    }

    private static ObjectId GridSearchWithPruning(GameObject searcher, float range, AttackAwarenessGrid grid, bool pruning)
    {
        grid.Pruning = pruning;
        try
        {
            return GridSearch(searcher, range);
        }
        finally
        {
            grid.Pruning = true;
        }
    }

    private static int OverflowCount(AttackAwarenessGrid grid)
    {
        var layers = (IDictionary)typeof(AttackAwarenessGrid).GetField("_layers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(grid)!;
        var total = 0;
        foreach (var layer in layers.Values)
        {
            total += ((AttackAwarenessGrid.Layer)layer!).Overflow.Count;
        }

        return total;
    }

    private static void RandomOperation(Game game, Random random, Player[] owners)
    {
        var scene = game.Scene3D;
        var bounds = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).Bounds;
        var live = scene.GameObjects.Objects.Where(o => !o.IsDestroyed && !o.IsEffectivelyDead).ToList();

        switch (random.Next(8))
        {
            case 0:
                if (scene.GameObjects.Objects.Count(o => !o.IsDestroyed) < MaximumLive)
                {
                    Spawn(game, RandomDefinitionName(random), Pick(owners, random), RandomPosition(game, random));
                }

                break;

            case 1:
                if (live.Count > 0)
                {
                    // Moves with colliders refreshed, as LogicTick does.
                    var mover = Pick(live, random);
                    mover.UpdateTransform(mover.Translation + SmallStep(random), null);
                    mover.UpdateColliders();
                }

                break;

            case 2:
                if (live.Count > 0)
                {
                    // Stale colliders: the transform moves but the colliders and the quadtree do not.
                    var stale = Pick(live, random);
                    stale.UpdateTransform(stale.Translation + SmallStep(random), null);
                }

                break;

            case 3:
                if (live.Count > 0)
                {
                    var teleported = Pick(live, random);
                    teleported.UpdateTransform(InsideBounds(bounds, random), null);
                    teleported.UpdateColliders();
                }

                break;

            case 4:
                if (live.Count > 0)
                {
                    // Outside the quadtree bounds: the quadtree refuses the re-insert, so the grid keeps it out of the tree.
                    var outside = Pick(live, random);
                    outside.UpdateTransform(OutsideBounds(bounds, random), null);
                    outside.UpdateColliders();
                }

                break;

            case 5:
                if (live.Count > 0)
                {
                    Pick(live, random).Kill();
                }

                break;

            case 6:
                var dead = scene.GameObjects.Objects.Where(o => !o.IsDestroyed && o.IsEffectivelyDead).ToList();
                if (dead.Count > 0)
                {
                    scene.GameObjects.DestroyObject(Pick(dead, random));
                }

                break;

            default:
                if (live.Count > 0)
                {
                    Pick(live, random).Owner = Pick(owners, random);
                }

                break;
        }
    }

    // Base path: the private quadtree loop of AIUpdate, which the grid replaces.
    private static ObjectId BaseSearch(GameObject searcher, float range)
    {
        var method = typeof(AIUpdate).GetMethod("FindNearestInQuadtree", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var nearest = (GameObject?)method.Invoke(
            searcher.AIUpdate,
            new object[] { searcher.CurrentWeapon!, searcher.Transform, searcher.Translation, range });
        return nearest?.Id ?? ObjectId.Invalid;
    }

    // Grid path: the private search that sets the weapon target, read back from the weapon.
    private static ObjectId GridSearch(GameObject searcher, float range)
    {
        var weapon = searcher.CurrentWeapon!;
        weapon.SetTarget(null);
        var method = typeof(AIUpdate).GetMethod("SearchAttackMoveTarget", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(searcher.AIUpdate, new object[] { weapon, range });
        return weapon.CurrentTarget?.TargetObjectId ?? ObjectId.Invalid;
    }

    private static int IndexedCount(AttackAwarenessGrid grid)
    {
        var layers = (IDictionary)typeof(AttackAwarenessGrid).GetField("_layers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(grid)!;
        var total = 0;
        foreach (var layer in layers.Values)
        {
            total += ((AttackAwarenessGrid.Layer)layer!).Count;
        }

        var ownerless = (AttackAwarenessGrid.Layer?)typeof(AttackAwarenessGrid)
            .GetField("_ownerlessLayer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(grid);
        return total + (ownerless?.Count ?? 0);
    }

    private static int UnboundedCount(AttackAwarenessGrid grid)
    {
        var layers = (IDictionary)typeof(AttackAwarenessGrid).GetField("_layers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(grid)!;
        var total = 0;
        foreach (var layer in layers.Values)
        {
            total += ((AttackAwarenessGrid.Layer)layer!).Unbounded.Count;
        }

        return total;
    }

    // A move within the limit, or a turn in place, keeps the entry in its cell.
    [GameFact(SageGame.CncGenerals)]
    public void SmallMoveOrTurn_KeepsEntryInCell()
    {
        using var game = StartGame();
        var owners = WireHostilities(game, includeExtraPlayer: false);
        var unit = Spawn(game, InfantryName, owners[1], SpotterPosition);
        var cell = unit.AttackCell;
        Assert.NotEqual(AttackAwarenessGrid.UnboundedCell, cell);

        unit.UpdateTransform(unit.Translation + new Vector3(3f, -2f, 0f), null);
        Assert.Equal(cell, unit.AttackCell);

        unit.UpdateTransform(unit.Translation, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.2f));
        Assert.Equal(cell, unit.AttackCell);
    }

    // A move beyond the limit moves the entry to the unbounded list until a refresh, and an owner change keeps it there.
    [GameFact(SageGame.CncGenerals)]
    public void LargeMove_GoesUnboundedUntilRefresh()
    {
        using var game = StartGame();
        var owners = WireHostilities(game, includeExtraPlayer: false);
        var grid = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;
        var unit = Spawn(game, InfantryName, owners[1], SpotterPosition);
        var before = UnboundedCount(grid);

        unit.UpdateTransform(unit.Translation + new Vector3(AttackAwarenessGrid.MaximumCentreOffset + 5f, 0f, 0f), null);
        Assert.Equal(AttackAwarenessGrid.UnboundedCell, unit.AttackCell);
        Assert.Equal(before + 1, UnboundedCount(grid));

        unit.Owner = owners[0];
        Assert.Equal(AttackAwarenessGrid.UnboundedCell, unit.AttackCell);
        Assert.Equal(before + 1, UnboundedCount(grid));

        unit.UpdateColliders();
        Assert.NotEqual(AttackAwarenessGrid.UnboundedCell, unit.AttackCell);
        Assert.Equal(before, UnboundedCount(grid));
    }

    private static bool IsArmedSearcher(GameObject o) => !o.IsDestroyed && !o.IsEffectivelyDead && o.AIUpdate != null && o.CurrentWeapon != null;

    private static GameObject? PickSearcher(Game game, Random random)
    {
        var candidates = game.Scene3D.GameObjects.Objects.Where(IsArmedSearcher).ToList();
        return candidates.Count == 0 ? null : candidates[random.Next(candidates.Count)];
    }

    // Hostile players 2 and 3 (plus an optional high-id player) are mutual enemies; player 0 is friendly to both.
    private static Player[] WireHostilities(Game game, bool includeExtraPlayer)
    {
        var players = game.Scene3D.Players;
        var hostile = new List<Player> { players[2], players[3] };
        if (includeExtraPlayer)
        {
            hostile.Add(new Player(ExtraPlayerId, null, new ColorRgb(0, 0, 255), game));
        }

        foreach (var player in hostile)
        {
            player.Enemies.Clear();
            foreach (var other in hostile)
            {
                if (!ReferenceEquals(other, player))
                {
                    player.Enemies.Add(other);
                }
            }
        }

        players[0].Enemies.Clear();
        var owners = new List<Player>(hostile) { players[0] };
        return owners.ToArray();
    }

    private static GameObject Spawn(Game game, string name, Player owner, Vector3 position)
    {
        var definition = game.AssetStore.ObjectDefinitions.GetByName(name);
        definition.VisionRange = LongRange;
        var unit = game.Scene3D.GameObjects.CreateObject(definition, owner);
        unit.UpdateTransform(position, null);
        unit.UpdateColliders();
        if (unit.CurrentWeapon != null)
        {
            unit.CurrentWeapon.Template.AttackRange = LongRange;
        }

        return unit;
    }

    private static string RandomDefinitionName(Random random) => DefinitionNames[random.Next(DefinitionNames.Length)];

    private static Vector3 RandomPosition(Game game, Random random)
    {
        var bounds = ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).Bounds;
        return random.Next(2) == 0
            ? new Vector3(RandomFloat(random, 600f, 760f), RandomFloat(random, 600f, 760f), 0f)
            : InsideBounds(bounds, random);
    }

    private static Vector3 InsideBounds(RectangleF bounds, Random random) => new(
        RandomFloat(random, bounds.X + 20f, bounds.Right - 20f),
        RandomFloat(random, bounds.Y + 20f, bounds.Bottom - 20f),
        0f);

    private static Vector3 OutsideBounds(RectangleF bounds, Random random)
    {
        var y = RandomFloat(random, bounds.Y + 20f, bounds.Bottom - 20f);
        var x = random.Next(2) == 0
            ? bounds.Right + RandomFloat(random, 5f, 60f)
            : bounds.X - RandomFloat(random, 5f, 60f);
        return new Vector3(x, y, 0f);
    }

    private static Vector3 SmallStep(Random random) => new(RandomFloat(random, -12f, 12f), RandomFloat(random, -12f, 12f), 0f);

    private static T Pick<T>(IReadOnlyList<T> items, Random random) => items[random.Next(items.Count)];

    private static float RandomFloat(Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);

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
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 1, PlayerOwner.EasyAi, "China"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.EnableFixedLogicTimestep();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        foreach (var player in game.Scene3D.Players)
        {
            player.DisableAI();
        }

        return game;
    }
}
