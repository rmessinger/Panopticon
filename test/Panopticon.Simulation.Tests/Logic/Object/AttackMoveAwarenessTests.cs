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
public sealed class AttackMoveAwarenessTests
{
    private const string UnitName = "ChinaInfantryRedGuard";

    // Skirmish players occupy scene slots 2 and 3; slots 0 and 1 hold map-owned objects.
    private const int FirstSkirmishPlayer = 2;

    // Overrides the template and vision ranges so that targets beyond the 300-unit near band are in weapon range.
    private const float LongRange = 1200f;

    // The quadtree root spans roughly x -213..945 and y -213..1006 on this map, so fixtures stay inside it.
    private static readonly Vector3 UnitPosition = new(300f, 600f, 0f);

    // 1,485 units apart: outside the 1,200 weapon range, inside the quadtree root.
    private static readonly Vector3 FarUnitPosition = new(-150f, -150f, 0f);
    private static readonly Vector3 FarEnemyPosition = new(900f, 900f, 0f);

    [GameFact(SageGame.CncGenerals)]
    public void NearTarget_IsAcquiredOnCommandFrame()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;
        var commandFrame = CurrentFrame(game);

        StartAttackMove(ai);
        Assert.True(GetField<bool>(ai, "_attackMoveCommandScanPending"));

        ai.Update();

        Assert.Equal(commandFrame, CurrentFrame(game));
        Assert.True(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
    }

