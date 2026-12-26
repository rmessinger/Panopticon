using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Client;
using Panopticon.DataStructures;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Xunit;
using SageGame = Panopticon.SageGame;

namespace Panopticon.Tests.Logic.Object;

// Shares the SerialGameTests collection with the other Game-creating tests, since only one Game may exist at a time.
[Collection("SerialGameTests")]
public class HordeUpdateEffectsTests
{
    private const string RedGuardName = "ChinaInfantryRedGuard";

    [GameFact(SageGame.CncGenerals)]
    public void IndexPass_MatchesQuadtreeNeighbourSet()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        Assert.IsType<HordeNeighbourQuadtree>(game.Scene3D.Quadtree);
        RunFrames(game, Period(data) + 1);

        foreach (var unit in units)
        {
            var expected = Oracle(game, unit, data.Radius, data);
            var actual = GetField<List<HordeUpdate>>(unit.FindBehavior<HordeUpdate>(), "_nearbyInConstraints");
            Assert.Equal(actual.Count, actual.Distinct().Count());
            Assert.True(expected.SetEquals(actual), $"Unit {unit.Id.Index}: expected {expected.Count}, actual {actual.Count}");
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void MovingApart_LeavesHorde_MovingTogether_Joins()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        var horde = HordeOf(units);
        RunFrames(game, Period(data) + 1);
        Assert.All(horde, module => Assert.True(IsInHorde(module)));

        var stray = units[^1];
        MoveTo(stray, new Vector3(20000, 20000, 0));
        RunFrames(game, Period(data) * 2 + 1);
        Assert.All(horde, module => Assert.False(IsInHorde(module)));
        Assert.All(units, unit => Assert.False(HasWeaponBonus(unit, data.Action)));

        MoveTo(stray, new Vector3(600 + (data.Count - 1) * 5f, 600, 0));
        RunFrames(game, Period(data) * 2 + 1);
        Assert.All(horde, module => Assert.True(IsInHorde(module)));
        Assert.All(units, unit => Assert.True(HasWeaponBonus(unit, data.Action)));
    }

    [GameFact(SageGame.CncGenerals)]
    public void BelowCountInsideRadius_ButWithinRubOffRadius_OfHorde_StaysInHorde_ThenLeaves()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        var mover = units[^1];
        RunFrames(game, Period(data) + 1);
        Assert.All(HordeOf(units), module => Assert.True(IsInHorde(module)));

        // Positions are checked against the oracle before the event, so a wrong guess fails here rather than in the result.
        MoveTo(mover, new Vector3(655, 600, 0));
        var radius = Oracle(game, mover, data.Radius, data);
        var rubOff = Oracle(game, mover, data.RubOffRadius, data);
        Assert.True(radius.Count < data.Count - 1, $"Radius neighbours {radius.Count} must be below {data.Count - 1}");
        Assert.True(rubOff.Count(IsInHorde) >= data.Count - 1, $"In-horde rub-off neighbours {rubOff.Count(IsInHorde)} must reach {data.Count - 1}");

        RunFrames(game, Period(data) + 1);
        Assert.True(IsInHorde(mover.FindBehavior<HordeUpdate>()), "Unit inside rub-off range left the horde");
        Assert.True(HasWeaponBonus(mover, data.Action));

        MoveTo(mover, new Vector3(690, 600, 0));
        radius = Oracle(game, mover, data.Radius, data);
        rubOff = Oracle(game, mover, data.RubOffRadius, data);
        Assert.True(radius.Count < data.Count - 1, $"Radius neighbours {radius.Count} must be below {data.Count - 1}");
        Assert.True(rubOff.Count(IsInHorde) < data.Count - 1, $"In-horde rub-off neighbours {rubOff.Count(IsInHorde)} must be below {data.Count - 1}");

