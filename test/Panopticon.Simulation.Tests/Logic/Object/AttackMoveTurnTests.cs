using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic.Object;

// Turning toward a target with no route (OP #1319). Geometry notes:
// - Enemies sit 150 m from the unit, inside the 300 m near band, so the unit's own scan acquires them.
// - The unit spawns at yaw -0.29 rad. AIUpdate.Update compares the signed angle delta with 0.1 rad, so a target
//   at a negative delta counts as already reached. Enemies are placed due north, which needs a positive turn.

[Collection("SerialGameTests")]
public sealed class AttackMoveTurnTests
{
    private const string UnitName = "ChinaInfantryRedGuard";

    // Skirmish players occupy scene slots 2 and 3; slots 0 and 1 hold map-owned objects.
    private const int FirstSkirmishPlayer = 2;

    private const float LongRange = 1200f;

    // Enough frames for a 180 degree turn at infantry turn rates, with headroom.
    private const int TurnFrameBudget = 300;

    private static readonly Vector3 UnitPosition = new(300f, 600f, 0f);
    private static readonly Vector3 NorthEnemyOffset = new(0f, 150f, 0f);

    [GameFact(SageGame.CncGenerals)]
    public void Turn_WithoutRoute_KeepsAttackMove()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var enemy = CreateUnit(game, UnitPosition + NorthEnemyOffset, playerIndex: 1);
        var ai = unit.AIUpdate!;

        ai.ConfigureAttackMove(true);
        RunUntilTurnFinishes(game, unit, TurnFrameBudget);

        Assert.True(GetField<bool>(ai, "_isAttackPath"), "Turning to face a target ended attack-move.");
        Assert.Equal(enemy.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Turn_WithoutRoute_KeepsSquadMembership()
    {
        using var game = StartGame();
        var spotter = CreateUnit(game, new Vector3(301f, 650f, 0f), playerIndex: 0);
        var member = CreateUnit(game, new Vector3(399f, 650f, 0f), playerIndex: 0);
        var enemy = CreateUnit(game, new Vector3(301f, 800f, 0f), playerIndex: 1);
        game.GameLogic.AttackMoveSquadRegistry.ConfigureAttackMoveSquads([spotter, member], CurrentFrame(game));
        var squad = SquadOf(spotter);
        Assert.NotNull(squad);
        Assert.Equal(2, squad.MemberCount);

        RunUntilTurnFinishes(game, spotter, TurnFrameBudget);

        Assert.Same(squad, SquadOf(spotter));
        Assert.Equal(2, squad.MemberCount);
        Assert.Equal(enemy.Id, spotter.CurrentWeapon!.CurrentTarget!.TargetObjectId);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Turn_WithoutRoute_TargetDies_AcquiresSecondEnemy()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var firstEnemy = CreateUnit(game, UnitPosition + NorthEnemyOffset, playerIndex: 1);
        var ai = unit.AIUpdate!;

        ai.ConfigureAttackMove(true);
        RunUntilTurnFinishes(game, unit, TurnFrameBudget);

        firstEnemy.Kill();
        Assert.True(firstEnemy.IsEffectivelyDead);
        var secondEnemy = CreateUnit(game, UnitPosition + new Vector3(0f, -150f, 0f), playerIndex: 1);

        // The dead target clears on the next update; the replacement is found on the next near scan.
        for (var step = 0; step <= AIUpdate.AttackMoveSearchIntervalFrames + 2; step++)
        {
            ai.Update();
            if (unit.CurrentWeapon!.CurrentTarget?.TargetObjectId == secondEnemy.Id)
            {
                return;
            }

            game.Update([]);
        }

        Assert.Fail("Attack-move did not acquire the second living enemy after the first target died.");
    }

    [GameFact(SageGame.CncGenerals)]
    public void Turn_NotAttackMoving_StopsWhenTurnFinishes()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, playerIndex: 0);
        var enemy = CreateUnit(game, UnitPosition + NorthEnemyOffset, playerIndex: 1);
        var ai = unit.AIUpdate!;

        // A plain move-order target: the weapon is set directly, since attack-move acquisition is off.
        unit.CurrentWeapon!.SetTarget(new WeaponTarget(game.Scene3D.GameObjects, enemy.Id));
        ai.SetSpeed(5f);
        unit.ModelConditionFlags.Set(ModelConditionFlag.Moving, true);