    [GameFact(SageGame.CncGenerals)]
    public void FarTargetAtCommand_WaitsTheSoldierReactionTime()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 4);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        var commandFrame = CurrentFrame(game);
        StartAttackMove(ai);
        game.Update([]);

        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        for (var step = 0; step < 4; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
        Assert.Equal(commandFrame + 6, CurrentFrame(game));
    }

    [GameFact(SageGame.CncGenerals)]
    public void ZeroReactionOffset_ReactsOnTheNextAiTick()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 0);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        var commandFrame = CurrentFrame(game);
        StartAttackMove(ai);
        game.Update([]);

        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        game.Update([]);

        Assert.True(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
        Assert.Equal(commandFrame + 2, CurrentFrame(game));
    }

    [GameFact(SageGame.CncGenerals)]
    public void MaximumReactionOffset_WaitsNineFrames()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 9);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        for (var step = 0; step < 9; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void WaitingUnit_RunsOnlyTheCommandScanAndOneFallbackPerSixtyFrames()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        var fallbackFrames = new List<uint>();
        for (var step = 0; step < 60; step++)
        {
            var frame = CurrentFrame(game);
            var before = ai.AttackMoveScans;
            game.Update([]);
            if (ai.AttackMoveScans.Fallback > before.Fallback)
            {
                fallbackFrames.Add(frame);
            }
        }

        Assert.Single(fallbackFrames);
        Assert.Equal(unit.Id.Index % 60, (uint)fallbackFrames[0] % 60);
        Assert.Equal((1, 0, 1), ai.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void EnemySpawn_WithinAwareness_WaitsTheReactionTime()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 4);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var spawnFrame = CurrentFrame(game);
        for (var step = 0; step < 4; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
        Assert.Equal(spawnFrame + 5, CurrentFrame(game));
    }

    [GameFact(SageGame.CncGenerals)]
    public void EnemyMove_IntoAwareness_WaitsTheReactionTime()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, FarUnitPosition, playerIndex: 0, wantedOffset: 4);
        var enemy = CreateUnit(game, FarEnemyPosition, playerIndex: 1);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);
        game.Update([]);

        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        enemy.UpdateTransform(unit.Translation + new Vector3(500f, 0f, 0f), null);
        enemy.UpdateColliders();
        for (var step = 0; step < 4; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void UnitMove_TowardStationaryEnemy_WaitsTheReactionTime()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, FarUnitPosition, playerIndex: 0, wantedOffset: 4);
        var enemy = CreateUnit(game, FarEnemyPosition, playerIndex: 1);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);
        game.Update([]);

        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        unit.UpdateTransform(unit.Translation + new Vector3(500f, 500f, 0f), null);
        unit.UpdateColliders();
        for (var step = 0; step < 4; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Reaction_Restarts_WhenTheStimulusLeavesBeforeItIsDue()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 4);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var spawnFrame = CurrentFrame(game);
        game.Update([]);
        game.Update([]);

        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal(spawnFrame + 2, CurrentFrame(game));

        // Shrinking the range takes the enemy out of awareness before the reaction is due, so the pending reaction is dropped.
        var template = unit.CurrentWeapon.Template;
        template.AttackRange = 300f;
        for (var step = 0; step < 10; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(0, ai.AttackMoveScans.Awareness);

        template.AttackRange = LongRange;
        var backFrame = CurrentFrame(game);
        for (var step = 0; step < 4; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(backFrame + 5, CurrentFrame(game));
    }

    [GameFact(SageGame.CncGenerals)]
    public void DeadTarget_IsReplacedAfterTheReactionTime_ByTheNearestLivingEnemy()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 3);
        var first = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), playerIndex: 1);
        var second = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        Assert.Equal(first.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        game.Update([]);

        Assert.Equal(first.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);

        first.Kill();
        var killFrame = CurrentFrame(game);
        for (var step = 0; step < 3; step++)
        {
            game.Update([]);
        }

        Assert.Null(unit.CurrentWeapon.CurrentTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        game.Update([]);

        Assert.Equal(second.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
        Assert.Equal(killFrame + 4, CurrentFrame(game));
    }

    [GameFact(SageGame.CncGenerals)]
    public void DeadTarget_WithoutReplacement_LeavesTheUnitIdleWithoutAnotherScan()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        Assert.Equal(enemy.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        enemy.Kill();
        game.Update([]);

        Assert.Null(unit.CurrentWeapon.CurrentTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void OwnershipChange_ToEnemy_WaitsTheReactionTime()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 4);
        var other = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), playerIndex: 0);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        other.Owner = game.Scene3D.Players[FirstSkirmishPlayer + 1];
        var changeFrame = CurrentFrame(game);
        for (var step = 0; step < 4; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(other.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(changeFrame + 5, CurrentFrame(game));
    }

    [GameFact(SageGame.CncGenerals)]
    public void RangeIncrease_WaitsTheReactionTime_WithoutMovement()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 4);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        // The template is shared by every unit of this definition, so the test restores it through LongRange.
        var template = unit.CurrentWeapon!.Template;
        template.AttackRange = 300f;

        StartAttackMove(ai);
        game.Update([]);
        game.Update([]);

        Assert.False(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        template.AttackRange = LongRange;
        var changeFrame = CurrentFrame(game);
        for (var step = 0; step < 4; step++)
        {
            game.Update([]);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);

        game.Update([]);

        Assert.True(unit.CurrentWeapon.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
        Assert.Equal(changeFrame + 5, CurrentFrame(game));
    }

    [GameFact(SageGame.CncGenerals)]
    public void MissedAwarenessEvent_IsRecoveredByTheSixtyFrameFallback()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        var commandFrame = CurrentFrame(game);
        StartAttackMove(ai);
        game.Update([]);

        // Removing the enemy from the awareness index simulates a missed event, leaving only the fallback scan.
        game.GameEngine.GameLogic.AttackAwareness!.Unregister(enemy);

        uint? recoveredFrame = null;
        for (var step = 0; step < 60 && recoveredFrame == null; step++)
        {
            var frame = CurrentFrame(game);
            game.Update([]);
            if (unit.CurrentWeapon!.HasValidTarget)
            {
                recoveredFrame = frame;
            }
        }

        Assert.NotNull(recoveredFrame);
        Assert.Equal(enemy.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);
        Assert.Equal(unit.Id.Index % 60, recoveredFrame.Value % 60);
        Assert.InRange(recoveredFrame.Value - commandFrame, 1u, 60u);
        Assert.Equal((1, 0, 1), ai.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void AwarenessReaction_CoversTheFallbackFrame_WithoutAFallbackScan()
    {
        using var game = StartGame();
        var unit = CreateUnitWithReaction(game, UnitPosition, playerIndex: 0, wantedOffset: 4);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        // Stops on the frame whose AI pass would run the phase fallback, so the enemy arrives on that pass.
        for (var step = 0; step < 60; step++)
        {
            if (CurrentFrame(game) % 60 == unit.Id.Index % 60)
            {
                break;
            }

            game.Update([]);
        }

        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        for (var step = 0; step < 5; step++)
        {
            game.Update([]);
        }

        Assert.True(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), ai.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void AwarenessScan_ThatFindsNothing_RepeatsOncePerReactionTime()
    {
        using var game = StartGame();
        // x = 1100 lies outside the quadtree root (x up to roughly 945), so the quadtree never indexes the enemy
        // while the awareness index still counts it within range.
        var unit = CreateUnitWithReaction(game, new Vector3(500f, 500f, 0f), playerIndex: 0, wantedOffset: 5);
        CreateUnit(game, new Vector3(1100f, 900f, 0f), playerIndex: 1);
        var ai = unit.AIUpdate!;

        StartAttackMove(ai);
        game.Update([]);

        Assert.Equal((1, 0, 0), ai.AttackMoveScans);

        for (var step = 0; step < 30; step++)
        {
            game.Update([]);
        }

        // The first sight is the pass after the command frame, so five scans fall inside the thirty updates.
        Assert.False(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 5, 0), ai.AttackMoveScans);
    }

    [Fact]
    public void SoldierCostProbe_AwarenessTimingFlag_IsOptInAndValueless()
    {
        Assert.False(SoldierCostProbe.ParseOptions(["--count", "0"])!.AwarenessTiming);

        var options = SoldierCostProbe.ParseOptions(["--awareness-timing", "--count", "5", "--scan-samples", "0"])!;
        Assert.True(options.AwarenessTiming);
        Assert.Equal(5, options.Count);
        Assert.Equal(0, options.ScanSamples);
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

    /// <summary>
    /// Enables attack-move with a route. A unit without a route clears its attack-move flag on its first update,
    /// which real attack-move orders never hit because they always carry a route.
    /// </summary>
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

    /// <summary>Steers the next ObjectId so the unit's reaction offset is exact.</summary>
    private static GameObject CreateUnitWithReaction(Game game, Vector3 position, int playerIndex, uint wantedOffset)
    {
        while (game.GameLogic.NextObjectId % AIUpdate.AttackMoveReactionFrames != wantedOffset)
        {
            CreateUnit(game, new Vector3(-150f, 500f, 0f), playerIndex);
        }

        return CreateUnit(game, position, playerIndex);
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

        // Frame 0 is a sentinel wake frame, so units created there would first wake on frame 1.
        game.Update([]);

        return game;
    }
}
