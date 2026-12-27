using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Data.Sav;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic.Object;

// Squad spotter acquisition (OP #1242). Geometry notes:
// - Cells are 100 m squares on X/Y. SpotterPosition and MemberPosition share the cell x 300..400, y 600..700.
// - The enemy sits 220 m east of the member and 318 m east of the spotter, beyond the spotter's 300 m near band.
//   The spotter sees it only on its full-range frame, so contact timing is predictable.
// - Units drift north along their attack-move route. The drift is on Y only, so X distances stay fixed.

[Collection("SerialGameTests")]
public sealed class SquadSpotterAttackMoveTests
{
    private const string UnitName = "ChinaInfantryRedGuard";

    // Skirmish players occupy scene slots 2 and 3; slots 0 and 1 hold map-owned objects.
    private const int FirstSkirmishPlayer = 2;

    private const float LongRange = 1200f;

    // The spotter's full scan lands this many frames after the command frame.
    private const uint ScanLeadFrames = 25;

    private static readonly Vector3 SpotterPosition = new(301f, 650f, 0f);
    private static readonly Vector3 MemberPosition = new(399f, 650f, 0f);
    private static readonly Vector3 FarEnemyPosition = new(619f, 650f, 0f);

    [GameFact(SageGame.CncGenerals)]
    public void Formation_ChunksOneCellIntoSquadsOfTenByObjectId()
    {
        using var game = StartGame();
        var units = new List<GameObject>();
        for (var i = 0; i < 23; i++)
        {
            units.Add(CreateUnit(game, new Vector3(300f + i % 5 * 18f, 600f + i / 5 * 15f, 0f), playerIndex: 0));
        }

        FormSquads(game, units);

        var groups = units
            .GroupBy(unit => SquadOf(unit)!.Id)
            .OrderBy(group => group.Min(unit => unit.Id.Index))
            .ToList();
        Assert.Equal(3, groups.Count);

        var sorted = units.OrderBy(unit => unit.Id.Index).ToList();
        for (var chunk = 0; chunk < groups.Count; chunk++)
        {
            var expected = sorted.Skip(chunk * 10).Take(10).Select(unit => unit.Id.Index).ToList();
            var actual = groups[chunk].Select(unit => unit.Id.Index).OrderBy(index => index).ToList();
            Assert.Equal(expected, actual);
            Assert.Equal(expected.Count, SquadOf(groups[chunk].First())!.MemberCount);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void Formation_NeverSharesSquadAcrossCells()
    {
        using var game = StartGame();
        var westA = CreateUnit(game, new Vector3(350f, 600f, 0f), playerIndex: 0);
        var east = CreateUnit(game, new Vector3(450f, 600f, 0f), playerIndex: 0);
        var westB = CreateUnit(game, new Vector3(350f, 620f, 0f), playerIndex: 0);

        FormSquads(game, [westA, east, westB]);

        Assert.NotNull(SquadOf(east));
        Assert.Same(SquadOf(westA), SquadOf(westB));
        Assert.NotSame(SquadOf(westA), SquadOf(east));
        Assert.Equal(2, SquadOf(westA)!.MemberCount);
        Assert.Equal(1, SquadOf(east)!.MemberCount);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Formation_IneligibleUnitsGetNoSquad()
    {
        using var game = StartGame();
        var soldier = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var jet = CreateUnit(game, MemberPosition, playerIndex: 0, unitName: "ChinaJetMiG");
        var dozer = CreateUnit(game, new Vector3(350f, 620f, 0f), playerIndex: 0, unitName: "AmericaVehicleDozer");

        // The dozer premise: units without a weapon are excluded from squads.
        Assert.Null(dozer.CurrentWeapon);
        FormSquads(game, [soldier, jet, dozer]);

        Assert.NotNull(SquadOf(soldier));
        Assert.Null(SquadOf(jet));
        Assert.False(jet.AIUpdate!.IsAttackMoveEligible);
        Assert.Null(SquadOf(dozer));
    }

    [GameFact(SageGame.CncGenerals)]
    public void Formation_IsDeterministic_AcrossIdenticalRuns()
    {
        var first = FormationSignature();
        var second = FormationSignature();

        Assert.True(first.Any(entry => entry.SquadId != 0), "Formation produced no squads.");
        Assert.Equal(first, second);
    }

    [GameFact(SageGame.CncGenerals)]
    public void NewOrder_RemovesSoldierFromSquad_AndKeepsRemainingMembership()
    {
        using var game = StartGame();
        var a = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var b = CreateUnit(game, new Vector3(320f, 620f, 0f), playerIndex: 0);
        var c = CreateUnit(game, new Vector3(340f, 640f, 0f), playerIndex: 0);
        FormSquads(game, [a, b, c]);
        var squad = SquadOf(a);
        Assert.Equal(3, squad!.MemberCount);

        b.AIUpdate!.ConfigureAttackMove(false);
        Assert.Null(SquadOf(b));
        Assert.Same(squad, SquadOf(a));
        Assert.Same(squad, SquadOf(c));
        Assert.Equal(2, squad.MemberCount);

        c.AIUpdate!.ResetMovementIntent();
        Assert.Null(SquadOf(c));
        Assert.Same(squad, SquadOf(a));
        Assert.Equal(1, squad.MemberCount);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Spotter_IsLowestLivingMember_AndKillReassignsWithoutAdvancingFrame()
    {
        using var game = StartGame();
        var a = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var b = CreateUnit(game, new Vector3(320f, 620f, 0f), playerIndex: 0);
        var c = CreateUnit(game, new Vector3(340f, 640f, 0f), playerIndex: 0);
        FormSquads(game, [a, b, c]);
        var squad = SquadOf(a)!;
        var frame = CurrentFrame(game);

        Assert.Same(a.AIUpdate, squad.Spotter);

        a.Kill();
        Assert.Equal(frame, CurrentFrame(game));
        Assert.Same(b.AIUpdate, squad.Spotter);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Spotter_ReassignsOnLeaveAndOnArrival()
    {
        using var game = StartGame();
        var a = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var b = CreateUnit(game, new Vector3(320f, 620f, 0f), playerIndex: 0);
        var c = CreateUnit(game, new Vector3(340f, 640f, 0f), playerIndex: 0);
        FormSquads(game, [a, b, c]);
        var squad = SquadOf(a)!;

        a.AIUpdate!.ConfigureAttackMove(false);
        Assert.Same(b.AIUpdate, squad.Spotter);

        // StopMovingOnly is the arrival path: it ends the route and must hand the spotter role on.
        typeof(AIUpdate).GetMethod("StopMovingOnly", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(b.AIUpdate, null);
        Assert.Null(SquadOf(b));
        Assert.Same(c.AIUpdate, squad.Spotter);
        Assert.Equal(1, squad.MemberCount);
    }

    [GameFact(SageGame.CncGenerals)]
    public void ReassignedSpotter_AcquiresUnderItsOwnReaction()
    {
        using var game = StartGame();
        var a = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var b = CreateUnit(game, MemberPosition, playerIndex: 0);
        var c = CreateUnit(game, new Vector3(340f, 640f, 0f), playerIndex: 0);
        var enemy = CreateUnit(game, MemberPosition + new Vector3(500f, 0f, 0f), playerIndex: 1);
        FormSquads(game, [a, b, c]);
        a.Kill();

        // 500 m is beyond the 300 m command search. The new spotter's first poll is the frame after the command, and its reaction follows.
        var commandFrame = CurrentFrame(game);
        var expectedFrame = commandFrame + 1 + b.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames;

        uint? acquiredAt = null;
        for (var step = 0; step <= AIUpdate.AttackMoveSearchIntervalFrames + 2 && acquiredAt is null; step++)
        {
            var frame = CurrentFrame(game);
            b.AIUpdate!.Update();
            if (b.CurrentWeapon!.HasValidTarget)
            {
                acquiredAt = frame;
                Assert.Equal(enemy.Id, b.CurrentWeapon.CurrentTarget!.TargetObjectId);
            }

            c.AIUpdate!.Update();
            game.Update([]);
        }

        Assert.Equal(expectedFrame, acquiredAt);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Spotter_AcquiresAt200m_OnCommandFrame()
    {
        using var game = StartGame();
        var spotter = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var member = CreateUnit(game, MemberPosition, playerIndex: 0);

        // The enemy is 200 m from the spotter, inside its 300 m near band, and 102 m from the member.
        var enemy = CreateUnit(game, SpotterPosition + new Vector3(200f, 0f, 0f), playerIndex: 1);
        var commandFrame = CurrentFrame(game);
        FormSquads(game, [spotter, member]);

        spotter.AIUpdate!.Update();

        Assert.Equal(commandFrame, CurrentFrame(game));
        Assert.True(spotter.CurrentWeapon!.HasValidTarget);
        Assert.Equal(enemy.Id, spotter.CurrentWeapon.CurrentTarget!.TargetObjectId);
    }

    [GameFact(SageGame.CncGenerals)]
    public void SoloSoldier_AcquiresAt200m_OnCommandFrame()
    {
        using var game = StartGame();
        var unit = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var enemy = CreateUnit(game, SpotterPosition + new Vector3(200f, 0f, 0f), playerIndex: 1);
        StartAttackMove(unit.AIUpdate!);
        Assert.Null(SquadOf(unit));

        unit.AIUpdate!.Update();

        Assert.True(unit.CurrentWeapon!.HasValidTarget);
        Assert.Equal(enemy.Id, unit.CurrentWeapon.CurrentTarget!.TargetObjectId);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Member_DoesNotAcquireBeyondItsScan_BeforeSpotterReaction()
    {
        using var game = StartGame();
        var spotter = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var member = CreateUnit(game, MemberPosition, playerIndex: 0);
        CreateUnit(game, FarEnemyPosition, playerIndex: 1);
        var commandFrame = CurrentFrame(game);
        FormSquads(game, [spotter, member]);

        // The enemy is 220 m from the member, beyond its 100 m scan. Only the spotter's contact can bring it in, so the
        // member must hold no target until the spotter has acquired. Member passes run through the engine only.
        uint? spotterFrame = null;
        for (var step = 0; step < ScanLeadFrames && spotterFrame is null; step++)
        {
            var frame = CurrentFrame(game);
            spotter.AIUpdate!.Update();
            if (spotter.CurrentWeapon!.HasValidTarget)
            {
                spotterFrame = frame;
            }

            Assert.False(member.CurrentWeapon!.HasValidTarget, $"Member acquired before spotter contact (frame {frame}, command {commandFrame}).");
            game.Update([]);
        }

        Assert.NotNull(spotterFrame);
        Assert.Equal(commandFrame + 1 + spotter.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames, spotterFrame.Value);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Member_AcquiresAt80m_OnCommandFrame_ByOwnScan()
    {
        using var game = StartGame();
        var spotter = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var member = CreateUnit(game, MemberPosition, playerIndex: 0);
        var enemy = CreateUnit(game, MemberPosition + new Vector3(0f, -80f, 0f), playerIndex: 1);
        var commandFrame = CurrentFrame(game);
        FormSquads(game, [spotter, member]);

        // The member updates first, so an acquisition here cannot be contact from the spotter.
        member.AIUpdate!.Update();
        Assert.Equal(commandFrame, CurrentFrame(game));
        Assert.True(member.CurrentWeapon!.HasValidTarget);
        Assert.Equal(enemy.Id, member.CurrentWeapon.CurrentTarget!.TargetObjectId);
        Assert.Equal(0u, SquadOf(spotter)!.LastContactFrame);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Member_AcquiresSpottedEnemy_ThroughContactRadius_AfterSpotterReaction()
    {
        using var game = StartGame();
        var spotter = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var member = CreateUnit(game, MemberPosition, playerIndex: 0);
        var enemy = CreateUnit(game, FarEnemyPosition, playerIndex: 1);
        var commandFrame = CurrentFrame(game);
        FormSquads(game, [spotter, member]);
        var squad = SquadOf(spotter)!;

        // The enemy is 318 m from the spotter, beyond the 300 m command search, so the spotter's reaction finds it.
        var spotterFrameExpected = commandFrame + 1 + spotter.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames;

        uint? spotterFrame = null;
        uint? memberFrame = null;
        for (var step = 0; step < ScanLeadFrames + 12; step++)
        {
            var frame = CurrentFrame(game);
            spotter.AIUpdate!.Update();
            if (spotterFrame is null && spotter.CurrentWeapon!.HasValidTarget)
            {
                spotterFrame = frame;
                Assert.Equal(enemy.Id, spotter.CurrentWeapon.CurrentTarget!.TargetObjectId);
            }

            member.AIUpdate!.Update();
            if (memberFrame is null && member.CurrentWeapon!.HasValidTarget)
            {
                memberFrame = frame;
                Assert.Equal(enemy.Id, member.CurrentWeapon.CurrentTarget!.TargetObjectId);
            }

            game.Update([]);
        }

        Assert.Equal(spotterFrameExpected, spotterFrame);
        Assert.Equal(spotterFrameExpected, squad.LastContactFrame);
        Assert.Equal(enemy.Id, squad.LastContactEnemyId);

        // Contact is due at contactFrame + ObjectId % 10 and fires on the member's first gate at or after that frame.
        var due = spotterFrameExpected + member.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames;
        Assert.NotNull(memberFrame);
        Assert.True(memberFrame >= due, $"Member acquired at {memberFrame}, before due frame {due}.");
        Assert.True(memberFrame < due + AIUpdate.AttackMoveSearchIntervalFrames, $"Member acquired at {memberFrame}, more than one gate after due {due}.");
    }

    [GameFact(SageGame.CncGenerals)]
    public void ContactReactions_FireWithinIdPhaseDelay_AcrossSeveralDelays()
    {
        using var game = StartGame();
        var spotter = CreateUnit(game, SpotterPosition, playerIndex: 0);
        var members = new List<GameObject>();
        for (var i = 0; i < 5; i++)
        {
            members.Add(CreateUnit(game, new Vector3(360f + i * 8f, 620f + i * 8f, 0f), playerIndex: 0));
        }

        CreateUnit(game, FarEnemyPosition, playerIndex: 1);
        var commandFrame = CurrentFrame(game);
        FormSquads(game, [spotter, .. members]);

        // The spotter's reaction makes the contact; the members respond from that frame.
        uint? contactFrame = null;
        var acquiredAt = new Dictionary<uint, uint>();
        for (var step = 0; step < ScanLeadFrames + 20; step++)
        {
            var frame = CurrentFrame(game);
            spotter.AIUpdate!.Update();
            if (contactFrame is null && spotter.CurrentWeapon!.HasValidTarget)
            {
                contactFrame = frame;
            }

            foreach (var member in members)
            {
                member.AIUpdate!.Update();
                if (!acquiredAt.ContainsKey(member.Id.Index) && member.CurrentWeapon!.HasValidTarget)
                {
                    acquiredAt[member.Id.Index] = frame;
                }
            }

            game.Update([]);
        }

        Assert.NotNull(contactFrame);
        Assert.Equal(commandFrame + 1 + spotter.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames, contactFrame.Value);
        Assert.Equal(members.Count, acquiredAt.Count);
        foreach (var member in members)
        {
            var delay = member.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames;
            var frame = acquiredAt[member.Id.Index];
            Assert.True(frame >= contactFrame.Value + delay, $"Member {member.Id.Index} acquired at {frame}, before {contactFrame.Value + delay}.");
            Assert.True(frame < contactFrame.Value + delay + AIUpdate.AttackMoveSearchIntervalFrames);
        }

        var distinctDelays = members.Select(member => member.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames).Distinct().Count();
        Assert.True(distinctDelays >= 2, $"Expected at least two distinct reaction delays; found {distinctDelays}.");
    }

    [GameFact(SageGame.CncGenerals)]
    public void Checkpoint_RestoresSquadState_AndReactionClearsAtSameFrame()
    {
        // A reaction due at contact + phase clears on the first gate at or after it, at most 18 frames after contact.
        // The spotter full-range scan lands 23 frames after contact, so this window must stay below that.
        const int lockstepFrames = 20;
        using var gameA = StartGame();
        var unitsA = new List<GameObject>
        {
            CreateUnit(gameA, SpotterPosition, playerIndex: 0),
        };
        for (var i = 0; i < 4; i++)
        {
            unitsA.Add(CreateUnit(gameA, new Vector3(360f + i * 8f, 620f + i * 8f, 0f), playerIndex: 0));
        }

        // 450 m from the spotter, so no near scan reaches it and the full-range frame lies beyond the lockstep window.
        var enemyA = CreateUnit(gameA, SpotterPosition + new Vector3(450f, 0f, 0f), playerIndex: 1);
        AlignCommandForSpotterFullScan(gameA, unitsA[0]);
        FormSquads(gameA, unitsA);

        // The contact comes from RecordContact, the same call the spotter makes on acquisition.
        StepFrame(gameA, unitsA);
        StepFrame(gameA, unitsA);
        var contactFrame = CurrentFrame(gameA);
        SquadOf(unitsA[0])!.RecordContact(enemyA.Id, contactFrame);
        var membersA = unitsA.Skip(1).ToList();
        Assert.All(membersA, unit => Assert.True(GetField<bool>(unit.AIUpdate!, "_hasContactReaction")));

        byte[] checkpoint;
        using (var stream = new MemoryStream())
        {
            using (var writer = new StateWriter(stream, gameA))
            {
                SaveFile.Persist(writer, SaveFile.IsLogicChunk);
            }

            checkpoint = stream.ToArray();
        }

        // _nextAttackMoveSearchFrame is not persisted, so a restored soldier starts with a gate of 0. The uninterrupted
        // run gets the same gate so both runs compare from identical scan schedules.
        foreach (var unit in unitsA)
        {
            SetField(unit.AIUpdate!, "_nextAttackMoveSearchFrame", 0u);
        }

        var stateA = unitsA.Select(unit => SquadState(unit)).ToList();

        using var gameB = StartGame();
        using (var stream = new MemoryStream(checkpoint, writable: false))
        {
            SaveFile.LoadFromStream(stream, gameB);
        }

        // Enemies are a player-level relation, so the restored fixture declares it again as StartGame does.
        var players = gameB.Scene3D.Players;
        players[FirstSkirmishPlayer].Enemies.Add(players[FirstSkirmishPlayer + 1]);
        players[FirstSkirmishPlayer + 1].Enemies.Add(players[FirstSkirmishPlayer]);

        Assert.Equal(CurrentFrame(gameA), CurrentFrame(gameB));
        var unitsB = unitsA.Select(unit => gameB.GameLogic.GetObjectById(unit.Id)).ToList();
        Assert.All(unitsB, unit => Assert.NotNull(unit));
        Assert.Equal(stateA, unitsB.Select(unit => SquadState(unit)).ToList());

        // Target traces are not compared: Weapon.Persist does not save CurrentTarget, and restored weapons keep
        // asset-default ranges. Both runs must consume each member's reaction on the same frame.
        var clearedA = StepUntilReactionsClear(gameA, unitsA, lockstepFrames);
        var clearedB = StepUntilReactionsClear(gameB, unitsB, lockstepFrames);

        Assert.Equal(membersA.Count, clearedA.Count);
        foreach (var member in membersA)
        {
            var due = contactFrame + member.Id.Index % AIUpdate.AttackMoveSearchIntervalFrames;
            Assert.True(clearedA[member.Id.Index] >= due, $"Member {member.Id.Index} cleared at {clearedA[member.Id.Index]}, before due {due}.");
            Assert.True(clearedA[member.Id.Index] < due + AIUpdate.AttackMoveSearchIntervalFrames);
        }

        Assert.Equal(clearedA, clearedB);
    }

    /// <summary>Steps every unit and returns the frame at which each non-spotter member's pending reaction cleared.</summary>
    private static Dictionary<uint, uint> StepUntilReactionsClear(Game game, List<GameObject> units, int frames)
    {
        var cleared = new Dictionary<uint, uint>();
        for (var step = 0; step < frames; step++)
        {
            var frame = CurrentFrame(game);
            foreach (var unit in units)
            {
                unit.AIUpdate!.Update();
            }

            foreach (var unit in units.Skip(1))
            {
                if (!cleared.ContainsKey(unit.Id.Index) && !GetField<bool>(unit.AIUpdate!, "_hasContactReaction"))
                {
                    cleared[unit.Id.Index] = frame;
                }
            }

            game.Update([]);
        }

        return cleared;
    }

    /// <summary>Squad state that a restore must reproduce: squad id, membership, spotter, and the pending reaction.</summary>
    private static string SquadState(GameObject unit)
    {
        var ai = unit.AIUpdate!;
        var squad = GetField<AttackMoveSquad>(ai, "_attackMoveSquad");
        var members = squad == null
            ? string.Empty
            : string.Join(",", GetField<List<AIUpdate>>(squad, "_members").Select(member => member.ParentGameObject.Id.Index));
        var spotter = squad?.Spotter?.ParentGameObject.Id.Index ?? 0u;
        return $"{unit.Id.Index} squad={squad?.Id ?? 0} members=[{members}] spotter={spotter} "
            + $"pending={GetField<bool>(ai, "_hasContactReaction")} due={GetField<uint>(ai, "_contactReactionFrame")} "
            + $"enemy={GetField<ObjectId>(ai, "_contactReactionEnemyId").Index}";
    }

    private static List<(uint Index, long SquadId)> FormationSignature()
    {
        using var game = StartGame();
        var units = new List<GameObject>();
        for (var i = 0; i < 23; i++)
        {
            units.Add(CreateUnit(game, new Vector3(300f + i % 5 * 18f, 600f + i / 5 * 15f, 0f), playerIndex: 0));
        }

        units.Add(CreateUnit(game, new Vector3(450f, 600f, 0f), playerIndex: 0));
        FormSquads(game, units);
        return units.Select(unit => (unit.Id.Index, SquadOf(unit)?.Id ?? 0L)).ToList();
    }

    private static void StepFrame(Game game, IEnumerable<GameObject> units)
    {
        foreach (var unit in units)
        {
            unit.AIUpdate!.Update();
        }

        game.Update([]);
    }

    /// <summary>
    /// Advances the game until the command frame leaves exactly <see cref="ScanLeadFrames"/> frames before the spotter's
    /// next full-range frame. Full-range frames are <c>frame % 60 == ObjectId % 60</c>.
    /// </summary>
    private static void AlignCommandForSpotterFullScan(Game game, GameObject spotter)
    {
        var interval = AIUpdate.AttackMoveFarIntervalFrames;
        var target = (spotter.Id.Index % interval + interval - ScanLeadFrames % interval) % interval;
        for (var step = 0; step < interval && CurrentFrame(game) % interval != target; step++)
        {
            game.Update([]);
        }

        Assert.Equal(target, CurrentFrame(game) % interval);
    }

    /// <summary>Routes each unit along the attack-move path and forms squads from the order. Matches OrderProcessor.</summary>
    private static void FormSquads(Game game, IEnumerable<GameObject> units)
    {
        var list = units.ToList();
        foreach (var unit in list)
        {
            unit.AIUpdate!.SetTargetPoint(unit.Translation + new Vector3(0f, -150f, 0f));
        }

        game.GameLogic.AttackMoveSquadRegistry.ConfigureAttackMoveSquads(list, CurrentFrame(game));
    }

    private static void StartAttackMove(AIUpdate ai)
    {
        ai.SetTargetPoint(ai.ParentGameObject.Translation + new Vector3(0f, 400f, 0f));
        ai.ConfigureAttackMove(true);
    }

    private static AttackMoveSquad? SquadOf(GameObject unit) => GetField<AttackMoveSquad>(unit.AIUpdate!, "_attackMoveSquad");

    private static uint CurrentFrame(Game game) => game.GameEngine.GameLogic.CurrentFrame.Value;

    private static GameObject CreateUnit(Game game, Vector3 position, int playerIndex, string unitName = UnitName)
    {
        var scene = game.Scene3D;
        var definition = game.AssetStore.ObjectDefinitions.GetByName(unitName);
        // Mirrors DistanceBandedAttackMoveTests: the quadtree query is bounded by the definition's vision range.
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

    private static void SetField<T>(object instance, string name, T value)
    {
        var field = FindField(instance.GetType(), name);
        Assert.NotNull(field);
        field.SetValue(instance, value);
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
