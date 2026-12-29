using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Benchmarks.Simulation;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic.Object;

// Shares the SerialGameTests collection with the other Game-creating tests, which avoids the
// static TranslationManager's duplicate-key failure when two Game instances exist at once.
[Collection("SerialGameTests")]
public sealed class DistanceBandedAttackMoveTests
{
    private const string UnitName = "ChinaInfantryRedGuard";

    // Skirmish players occupy scene slots 2 and 3; slots 0 and 1 hold map-owned objects.
    private const int FirstSkirmishPlayer = 2;

    // Overrides the template and vision ranges so that targets beyond the 300-unit near band are in weapon range.
    private const float LongRange = 1200f;

    // The quadtree root spans roughly x -213..945 and y -213..1006 on this map, so fixtures stay inside it.
    private static readonly Vector3 UnitPosition = new(300f, 600f, 0f);

    [GameFact(SageGame.CncGenerals)]
    public void NearTarget_IsAcquiredOnCommandFrame()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;
        var commandFrame = CurrentFrame(game);

        StartAttackMove(ai);
        Assert.Equal(0u, GetField<uint>(ai, "_nextAttackMoveSearchFrame"));

        ai.Update();

        Assert.Equal(commandFrame, CurrentFrame(game));
        Assert.True(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
    }