        RunUntilTurnFinishes(game, unit, TurnFrameBudget);

        Assert.False(GetField<bool>(ai, "_isAttackPath"));
        Assert.Equal(0f, unit.Speed);
        Assert.False(unit.ModelConditionFlags.Get(ModelConditionFlag.Moving));
    }

    [GameFact(SageGame.CncGenerals)]
    public void RouteEnd_EndsAttackMove_AndLeavesSquad()
    {
        using var game = StartGame();
        var first = CreateUnit(game, new Vector3(301f, 650f, 0f), playerIndex: 0);
        var second = CreateUnit(game, new Vector3(399f, 650f, 0f), playerIndex: 0);
        var units = new List<GameObject> { first, second };
        first.AIUpdate!.SetTargetPoint(first.Translation + new Vector3(0f, -150f, 0f));

        // The second route is longer, so it is still attack-moving when the first unit arrives.
        second.AIUpdate!.SetTargetPoint(second.Translation + new Vector3(0f, -300f, 0f));

        game.GameLogic.AttackMoveSquadRegistry.ConfigureAttackMoveSquads(units, CurrentFrame(game));
        var squad = SquadOf(first);
        Assert.NotNull(squad);
        Assert.Same(first.AIUpdate, squad.Spotter);

        var ai = first.AIUpdate!;
        for (var step = 0; step < 1500 && GetField<bool>(ai, "_isAttackPath"); step++)
        {
            foreach (var unit in units)
            {
                unit.AIUpdate!.Update();
            }

            game.Update([]);
        }

        Assert.False(GetField<bool>(ai, "_isAttackPath"), "The route did not finish within the frame budget.");
        Assert.Empty(ai.TargetPoints);
        Assert.Null(SquadOf(first));
        Assert.Same(second.AIUpdate, squad.Spotter);
        Assert.Equal(1, squad.MemberCount);
    }

    /// <summary>
    /// Updates the unit until it has turned to face its weapon target and the turn finished. Fails if the target
    /// needed no turn, because then the test would not exercise the turn branch.
    /// </summary>
    private static void RunUntilTurnFinishes(Game game, GameObject unit, int maxFrames)
    {
        var ai = unit.AIUpdate!;
        var turning = false;
        for (var step = 0; step < maxFrames; step++)
        {
            ai.Update();
            if (unit.CurrentWeapon!.CurrentTarget != null)
            {
                if (GetField<Vector3?>(ai, "_targetDirection").HasValue)
                {
                    turning = true;
                }
                else
                {
                    Assert.True(turning, "The target needed no turn; the fixture must place it at a positive angle from the unit's yaw.");
                    return;
                }
            }

            game.Update([]);
        }

        Assert.Fail($"The turn did not finish within {maxFrames} frames.");
    }

    private static AttackMoveSquad? SquadOf(GameObject unit) => GetField<AttackMoveSquad>(unit.AIUpdate!, "_attackMoveSquad");

    private static uint CurrentFrame(Game game) => game.GameEngine.GameLogic.CurrentFrame.Value;

    private static GameObject CreateUnit(Game game, Vector3 position, int playerIndex)
    {
        var scene = game.Scene3D;
        var definition = game.AssetStore.ObjectDefinitions.GetByName(UnitName);
        // Mirrors SquadSpotterAttackMoveTests: the quadtree query is bounded by the definition's vision range.
        definition.VisionRange = LongRange;
        var unit = scene.GameObjects.CreateObject(definition, scene.Players[FirstSkirmishPlayer + playerIndex]);
        unit.UpdateTransform(position, null);
        unit.UpdateColliders();
        if (unit.CurrentWeapon != null)
        {
            unit.CurrentWeapon.Template.AttackRange = LongRange;
        }

        return unit;
    }

    // Walks base types: AIUpdate fields are inherited by the derived update classes (dozer, jet, ...).
    private static T GetField<T>(object instance, string name)
    {
        var field = FindField(instance.GetType(), name);
        Assert.NotNull(field);
        return (T)field.GetValue(instance)!;
    }

    private static FieldInfo? FindField(Type? type, string name)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var field = current.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (field != null)
            {
                return field;
            }
        }

        return null;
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
