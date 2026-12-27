using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using Panopticon.Data.Sav;
using Panopticon.DataStructures;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic.Object;

// OP #1235 stage 2. A spotter or solo soldier searches on its command tick, or when an enemy enters weapon range
// and its reaction of ObjectId % 10 frames has elapsed. A 60-frame fallback covers a missed event.
// Units are driven only by game.Update, so each pass runs once per frame. Each pass is the frame Step returns.
[Collection("SerialGameTests")]
public sealed class EventDrivenAttackMoveTests
{
    private const string UnitName = "ChinaInfantryRedGuard";

    // Skirmish players occupy scene slots 2 and 3; slots 0 and 1 hold map-owned objects.
    private const int FirstSkirmishPlayer = 2;

    private const float LongRange = 1200f;
    private const float ShortRange = 300f;

    // Inside the quadtree root (x -213..945, y -213..1006). Positions beyond 1200 from Parking need a 1400+ m offset.
    private static readonly Vector3 UnitPosition = new(300f, 600f, 0f);
    private static readonly Vector3 Parking = new(-150f, -150f, 0f);
    private static readonly Vector3 FarEnemy = new(900f, 900f, 0f);

    [GameFact(SageGame.CncGenerals)]
    public void Order_NearTargetAcquiredOnCommandTick_FarTargetAfterItsReaction()
    {
        using var game = StartGame();
        var near = CreateUnit(game, UnitPosition, 0);
        var nearEnemy = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), 1);
        var far = CreateUnit(game, Parking, 0);
        var farEnemy = CreateUnit(game, Parking + new Vector3(500f, 0f, 0f), 1);

        OrderAttackMove(game, near);
        OrderAttackMove(game, far);

        var commandFrame = Step(game);
        Assert.Equal(nearEnemy.Id, near.CurrentWeapon!.CurrentTarget!.TargetObjectId);
        Assert.False(far.CurrentWeapon!.HasValidTarget);

        var acquiredAt = StepUntilTarget(game, far, 20);
        Assert.Equal(farEnemy.Id, far.CurrentWeapon.CurrentTarget!.TargetObjectId);

        // The command pass only searches within 300 m, so the first poll that sees the far enemy is the next frame.
        Assert.Equal(commandFrame + 1 + Phase(far), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void EnemySpawn_IntoRange_AcquiredPhaseAfterFirstSight()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, 0);
        OrderAttackMove(game, unit);
        Step(game);
        Step(game);
        Step(game);

        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), 1);
        var firstSight = CurrentFrame(game);

        var acquiredAt = StepUntilTarget(game, unit, 20);
        Assert.Equal(enemy.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);
        Assert.Equal(firstSight + Phase(unit), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void EnemyMove_IntoRange_AcquiredPhaseAfterEntry()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, Parking, 0);
        OrderAttackMove(game, unit);
        Step(game);

        // The enemy walks 40 m per frame from 1485 m out. Entry is the first frame whose centre distance is within range.
        var enemy = CreateUnit(game, FarEnemy, 1);
        uint? entryFrame = null;
        uint acquiredAt = 0;
        for (var step = 0; step < 40; step++)
        {
            var position = FarEnemy + new Vector3(-40f * step, 0f, 0f);
            enemy.UpdateTransform(position, null);
            enemy.UpdateColliders();
            if (entryFrame is null && Vector2.Distance(new Vector2(position.X, position.Y), new Vector2(unit.Translation.X, unit.Translation.Y)) <= LongRange)
            {
                entryFrame = CurrentFrame(game);
            }

            var frame = Step(game);
            if (unit.CurrentWeapon!.HasValidTarget)
            {
                acquiredAt = frame;
                break;
            }
        }

        Assert.NotNull(entryFrame);
        Assert.Equal(enemy.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);
        Assert.Equal(entryFrame.Value + Phase(unit), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void EnemyTeleport_IntoRange_AcquiredPhaseAfterJump()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, Parking, 0);
        OrderAttackMove(game, unit);
        Step(game);

        var enemy = CreateUnit(game, FarEnemy, 1);
        Step(game);
        Step(game);
        Assert.False(unit.CurrentWeapon!.HasValidTarget);

        enemy.UpdateTransform(Parking + new Vector3(500f, 0f, 0f), null);
        enemy.UpdateColliders();
        var jumpFrame = CurrentFrame(game);

        var acquiredAt = StepUntilTarget(game, unit, 20);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(jumpFrame + Phase(unit), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void TargetDeath_NextNearestEnemyAcquiredAfterItsReaction()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, 0);
        var nearest = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), 1);
        var second = CreateUnit(game, UnitPosition + new Vector3(400f, 0f, 0f), 1);
        OrderAttackMove(game, unit);

        Step(game);
        Assert.Equal(nearest.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        nearest.Kill();
        var deathFrame = Step(game);
        Assert.False(unit.CurrentWeapon.HasValidTarget);

        // The death pass clears the target and polls the second enemy in range, so its reaction starts on that pass.
        var acquiredAt = StepUntilTarget(game, unit, 20);
        Assert.Equal(second.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(deathFrame + Phase(unit), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void TargetDeath_WithoutReplacement_SearchesOnlyOnFallback()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, 0);
        var target = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), 1);
        OrderAttackMove(game, unit);
        Step(game);
        Assert.Equal(target.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        target.Kill();
        Step(game);

        var commandBefore = Count(game, AttackSearchTrigger.Command);
        var reactionBefore = Count(game, AttackSearchTrigger.Reaction);
        var fallbackBefore = Count(game, AttackSearchTrigger.Fallback);
        var fallbackFrames = new List<uint>();
        for (var step = 0; step < AIUpdate.AttackMoveFarIntervalFrames; step++)
        {
            var before = Count(game, AttackSearchTrigger.Fallback);
            var frame = Step(game);
            Assert.False(unit.CurrentWeapon.HasValidTarget);
            if (Count(game, AttackSearchTrigger.Fallback) > before)
            {
                fallbackFrames.Add(frame);
            }
        }

        Assert.Equal(commandBefore, Count(game, AttackSearchTrigger.Command));
        Assert.Equal(reactionBefore, Count(game, AttackSearchTrigger.Reaction));
        Assert.Equal(fallbackBefore + 1, Count(game, AttackSearchTrigger.Fallback));
        Assert.Single(fallbackFrames, frame => frame % AIUpdate.AttackMoveFarIntervalFrames == FallbackPhase(unit));
    }

    [GameFact(SageGame.CncGenerals)]
    public void OwnershipChange_FriendlyToEnemy_IntoRange_AcquiredPhaseAfterChange()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, 0);
        var formerFriend = CreateUnit(game, UnitPosition + new Vector3(150f, 0f, 0f), 0);
        OrderAttackMove(game, unit);
        Step(game);
        for (var step = 0; step < 5; step++)
        {
            Step(game);
        }

        Assert.False(unit.CurrentWeapon!.HasValidTarget);

        formerFriend.Owner = game.Scene3D.Players[FirstSkirmishPlayer + 1];
        var changeFrame = CurrentFrame(game);

        var acquiredAt = StepUntilTarget(game, unit, 20);
        Assert.Equal(formerFriend.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(changeFrame + Phase(unit), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void WeaponRangeIncrease_BringsEnemyIntoRange_AcquiredPhaseAfterIncrease()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, 0);
        var enemy = CreateUnit(game, UnitPosition + new Vector3(500f, 0f, 0f), 1);

        // Weapon templates are shared by units of one definition, so the short range is set after the enemy's CreateUnit.
        unit.CurrentWeapon!.Template.AttackRange = ShortRange;
        OrderAttackMove(game, unit);
        Step(game);
        for (var step = 0; step < 5; step++)
        {
            Step(game);
        }

        Assert.False(unit.CurrentWeapon.HasValidTarget);

        unit.CurrentWeapon.Template.AttackRange = LongRange;
        var increaseFrame = CurrentFrame(game);

        var acquiredAt = StepUntilTarget(game, unit, 20);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(increaseFrame + Phase(unit), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Reaction_DroppedWhenStimulusLeavesBeforeDue_ReturnStartsNewReaction()
    {
        using var game = StartGame();

        // Phase 3 gives the reaction three frames to be dropped before it is due.
        var unit = UnitWithPhase(game, Parking, 0, 3);
        OrderAttackMove(game, unit);
        Step(game);
        Step(game);

        var enemy = CreateUnit(game, Parking + new Vector3(500f, 0f, 0f), 1);
        var sighted = CurrentFrame(game);
        Step(game);

        // Leave before the reaction is due: the next pass finds the enemy out of range and drops the reaction.
        enemy.UpdateTransform(FarEnemy, null);
        enemy.UpdateColliders();
        Step(game);

        // Return two frames after the sighting, still before the dropped reaction would have been due.
        enemy.UpdateTransform(Parking + new Vector3(500f, 0f, 0f), null);
        enemy.UpdateColliders();
        var returned = CurrentFrame(game);
        Assert.Equal(sighted + 2, returned);

        var acquiredAt = StepUntilTarget(game, unit, 20);
        Assert.Equal(enemy.Id, unit.CurrentWeapon!.CurrentTarget!.TargetObjectId);
        Assert.Equal(returned + Phase(unit), acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void SpotterDeath_HandoverWithPendingReaction_NewSpotterAcquiresUnderItsOwnReaction()
    {
        using var game = StartGame();
        var spotter = UnitWithPhase(game, new Vector3(301f, 650f, 0f), 0, 2);
        var newSpotter = CreateUnit(game, new Vector3(320f, 620f, 0f), 0);
        var memberC = CreateUnit(game, new Vector3(340f, 640f, 0f), 0);
        var memberD = CreateUnit(game, new Vector3(360f, 600f, 0f), 0);
        CreateUnit(game, new Vector3(801f, 650f, 0f), 1);
        Settle(game, spotter, newSpotter, memberC, memberD);

        FormSquads(game, [spotter, newSpotter, memberC, memberD]);
        var squad = SquadOf(spotter)!;

        // The spotter polls the enemy on the frame after the command and holds a reaction due after the kill.
        Step(game);
        Step(game);
        Assert.False(spotter.CurrentWeapon!.HasValidTarget);
        var killFrame = CurrentFrame(game);
        Assert.True(GetField<uint>(spotter.AIUpdate!, "_attackMoveReactionFrame") > killFrame);

        spotter.Kill();
        Assert.Same(newSpotter.AIUpdate, squad.Spotter);

        uint? spotterAcquiredAt = null;
        var memberAcquiredAt = new Dictionary<uint, uint>();
        for (var step = 0; step < 40; step++)
        {
            var frame = Step(game);
            if (spotterAcquiredAt is null && newSpotter.CurrentWeapon!.HasValidTarget)
            {
                spotterAcquiredAt = frame;
            }

            foreach (var member in new[] { memberC, memberD })
            {
                if (!memberAcquiredAt.ContainsKey(member.Id.Index) && member.CurrentWeapon!.HasValidTarget)
                {
                    memberAcquiredAt[member.Id.Index] = frame;
                }
            }
        }

        Assert.NotNull(spotterAcquiredAt);
        Assert.Equal(killFrame + Phase(newSpotter), spotterAcquiredAt.Value);
        Assert.Equal(spotterAcquiredAt.Value, squad.LastContactFrame);

        Assert.Equal(2, memberAcquiredAt.Count);
        foreach (var member in new[] { memberC, memberD })
        {
            var due = spotterAcquiredAt.Value + Phase(member);
            var frame = memberAcquiredAt[member.Id.Index];
            Assert.True(frame >= due, $"Member {member.Id.Index} acquired at {frame}, before due {due}.");
            Assert.True(frame < due + AIUpdate.AttackMoveSearchIntervalFrames, $"Member {member.Id.Index} acquired at {frame}, after due {due}.");
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void SaveLoad_PendingReaction_AcquiresOnTheSameFrameAsUninterruptedRun()
    {
        using var gameA = StartGame();
        var unitA = UnitWithPhase(gameA, Parking, 0, 2);
        OrderAttackMove(gameA, unitA);
        Step(gameA);

        var enemyA = CreateUnit(gameA, Parking + new Vector3(500f, 0f, 0f), 1);
        var sighted = Step(gameA);
        var expectedFrame = sighted + Phase(unitA);
        Assert.Equal(expectedFrame, GetField<uint>(unitA.AIUpdate!, "_attackMoveReactionFrame"));

        // The checkpoint lands after the sighting pass and before the reaction is due.
        var checkpoint = Checkpoint(gameA);
        Assert.True(CurrentFrame(gameA) < expectedFrame);

        var acquiredA = StepUntilTarget(gameA, unitA, 20);

        using var gameB = Restore(checkpoint);
        var unitB = gameB.GameLogic.GetObjectById(unitA.Id)!;
        Assert.Equal(expectedFrame, GetField<uint>(unitB.AIUpdate!, "_attackMoveReactionFrame"));
        Assert.False(GetField<bool>(unitB.AIUpdate!, "_attackMoveCommandSearchPending"));

        var acquiredB = StepUntilTarget(gameB, unitB, 20);
        var enemyB = gameB.GameLogic.GetObjectById(enemyA.Id)!;
        Assert.Equal(enemyB.Id, unitB.CurrentWeapon!.CurrentTarget!.TargetObjectId);

        Assert.Equal(expectedFrame, acquiredA);
        Assert.Equal(acquiredA, acquiredB);
    }

    [GameFact(SageGame.CncGenerals)]
    public void EnemyPlayerIdAtOrAbove64_TriggersReaction()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, 0);
        var lateOwner = new Player(64u, null, default, game);
        unit.Owner.Enemies.Add(lateOwner);
        lateOwner.Enemies.Add(unit.Owner);

        var definition = game.AssetStore.ObjectDefinitions.GetByName(UnitName);
        definition.VisionRange = LongRange;
        var enemy = game.Scene3D.GameObjects.CreateObject(definition, lateOwner);
        enemy.UpdateTransform(UnitPosition + new Vector3(500f, 0f, 0f), null);
        enemy.UpdateColliders();

        OrderAttackMove(game, unit);
        var commandFrame = Step(game);
        Assert.False(unit.CurrentWeapon!.HasValidTarget);

        var reactionBefore = Count(game, AttackSearchTrigger.Reaction);
        var acquiredAt = StepUntilTarget(game, unit, 20);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(commandFrame + 1 + Phase(unit), acquiredAt);
        Assert.Equal(reactionBefore + 1, Count(game, AttackSearchTrigger.Reaction));
    }

    [GameFact(SageGame.CncGenerals)]
    public void NoEnemy_SoloRunsCommandSearchThenOneFallbackPerSixtyFrames()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, UnitPosition, 0);
        OrderAttackMove(game, unit);

        var commandBefore = Count(game, AttackSearchTrigger.Command);
        Step(game);
        Assert.Equal(commandBefore + 1, Count(game, AttackSearchTrigger.Command));

        var reactionBefore = Count(game, AttackSearchTrigger.Reaction);
        var fallbackBefore = Count(game, AttackSearchTrigger.Fallback);
        var commandAfterOrder = Count(game, AttackSearchTrigger.Command);
        var fallbackFrames = new List<uint>();
        for (var step = 0; step < 3 * AIUpdate.AttackMoveFarIntervalFrames; step++)
        {
            var before = Count(game, AttackSearchTrigger.Fallback);
            var frame = Step(game);
            if (Count(game, AttackSearchTrigger.Fallback) > before)
            {
                fallbackFrames.Add(frame);
            }
        }

        Assert.Equal(commandAfterOrder, Count(game, AttackSearchTrigger.Command));
        Assert.Equal(reactionBefore, Count(game, AttackSearchTrigger.Reaction));
        Assert.Equal(fallbackBefore + 3, Count(game, AttackSearchTrigger.Fallback));
        Assert.Equal(3, fallbackFrames.Count);
        Assert.All(fallbackFrames, frame => Assert.Equal(FallbackPhase(unit), frame % AIUpdate.AttackMoveFarIntervalFrames));
        Assert.Equal(AIUpdate.AttackMoveFarIntervalFrames, fallbackFrames[1] - fallbackFrames[0]);
        Assert.Equal(AIUpdate.AttackMoveFarIntervalFrames, fallbackFrames[2] - fallbackFrames[1]);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Version5Stream_LoadsWithNoPendingReactionOrCommandSearch()
    {
        using var game = StartGame();
        var spotter = CreateUnit(game, UnitPosition, 0);
        var member = CreateUnit(game, UnitPosition + new Vector3(20f, 0f, 0f), 0);
        var enemy = CreateUnit(game, FarEnemy, 1);
        var list = new List<GameObject> { spotter, member };
        Settle(game, list.ToArray());
        foreach (var unit in list)
        {
            unit.AIUpdate!.SetTargetPoint(unit.Translation + new Vector3(0f, -150f, 0f));
        }

        game.GameLogic.AttackMoveSquadRegistry.ConfigureAttackMoveSquads(list, CurrentFrame(game));
        var squad = SquadOf(member)!;
        var ai = member.AIUpdate!;

        // Squad fields the v5 block carries (squad id and contact reaction), plus the two version-6 tail fields.
        ai.ScheduleContactReaction(CurrentFrame(game) + 3, enemy.Id);
        var contactFrame = GetField<uint>(ai, "_contactReactionFrame");
        SetField(ai, "_attackMoveReactionFrame", 4242u);
        SetField(ai, "_attackMoveCommandSearchPending", true);
        var squadId = squad.Id;

        byte[] v6;
        using (var stream = new MemoryStream())
        {
            using (var writer = new StateWriter(stream, game))
            {
                ai.Load(writer);
            }

            v6 = stream.ToArray();
        }

        // Layout: version byte first, then the version-6 tail (reaction frame UInt32, command-pending Boolean) last.
        Assert.Equal((byte)6, v6[0]);
        var tail = v6[^5..];
        Assert.Equal(4242u, System.BitConverter.ToUInt32(tail, 0));
        Assert.Equal((byte)1, tail[4]);

        var v5 = v6[..^5];
        v5[0] = 5;

        // Non-default values before the load, so the assertions observe what the stream restores.
        SetField(ai, "_attackMoveReactionFrame", 9999u);
        SetField(ai, "_attackMoveCommandSearchPending", true);
        SetField(ai, "_hasContactReaction", false);
        SetField(ai, "_contactReactionFrame", 0u);
        SetField(ai, "_contactReactionEnemyId", ObjectId.Invalid);
        SetField(ai, "_restoredAttackMoveSquadId", 0L);

        using (var stream = new MemoryStream(v5, writable: false))
        {
            using var reader = new StateReader(stream, game);
            ai.Load(reader);
            Assert.Equal(stream.Length, stream.Position);
        }

        // uint.MaxValue is the reaction-none sentinel (AIUpdate.NoReaction).
        Assert.Equal(uint.MaxValue, GetField<uint>(ai, "_attackMoveReactionFrame"));
        Assert.False(GetField<bool>(ai, "_attackMoveCommandSearchPending"));
        Assert.True(GetField<bool>(ai, "_hasContactReaction"));
        Assert.Equal(contactFrame, GetField<uint>(ai, "_contactReactionFrame"));
        Assert.Equal(enemy.Id, GetField<ObjectId>(ai, "_contactReactionEnemyId"));
        Assert.Equal(squadId, GetField<long>(ai, "_restoredAttackMoveSquadId"));
        Assert.Same(squad, SquadOf(member));
    }

    private static uint Phase(GameObject unit) => unit.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames;

    private static void SetField<T>(object instance, string name, T value)
    {
        var field = FindField(instance.GetType(), name);
        Assert.NotNull(field);
        field.SetValue(instance, value);
    }

    private static uint FallbackPhase(GameObject unit) => unit.Id.Index % AIUpdate.AttackMoveFarIntervalFrames;

    private static AttackAwarenessGrid Grid(Game game) => ((HordeNeighbourQuadtree)game.GameEngine.Quadtree).AttackGrid;

    private static long Count(Game game, AttackSearchTrigger trigger) => Grid(game).TriggerCounts[(int)trigger];

    /// <summary>Advances one frame and returns the frame its passes ran on.</summary>
    private static uint Step(Game game)
    {
        var frame = CurrentFrame(game);
        game.Update([]);
        return frame;
    }

    /// <summary>Steps until the unit holds a target and returns the frame whose pass acquired it.</summary>
    private static uint StepUntilTarget(Game game, GameObject unit, int maxSteps)
    {
        for (var step = 0; step < maxSteps; step++)
        {
            var frame = Step(game);
            if (unit.CurrentWeapon!.HasValidTarget)
            {
                return frame;
            }
        }

        Assert.Fail($"Unit {unit.Id.Index} held no target within {maxSteps} frames.");
        return 0;
    }

    /// <summary>Creates units until one has an ObjectId phase of at least <paramref name="minPhase"/>. Discarded units stay idle.</summary>
    private static GameObject UnitWithPhase(Game game, Vector3 position, int playerIndex, uint minPhase)
    {
        GameObject unit;
        do
        {
            unit = CreateUnit(game, position, playerIndex);
        }
        while (Phase(unit) < minPhase);

        return unit;
    }

    private static void FormSquads(Game game, IEnumerable<GameObject> units)
    {
        var list = new List<GameObject>(units);
        foreach (var unit in list)
        {
            unit.AIUpdate!.SetTargetPoint(unit.Translation + new Vector3(0f, -150f, 0f));
        }

        game.GameLogic.AttackMoveSquadRegistry.ConfigureAttackMoveSquads(list, CurrentFrame(game));
    }

    private static AttackMoveSquad? SquadOf(GameObject unit) => GetField<AttackMoveSquad>(unit.AIUpdate!, "_attackMoveSquad");

    /// <summary>
    /// Steps until each unit's next AI pass is due on the current frame. A unit created or last passed earlier runs
    /// on its NextCallFrame, so an order issued before that frame would have its command tick one frame late.
    /// </summary>
    private static void Settle(Game game, params GameObject[] units)
    {
        foreach (var unit in units)
        {
            while (unit.AIUpdate!.NextCallFrame.Value > CurrentFrame(game))
            {
                Step(game);
            }
        }
    }

    /// <summary>Settles the unit, then issues the attack-move order, so the next Step is the command tick.</summary>
    private static void OrderAttackMove(Game game, GameObject unit)
    {
        Settle(game, unit);
        StartAttackMove(unit.AIUpdate!);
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
        var definition = game.AssetStore.ObjectDefinitions.GetByName(UnitName);
        // Mirrors DistanceBandedAttackMoveTests: the quadtree query is bounded by the definition's vision range.
        definition.VisionRange = LongRange;
        var unit = scene.GameObjects.CreateObject(definition, scene.Players[FirstSkirmishPlayer + playerIndex]);
        unit.UpdateTransform(position, null);
        unit.UpdateColliders();
        unit.CurrentWeapon!.Template.AttackRange = LongRange;
        return unit;
    }

    private static T GetField<T>(object instance, string name)
    {
        var field = FindField(instance.GetType(), name);
        Assert.NotNull(field);
        return (T)field.GetValue(instance)!;
    }

    // Walks base types: AIUpdate fields are inherited by the derived update classes (dozer, jet, ...).
    private static FieldInfo? FindField(System.Type? type, string name)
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
        game.AssetStore.ObjectDefinitions.GetByName(UnitName)!.VisionRange = LongRange;
        foreach (var gameObject in game.GameLogic.Objects)
        {
            if (gameObject.AIUpdate != null && gameObject.CurrentWeapon != null)
            {
                gameObject.CurrentWeapon.Template.AttackRange = LongRange;
            }
        }

        // Enemies are a player-level relation, so the restored fixture declares it again as StartGame does.
        var players = game.Scene3D.Players;
        players[FirstSkirmishPlayer].Enemies.Add(players[FirstSkirmishPlayer + 1]);
        players[FirstSkirmishPlayer + 1].Enemies.Add(players[FirstSkirmishPlayer]);
        return game;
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