    [GameFact(SageGame.CncGenerals)]
    public void FarTarget_IsAcquiredAtObjectIdPhase_NoLaterThanSixtyFramesAfterCommand()
    {
        using var game = StartGame();
        var interval = AIUpdate.AttackMoveFarIntervalFrames;

        // Units spread across the 60-frame cycle so the far-only acquisition is checked for several phases at once.
        var units = new List<(GameObject Unit, GameObject Enemy)>();
        for (var i = 0; i < 6; i++)
        {
            var y = 200f + i * 120f;
            var unit = CreateUnit(game, new Vector3(UnitPosition.X, y, 0f), playerIndex: 0);
            var enemy = CreateUnit(game, new Vector3(UnitPosition.X + 500f, y, 0f), playerIndex: 1);
            units.Add((unit, enemy));
        }

        var commandFrame = CurrentFrame(game);
        foreach (var (unit, _) in units)
        {
            StartAttackMove(unit.AIUpdate!);
        }

        var acquiredAt = new Dictionary<uint, uint>();
        for (var step = 0; step < interval && acquiredAt.Count < units.Count; step++)
        {
            var frame = CurrentFrame(game);
            foreach (var (unit, enemy) in units)
            {
                unit.AIUpdate!.Update();
                if (!acquiredAt.ContainsKey(unit.Id.Index) && unit.CurrentWeapon!.HasValidTarget)
                {
                    acquiredAt[unit.Id.Index] = frame;
                    Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
                }
            }

            game.Update([]);
        }

        Assert.Equal(units.Count, acquiredAt.Count);
        foreach (var (unit, _) in units)
        {
            var phase = unit.Id.Index % interval;
            var expectedFrame = commandFrame + (phase + interval - commandFrame % interval) % interval;
            Assert.True(expectedFrame - commandFrame <= interval - 1);
            Assert.Equal(expectedFrame, acquiredAt[unit.Id.Index]);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void NearRepeatCadence_RemainsTenFrames()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var ai = unit.AIUpdate!;
        var phase = unit.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames;
        var commandFrame = CurrentFrame(game);

        StartAttackMove(ai);
        var changes = new List<(uint Frame, uint Next)>();
        var previous = GetField<uint>(ai, "_nextAttackMoveSearchFrame");
        for (var step = 0; step < 2 * AIUpdate.AttackMoveFarIntervalFrames; step++)
        {
            var frame = CurrentFrame(game);
            ai.Update();
            var next = GetField<uint>(ai, "_nextAttackMoveSearchFrame");
            if (next != previous)
            {
                changes.Add((frame, next));
            }

            previous = next;
            game.Update([]);
        }

        // Frame F is the command frame, so its scan schedules the first phase frame instead of a 10-frame step.
        Assert.Equal(commandFrame, changes[0].Frame);
        Assert.True(changes.Count >= 10, $"Expected at least 10 near scans in 120 frames; found {changes.Count}.");
        foreach (var (frame, next) in changes.Skip(1))
        {
            Assert.Equal(phase, frame % AIUpdate.AttackMoveSearchIntervalFrames);
            Assert.Equal(frame + AIUpdate.AttackMoveSearchIntervalFrames, next);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void SteadyState_HasSixScansPerSixtyFrames_OneFullRange_AndNoDoubleScan()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var ai = unit.AIUpdate!;
        var interval = AIUpdate.AttackMoveFarIntervalFrames;
        var fullPhase = unit.Id.Index % interval;

        StartAttackMove(ai);
        ai.Update();
        game.Update([]);

        // Any 60 consecutive frames hold exactly six phase-10 frames and exactly one full-range frame.
        var scanFrames = new List<uint>();
        for (var step = 0; step < interval; step++)
        {
            var frame = CurrentFrame(game);
            var before = GetField<uint>(ai, "_nextAttackMoveSearchFrame");
            ai.Update();
            var afterFirst = GetField<uint>(ai, "_nextAttackMoveSearchFrame");
            ai.Update();
            var afterSecond = GetField<uint>(ai, "_nextAttackMoveSearchFrame");

            // A second pass in the same frame must not run another scan.
            Assert.Equal(afterFirst, afterSecond);
            if (afterFirst != before)
            {
                scanFrames.Add(frame);
            }

            game.Update([]);
        }

        Assert.Equal(interval / AIUpdate.AttackMoveSearchIntervalFrames, (uint)scanFrames.Count);
        Assert.Single(scanFrames, frame => frame % interval == fullPhase);
    }

    [GameFact(SageGame.CncGenerals)]
    public void ForcedScanSeam_SearchesAtRequestedRange()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;
        var weapon = unit.CurrentWeapon!;
        var search = ai.GetType().GetMethod("SearchAttackMoveTarget", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(search);

        // The near band cannot see a target at 500 units.
        search.Invoke(ai, [weapon, 300f]);
        Assert.False(weapon.HasValidTarget);

        // The full weapon range does, which is the seam the probe's forced scans use.
        search.Invoke(ai, [weapon, weapon.Template.AttackRange]);
        Assert.True(weapon.HasValidTarget);
        Assert.Equal(enemy.Id, weapon.CurrentTarget!.TargetObjectId);
    }

    [GameFact(SageGame.CncGenerals)]
    public void EqualDistanceCandidates_ResolveToLowerObjectId_RegardlessOfCreationOrder()
    {
        var first = AcquireWinnerOfTwoEqualCandidates(firstCreatedIsWest: true);
        var second = AcquireWinnerOfTwoEqualCandidates(firstCreatedIsWest: false);

        // Creation order must actually swap which side holds the lower ObjectId, or the comparison proves nothing.
        Assert.NotEqual(first.WestIsLower, second.WestIsLower);
        Assert.Equal(first.WestIsLower, first.WinnerIsWest);
        Assert.Equal(second.WestIsLower, second.WinnerIsWest);
    }

    [GameFact(SageGame.CncGenerals)]
    public void SameSeedFixtures_ProduceIdenticalTargetSequences()
    {
        var first = RunDeterministicScenario();
        var second = RunDeterministicScenario();

        Assert.True(first.Any(targetId => targetId != 0), "Scenario acquired no targets.");
        Assert.Equal(first, second);
    }

    [GameFact(SageGame.CncGenerals)]
    public void DestroyedTarget_IsClearedAndReplacedOnNextNearScan()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var firstEnemy = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        ai.Update();
        Assert.Equal(firstEnemy.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        firstEnemy.Kill();
        Assert.True(firstEnemy.IsEffectivelyDead);
        ai.Update();
        Assert.Null(unit.CurrentWeapon.CurrentTarget);

        var secondEnemy = CreateUnit(game, UnitPosition - new Vector3(150f, 0f, 0f), playerIndex: 1);
        for (var step = 0; step <= AIUpdate.AttackMoveSearchIntervalFrames; step++)
        {
            game.Update([]);
            ai.Update();
            if (unit.CurrentWeapon.HasValidTarget)
            {
                Assert.Equal(secondEnemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
                return;
            }
        }

        Assert.Fail("Replacement target was not acquired within one near-repeat interval.");
    }

    // The probe's --outcomes flag is valueless and off by default, so its comparison runs stay free of capture cost.
    [Fact]
    public void SoldierCostProbe_OutcomesFlag_IsOptInAndValueless()
    {
        Assert.False(SoldierCostProbe.ParseOptions(["--count", "0"])!.Outcomes);

        var options = SoldierCostProbe.ParseOptions(["--outcomes", "--count", "5", "--scan-samples", "0"])!;
        Assert.True(options.Outcomes);
        Assert.Equal(5, options.Count);
        Assert.Equal(0, options.ScanSamples);
    }

    [Fact]
    public void SoldierCostProbe_SaveOption_DefaultsToNullAndTakesPath()
    {
        Assert.Null(SoldierCostProbe.ParseOptions(["--count", "0"])!.SavePath);

        var options = SoldierCostProbe.ParseOptions(["--save", "/tmp/opencode/wp883.sav", "--count", "5"])!;
        Assert.Equal("/tmp/opencode/wp883.sav", options.SavePath);
        Assert.Equal(5, options.Count);
    }

    [Fact]
    public void SoldierCostProbe_SaveOption_RequiresValue()
    {
        Assert.Throws<ArgumentException>(() => SoldierCostProbe.ParseOptions(["--save"]));
        Assert.Throws<ArgumentException>(() => SoldierCostProbe.ParseOptions(["--save", "--count", "5"]));
    }

    /// <summary>
    /// Places two enemies at equal distance from one unit, creating the west or the east one first. Returns whether
    /// the chosen target is the west enemy and whether the west enemy holds the lower ObjectId.
    /// </summary>
    private static (bool WinnerIsWest, bool WestIsLower) AcquireWinnerOfTwoEqualCandidates(bool firstCreatedIsWest)
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var west = new Vector3(UnitPosition.X - 200f, UnitPosition.Y, 0f);
        var east = new Vector3(UnitPosition.X + 200f, UnitPosition.Y, 0f);
        var firstPosition = firstCreatedIsWest ? west : east;
        var secondPosition = firstCreatedIsWest ? east : west;
        var firstCreated = CreateUnit(game, firstPosition, playerIndex: 1);
        var secondCreated = CreateUnit(game, secondPosition, playerIndex: 1);
        var westEnemy = firstCreatedIsWest ? firstCreated : secondCreated;
        var eastEnemy = firstCreatedIsWest ? secondCreated : firstCreated;

        var ai = unit.AIUpdate!;
        StartAttackMove(ai);
        ai.Update();

        var target = unit.CurrentWeapon!.CurrentTarget;
        Assert.NotNull(target);
        Assert.True(target.TargetObjectId == westEnemy.Id || target.TargetObjectId == eastEnemy.Id);
        return (target.TargetObjectId == westEnemy.Id, westEnemy.Id.Index < eastEnemy.Id.Index);
    }

    /// <summary>Runs a fixed multi-unit scenario and records every unit's target ObjectId per frame.</summary>
    private static List<uint> RunDeterministicScenario()
    {
        using var game = StartGame();
        var units = new List<GameObject>();
        for (var i = 0; i < 4; i++)
        {
            units.Add(CreateUnit(game, new Vector3(300f + i * 40f, 600f, 0f), playerIndex: 0));
        }

        for (var i = 0; i < 4; i++)
        {
            CreateUnit(game, new Vector3(600f + i * 60f, 700f + i * 30f, 0f), playerIndex: 1);
        }

        foreach (var unit in units)
        {
            StartAttackMove(unit.AIUpdate!);
        }

        var targets = new List<uint>();
        for (var step = 0; step < 2 * AIUpdate.AttackMoveFarIntervalFrames; step++)
        {
            foreach (var unit in units)
            {
                unit.AIUpdate!.Update();
                targets.Add(unit.CurrentWeapon!.CurrentTarget?.TargetObjectId.Index ?? 0u);
            }

            game.Update([]);
        }

        return targets;
    }

    /// <summary>Enables attack-move with a route, as real attack-move orders do.</summary>
    private static void StartAttackMove(AIUpdate ai)
    {
        ai.SetTargetPoint(ai.ParentGameObject.Translation + new Vector3(0f, 400f, 0f));
        ai.ConfigureAttackMove(true);
    }

    private static uint CurrentFrame(Game game) => game.GameEngine.GameLogic.CurrentFrame.Value;

    private static GameObject CreateUnit(Game game, Vector3 position, int playerIndex)
    {
        var scene = game.Scene3D;
        // Players 0 and 1 own map trees that would otherwise be the nearest enemy candidates.
        var definition = game.AssetStore.ObjectDefinitions.GetByName(UnitName);
        // Mirrors SoldierCostProbeScenario: the quadtree query is bounded by the definition's vision range.
        definition.VisionRange = LongRange;
        var unit = scene.GameObjects.CreateObject(definition, scene.Players[FirstSkirmishPlayer + playerIndex]);
        unit.UpdateTransform(position, null);
        unit.UpdateColliders();
        unit.CurrentWeapon!.Template.AttackRange = LongRange;
        return unit;
    }

    private static T GetField<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (T)field.GetValue(instance)!;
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

        // Skirmish start did not populate Player.Enemies for these settings, so the fixture declares the rivalry.
        var players = game.Scene3D.Players;
        players[FirstSkirmishPlayer].Enemies.Add(players[FirstSkirmishPlayer + 1]);
        players[FirstSkirmishPlayer + 1].Enemies.Add(players[FirstSkirmishPlayer]);
        foreach (var player in game.Scene3D.Players)
        {
            player.DisableAI();
        }

        return game;
    }
}
