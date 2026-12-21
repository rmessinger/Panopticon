using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Data.Sav;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.SaveLoad;

// OP #1235: the awareness index is derived state, rebuilt on load by CreateObject. A checkpoint taken during
// attack-move must restore with the same scan schedule and resume event-driven acquisition on the next tick.

[Collection("SerialGameTests")]
public sealed class AttackMoveAwarenessSaveLoadTests
{
    private const string UnitName = "ChinaInfantryRedGuard";

    // Skirmish players occupy scene slots 2 and 3; slots 0 and 1 hold map-owned objects.
    private const int FirstSkirmishPlayer = 2;

    // Overrides the template and vision ranges so that targets beyond the 300-unit near band are in weapon range.
    private const float LongRange = 1200f;

    // The quadtree root spans roughly x -213..945 and y -213..1006 on this map, so fixtures stay inside it.
    private static readonly Vector3 UnitPosition = new(300f, 600f, 0f);

    [GameFact(SageGame.CncGenerals)]
    public void Restore_RebuildsTheAwarenessIndex_AndKeepsTheScanSchedule()
    {
        using var gameA = StartGame();
        var unitA = CreateUnit(gameA, UnitPosition, playerIndex: 0);
        StartAttackMove(unitA.AIUpdate!);
        gameA.Update([]);
        Step(gameA, 10);

        var checkpoint = Checkpoint(gameA);

        Assert.Equal(LiveObjects(gameA), gameA.GameLogic.AttackAwareness!.EntryCount);

        using var gameB = Restore(checkpoint);

        Assert.Equal(LiveObjects(gameB), gameB.GameLogic.AttackAwareness!.EntryCount);
        Assert.Equal(LiveObjects(gameA), gameB.GameLogic.AttackAwareness!.EntryCount);

        var expectedBefore = PersistedObjects(gameA);
        var actualBefore = PersistedObjects(gameB);
        Assert.Equal(expectedBefore.Keys.OrderBy(key => key), actualBefore.Keys.OrderBy(key => key));
        foreach (var (key, bytes) in expectedBefore)
        {
            Assert.True(actualBefore.TryGetValue(key, out var restored), $"Object {key} missing after restore.");
            Assert.Equal(bytes, restored);
        }

        var unitB = gameB.GameLogic.GetObjectById(unitA.Id)!;
        var scansBeforeA = unitA.AIUpdate!.AttackMoveScans;
        var scansBeforeB = unitB.AIUpdate!.AttackMoveScans;

        Step(gameA, 60);
        Step(gameB, 60);

        // Bytes are compared at restore time only; a walking unit's transform is not bit-stable across a restore, so stepping compares the scan schedule and acquisition instead.
        // Any 60 consecutive frames contain exactly one frame in each unit's 60-frame fallback phase.
        Assert.Equal(1, unitA.AIUpdate!.AttackMoveScans.Fallback - scansBeforeA.Fallback);
        Assert.Equal(1, unitB.AIUpdate!.AttackMoveScans.Fallback - scansBeforeB.Fallback);
        Assert.Equal(0, unitA.AIUpdate!.AttackMoveScans.Awareness - scansBeforeA.Awareness);
        Assert.Equal(0, unitB.AIUpdate!.AttackMoveScans.Awareness - scansBeforeB.Awareness);
        Assert.Null(unitA.CurrentWeapon!.CurrentTarget);
        Assert.Null(unitB.CurrentWeapon!.CurrentTarget);
        var spawnFrame = CurrentFrame(gameA);
        var enemyA = CreateUnit(gameA, unitA.Translation + new Vector3(500f, 0f, 0f), playerIndex: 1);
        var enemyB = CreateUnit(gameB, unitB.Translation + new Vector3(500f, 0f, 0f), playerIndex: 1);

        var steps = 0;
        while (!unitA.CurrentWeapon!.HasValidTarget && steps < 10)
        {
            Step(gameA, 1);
            Step(gameB, 1);
            steps++;
        }

        Assert.True(unitA.CurrentWeapon.HasValidTarget, $"Unit A did not acquire within 10 frames; frame {CurrentFrame(gameA)}.");
        Assert.True(unitB.CurrentWeapon!.HasValidTarget, $"Unit B did not acquire within {steps} frames; frame {CurrentFrame(gameB)}.");
        Assert.Equal(enemyA.Id, unitA.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(enemyB.Id, unitB.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(spawnFrame + (uint)steps, CurrentFrame(gameA));
        Assert.Equal(CurrentFrame(gameA), CurrentFrame(gameB));
    }

    [GameFact(SageGame.CncGenerals)]
    public void Restore_EngagedUnit_ReacquiresAfterItsReactionTime()
    {
        using var gameA = StartGame();
        var unitA = CreateUnit(gameA, UnitPosition, playerIndex: 0);
        var enemyA = CreateUnit(gameA, UnitPosition + new Vector3(150f, 0f, 0f), playerIndex: 1);
        StartAttackMove(unitA.AIUpdate!);
        gameA.Update([]);
        Assert.Equal(enemyA.Id, unitA.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        Step(gameA, 5);
        Assert.Equal(enemyA.Id, unitA.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        using var gameB = Restore(Checkpoint(gameA));
        var unitB = gameB.GameLogic.GetObjectById(unitA.Id)!;
        Assert.Null(unitB.CurrentWeapon!.CurrentTarget);

        var offset = unitB.Id.Index % AIUpdate.AttackMoveReactionFrames;
        var steps = offset == 0 ? 1u : offset + 1u;
        if (steps > 1)
        {
            Step(gameB, (int)steps - 1);
            Assert.Null(unitB.CurrentWeapon!.CurrentTarget);
        }

        Step(gameB, 1);

        var enemyB = gameB.GameLogic.GetObjectById(enemyA.Id);
        Assert.NotNull(enemyB);
        Assert.True(unitB.CurrentWeapon!.HasValidTarget, $"Restored unit has no target after {steps} ticks; scans {unitB.AIUpdate!.AttackMoveScans}, frame {CurrentFrame(gameB)}.");
        Assert.Equal(enemyB.Id, unitB.CurrentWeapon!.CurrentTarget!.TargetObjectId);
        Assert.Equal((0, 1, 0), unitB.AIUpdate!.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Restore_PendingReaction_SurvivesSaveAndLoad()
    {
        using var gameA = StartGame();
        var unitA = CreateUnitWithReaction(gameA, UnitPosition, playerIndex: 0, wantedOffset: 5);
        StartAttackMove(unitA.AIUpdate!);
        gameA.Update([]);
        Step(gameA, 2);

        var enemyA = CreateUnit(gameA, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        gameA.Update([]);

        Assert.False(unitA.CurrentWeapon!.HasValidTarget);
        Assert.Equal((1, 0, 0), unitA.AIUpdate!.AttackMoveScans);

        using var gameB = Restore(Checkpoint(gameA));
        var unitB = gameB.GameLogic.GetObjectById(unitA.Id)!;
        Assert.Null(unitB.CurrentWeapon!.CurrentTarget);

        Step(gameA, 3);
        Step(gameB, 3);
        Assert.False(unitA.CurrentWeapon.HasValidTarget);
        Assert.False(unitB.CurrentWeapon!.HasValidTarget);

        var steps = 0;
        while (!unitA.CurrentWeapon.HasValidTarget && steps < 3)
        {
            Step(gameA, 1);
            Step(gameB, 1);
            steps++;
        }

        Assert.True(unitA.CurrentWeapon.HasValidTarget, "Unit A did not acquire its pending-reaction enemy.");
        Assert.True(unitB.CurrentWeapon!.HasValidTarget, $"Restored unit did not acquire after {steps} lockstep frames; scans {unitB.AIUpdate!.AttackMoveScans}.");
        Assert.Equal(enemyA.Id, unitA.CurrentWeapon.CurrentTarget!.TargetObjectId);
        var enemyB = gameB.GameLogic.GetObjectById(enemyA.Id);
        Assert.NotNull(enemyB);
        Assert.Equal(enemyB.Id, unitB.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal((1, 1, 0), unitA.AIUpdate!.AttackMoveScans);
        Assert.Equal((0, 1, 0), unitB.AIUpdate!.AttackMoveScans);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Restore_KeepsTheSixtyFrameFallback()
    {
        using var gameA = StartGame();
        var unitA = CreateUnit(gameA, UnitPosition, playerIndex: 0);
        StartAttackMove(unitA.AIUpdate!);
        gameA.Update([]);
        Step(gameA, 3);

        using var gameB = Restore(Checkpoint(gameA));
        var unitB = gameB.GameLogic.GetObjectById(unitA.Id)!;
        var enemyB = CreateUnit(gameB, UnitPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        gameB.GameLogic.AttackAwareness!.Unregister(enemyB);

        var acquired = false;
        var frames = new List<uint>();
        for (var step = 0; step < 60 && !acquired; step++)
        {
            frames.Add(CurrentFrame(gameB));
            Step(gameB, 1);
            acquired = unitB.CurrentWeapon!.HasValidTarget;
        }

        Assert.True(acquired, "Restored unit did not acquire the enemy within 60 frames.");
        Assert.Equal(enemyB.Id, unitB.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        var acquisitionFrame = frames[^1];
        Assert.Equal(unitA.Id.Index % 60, acquisitionFrame % 60);
        Assert.Equal((0, 0, 1), unitB.AIUpdate!.AttackMoveScans);
    }

    private static void Step(Game game, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            game.Update([]);
        }
    }

    private static int LiveObjects(Game game) => game.GameLogic.Objects.Count();

    private static byte[] Checkpoint(Game game)
    {
        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, game))
        {
            SaveFile.Persist(writer, SaveFile.IsLogicChunk);
        }

        return stream.ToArray();
    }

    private static Game Restore(byte[] checkpoint)
    {
        var game = StartGame();
        using (var stream = new MemoryStream(checkpoint, writable: false))
        {
            SaveFile.LoadFromStream(stream, game);
        }

        // Weapon and vision ranges are template overrides, not persisted state, so a restored game starts from the INI ranges.
        ApplyLongRange(game);
        return game;
    }

    private static void ApplyLongRange(Game game)
    {
        game.AssetStore.ObjectDefinitions.GetByName(UnitName)!.VisionRange = LongRange;
        foreach (var gameObject in game.GameLogic.Objects)
        {
            if (gameObject.AIUpdate == null)
            {
                continue;
            }

            foreach (var weapon in gameObject.ActiveWeaponSet.Weapons)
            {
                if (weapon != null)
                {
                    weapon.Template.AttackRange = LongRange;
                }
            }
        }
    }

    private static Dictionary<uint, byte[]> PersistedObjects(Game game)
    {
        var result = new Dictionary<uint, byte[]>();
        foreach (var gameObject in game.Scene3D.GameObjects.Objects)
        {
            using var stream = new MemoryStream();
            using (var writer = new StateWriter(stream, game))
            {
                writer.PersistObject(gameObject, "Object");
            }

            result[gameObject.Id.Index] = stream.ToArray();
        }

        return result;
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

    private static uint CurrentFrame(Game game) => game.GameLogic.CurrentFrame.Value;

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