        RunFrames(game, Period(data) + 1);
        Assert.False(IsInHorde(mover.FindBehavior<HordeUpdate>()));
        Assert.False(HasWeaponBonus(mover, data.Action));
        Assert.Equal(ObjectDecalType.None, Decal(mover));
    }

    [GameFact(SageGame.CncGenerals)]
    public void SettledPasses_MakeNoFurtherDecalCalls()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        var clients = units.ToDictionary(unit => unit, Attach);
        try
        {
            RunFrames(game, Period(data) + 1);
            Assert.All(clients.Values, client => Assert.True(client.DecalCalls > 0, "No decal call on the first pass"));
            Assert.All(HordeOf(units), module => Assert.True(IsInHorde(module)));
            var callsAfterFirstPass = clients.ToDictionary(pair => pair.Key, pair => pair.Value.DecalCalls);

            RunFrames(game, Period(data) * 3 + 1);

            foreach (var unit in units)
            {
                Assert.Equal(callsAfterFirstPass[unit], clients[unit].DecalCalls);
                Assert.True(HasWeaponBonus(unit, data.Action));
            }
        }
        finally
        {
            DetachClients(units);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void NationalismGained_InHorde_NextPassUsesNationalismDecal()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        RunFrames(game, Period(data) + 1);
        Assert.All(units, unit => Assert.Equal(ObjectDecalType.HordeInfantry, Decal(unit)));

        var nationalism = game.AssetStore.Upgrades.GetByName("Upgrade_Nationalism");
        Assert.NotNull(nationalism);
        game.Scene3D.Players[0].AddUpgrade(nationalism, UpgradeStatus.Completed);
        RunFrames(game, Period(data) + 1);

        Assert.All(units, unit => Assert.Equal(ObjectDecalType.NationalismInfantry, Decal(unit)));
        Assert.All(HordeOf(units), module => Assert.True(IsInHorde(module)));
    }

    [GameFact(SageGame.CncGenerals)]
    public void ChemSuitDecal_OnHordeUnit_IsOverwrittenByNextPass()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        RunFrames(game, Period(data) + 1);

        var unit = units[0];
        unit.Client.SetTerrainDecal(ObjectDecalType.ChemSuit);
        Assert.Equal(ObjectDecalType.ChemSuit, Decal(unit));

        RunFrames(game, Period(data) + 1);
        Assert.Equal(ObjectDecalType.HordeInfantry, Decal(unit));
        Assert.True(IsInHorde(unit.FindBehavior<HordeUpdate>()));

        // ArmorUpgrade.OnUpgrade is internal and only reaches its ChemSuit call through a trigger the INI data defines.
        // This test drives the client writer that the upgrade calls, not the upgrade itself.
    }

    [GameFact(SageGame.CncGenerals)]
    public void BonusRemovedAndDecalCleared_AreRestoredByNextPass()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        RunFrames(game, Period(data) + 1);

        var unit = units[0];
        Assert.True(HasWeaponBonus(unit, data.Action));
        unit.RemoveWeaponBonusType(data.Action);
        unit.Client.SetTerrainDecal(ObjectDecalType.None);
        Assert.False(HasWeaponBonus(unit, data.Action));
        Assert.Equal(ObjectDecalType.None, Decal(unit));

        RunFrames(game, Period(data) + 1);
        Assert.True(HasWeaponBonus(unit, data.Action));
        Assert.Equal(ObjectDecalType.HordeInfantry, Decal(unit));
    }

    [GameFact(SageGame.CncGenerals)]
    public void OwnerChanged_InHorde_NextPassFollowsNewOwnersNationalism()
    {
        using var game = StartGame();
        var players = game.Scene3D.Players;
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count - 1, spacing: 5f);
        var unit = CreateRedGuard(game, players[0], new Vector3(600 + (data.Count - 1) * 5f, 600, 0));
        players[0].AddAlly(players[1]);
        RunFrames(game, Period(data) + 1);
        Assert.All(HordeOf(units), module => Assert.True(IsInHorde(module)));

        var nationalism = game.AssetStore.Upgrades.GetByName("Upgrade_Nationalism");
        Assert.NotNull(nationalism);
        players[1].AddUpgrade(nationalism, UpgradeStatus.Completed);
        unit.Owner = players[1];
        Assert.Equal(data.Count - 1, Oracle(game, unit, data.Radius, data).Count);

        RunFrames(game, Period(data) + 1);
        Assert.True(IsInHorde(unit.FindBehavior<HordeUpdate>()));
        Assert.Equal(ObjectDecalType.NationalismInfantry, Decal(unit));
    }

    [GameFact(SageGame.CncGenerals)]
    public void DestroyedNeighbour_RemainingUnitsLeaveHordeAtNextPass()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        RunFrames(game, Period(data) + 1);
        Assert.All(HordeOf(units), module => Assert.True(IsInHorde(module)));

        units[^1].Destroy();
        game.GameLogic.DeleteDestroyed();
        var remaining = units.Take(units.Count - 1).ToList();
        Assert.Equal(data.Count - 2, Oracle(game, remaining[0], data.Radius, data).Count);
        Assert.Equal(data.Count - 1, ((HordeNeighbourQuadtree)game.Scene3D.Quadtree).Index.Count);

        RunFrames(game, Period(data) + 1);
        foreach (var unit in remaining)
        {
            Assert.False(IsInHorde(unit.FindBehavior<HordeUpdate>()));
            Assert.False(HasWeaponBonus(unit, data.Action));
            Assert.Equal(ObjectDecalType.None, Decal(unit));
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void SaveLoad_InHordeUnitsReloadInHorde_AndNextPassRestoresEffects()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        RunFrames(game, Period(data) + 1);
        Assert.All(HordeOf(units), module => Assert.True(IsInHorde(module), "pre-save"));
        var ids = units.Select(unit => unit.Id).ToList();
        var bytes = Save(game);

        Load(game, bytes);

        var reloaded = ids.Select(id => game.GameLogic.GetObjectById(id)).ToList();
        foreach (var unit in reloaded)
        {
            unit.UpdateColliders();
        }

        Assert.All(HordeOf(reloaded), module => Assert.True(IsInHorde(module), "post-load"));

        var target = reloaded[0];
        target.RemoveWeaponBonusType(data.Action);
        target.Client.SetTerrainDecal(ObjectDecalType.None);
        RunFrames(game, Period(data) + 1);

        Assert.True(HasWeaponBonus(target, data.Action));
        Assert.Equal(ObjectDecalType.HordeInfantry, Decal(target));
    }

    [GameFact(SageGame.CncGenerals)]
    public void UnitWithoutClient_AtFirstPass_GetsDecalOnFirstPassAfterClientAttached()
    {
        using var game = StartGame();
        var data = HordeData(game);
        var units = CreateRedGuards(game, data.Count, spacing: 5f);
        var target = units[0];
        target.Client = null;
        try
        {
            RunFrames(game, Period(data) + 1);
            Assert.True(IsInHorde(target.FindBehavior<HordeUpdate>()));

            var recording = Attach(target);
            RunFrames(game, Period(data) + 1);
            Assert.Equal(ObjectDecalType.HordeInfantry, recording.Decal);
        }
        finally
        {
            DetachClients(units);
        }
    }

    private sealed class RecordingClient : IGameObjectClient
    {
        public ObjectDecalType Decal { get; private set; } = ObjectDecalType.None;

        public int DecalCalls { get; private set; }

        public uint ClientObjectId { get; set; }

        public bool ShadowsEnabled { get; set; }

        public void LogicTick(in TimeInterval gameTime) { }

        public void Destroy() { }

        public void TriggerSelection() { }

        public void SetAnimationDuration(LogicFrameSpan frames) { }

        public void SetSupplyBoxesRemaining(float boxPercentage) { }

        public void SetTerrainDecal(ObjectDecalType decalType)
        {
            Decal = decalType;
            DecalCalls++;
        }

        public void ShowSubObject(string subObject) { }

        public void HideSubObject(string subObject) { }

        public void StopSway() { }

        public void SetDebrisModel(string modelName) { }

        public bool TryGetBoneTransform(string boneName, out Transform boneTransform)
        {
            boneTransform = null!;
            return false;
        }

        public bool TryGetBonePose(string boneName, out Matrix4x4 pose)
        {
            pose = Matrix4x4.Identity;
            return false;
        }

        public Matrix4x4? GetWeaponLaunchBoneTransform(WeaponSlot slot, int weaponIndex) => null;

        public Matrix4x4? GetWeaponFireFXBoneTransform(WeaponSlot slot, int weaponIndex) => null;

        public bool TryGetModelSpaceBounds(out AxisAlignedBoundingBox bounds)
        {
            bounds = default;
            return false;
        }

        public bool TryGetModelSpacePartBounds(out IReadOnlyList<AxisAlignedBoundingBox> partBounds)
        {
            partBounds = [];
            return false;
        }

        public void DrawInspector() { }
    }

    private static RecordingClient Attach(GameObject unit)
    {
        var client = new RecordingClient();
        unit.Client = client;
        return client;
    }

    // GameClient.DestroyClientObject only accepts Drawable, so recording clients are detached before the game disposes.
    private static void DetachClients(IEnumerable<GameObject> units)
    {
        foreach (var unit in units)
        {
            if (unit.Client is RecordingClient)
            {
                unit.Client = null;
            }
        }
    }

    // Reads the decal of the real Drawable, whose SetTerrainDecal runs the invalidation hook.
    private static ObjectDecalType Decal(GameObject unit)
    {
        var drawable = Assert.IsType<Drawable>(unit.Client);
        return GetField<ObjectDecalType>(drawable, "_terrainDecalType");
    }

    private static bool HasWeaponBonus(GameObject unit, WeaponBonusType bonus) =>
        GetField<BitArray<WeaponBonusType>>(unit, "_weaponBonusTypes").Get(bonus);

    private static bool IsInHorde(HordeUpdate horde) => GetField<bool>(horde, "_isInHorde");

    private static IEnumerable<HordeUpdate> HordeOf(IEnumerable<GameObject> units) =>
        units.Select(unit => unit.FindBehavior<HordeUpdate>()).ToList();

    private static int Period(HordeUpdateModuleData data) => (int)data.UpdateRate.Value;

    // Written from HordeUpdate.MatchesAlliance and MatchesType rather than from the index helpers under test.
    private static HashSet<HordeUpdate> Oracle(Game game, GameObject searcher, float radius, HordeUpdateModuleData data)
    {
        var candidates = new List<GameObject>();
        game.Scene3D.Quadtree.FindNearbyInto(searcher, searcher.Transform, radius, null, candidates);
        var set = new HashSet<HordeUpdate>();
        foreach (var candidate in candidates)
        {
            var alliance = !data.AlliesOnly || candidate.Owner == searcher.Owner || candidate.Owner.Allies.Contains(searcher.Owner);
            var type = data.ExactMatch
                ? candidate.Definition == searcher.Definition
                : candidate.FindBehavior<HordeUpdate>() != null && candidate.Definition.KindOf.Intersects(data.KindOf);
            if (alliance && type)
            {
                set.Add(candidate.FindBehavior<HordeUpdate>());
            }
        }

        return set;
    }

    private static void MoveTo(GameObject unit, Vector3 position)
    {
        unit.UpdateTransform(position, null);
        unit.UpdateColliders();
    }

    private static void RunFrames(Game game, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            game.GameLogic.Update();
        }
    }

    private static GameObject CreateRedGuard(Game game, Player owner, Vector3 position)
    {
        var definition = game.AssetStore.ObjectDefinitions.GetByName(RedGuardName);
        var unit = game.Scene3D.GameObjects.CreateObject(definition, owner);
        MoveTo(unit, position);
        return unit;
    }

    private static List<GameObject> CreateRedGuards(Game game, int count, float spacing = 1000f)
    {
        var units = new List<GameObject>();
        for (var i = 0; i < count; i++)
        {
            units.Add(CreateRedGuard(game, game.Scene3D.Players[0], new Vector3(600 + i * spacing, 600, 0)));
        }

        return units;
    }

    private static HordeUpdateModuleData HordeData(Game game) =>
        game.AssetStore.ObjectDefinitions.GetByName(RedGuardName).Behaviors.Values.Select(m => m.Data).OfType<HordeUpdateModuleData>().Single();

    private static T GetField<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return (T)field.GetValue(instance);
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
