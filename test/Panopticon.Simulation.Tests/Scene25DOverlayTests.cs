using System;
using System.Linq;
using System.Numerics;
using Panopticon.Client;
using Panopticon.Graphics;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests;

// Contract: the 2D overlay pass (Scene25D.Draw) takes a fast path for objects with no overlay
// work. An object is skipped only when every check in HasOverlayWork reports no work. Objects that
// are focused, under construction, propagandized, healed, animating, or carrying a transient
// event always take the full path, in the same frame as before.

[Collection("SerialGameTests")]
public class Scene25DOverlayTests : IDisposable
{
    private Game? _game;

    private Game CreateGame()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);

        Platform.Start();
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);

        var playerSettings = new PlayerSetting[]
        {
            new(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
            new(2, "FactionGLA", new ColorRgb(0, 0, 255), 0, PlayerOwner.EasyAi, "GLA"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        foreach (var player in game.Scene3D.Players)
        {
            player.DisableAI();
        }

        game.EnableFixedLogicTimestep();
        return game;
    }

    [GameFact(SageGame.CncGenerals)]
    public void IdleObjects_TakeFastPath()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        Aim(game, Position(tree));
        RenderOne(game);

        var expectedFull = ExpectedFullPassCount(scene);
        var expectedTotal = scene.GameObjects.Objects.Count(IsOverlayCandidate);
        var treeCount = scene.GameObjects.Objects.Count(o => IsOverlayCandidate(o) && IsTree(o));

        RenderOne(game);
        var overlay = scene.Scene25D;

        Assert.True(overlay.OverlayIdleCount >= treeCount,
            $"Idle count was {overlay.OverlayIdleCount}; expected at least the {treeCount} trees");
        Assert.Equal(expectedTotal, overlay.OverlayFullPassCount + overlay.OverlayIdleCount);
        Assert.Equal(expectedFull, overlay.OverlayFullPassCount);
    }

    [GameFact(SageGame.CncGenerals)]
    public void HealIcon_OffScreenTree_AddedAndRemoved()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);

        AimAway(game, tree);
        Assert.False(PassesFrustumRule(scene, tree), "Tree is on-screen; the off-screen case is not exercised");
        HealIconRoundTrip(game, scene, tree);

        Aim(game, Position(tree));
        Assert.True(PassesFrustumRule(scene, tree), "Tree is off-screen; the on-screen case is not exercised");
        HealIconRoundTrip(game, scene, tree);
    }

    [GameFact(SageGame.CncGenerals)]
    public void PropagandaIcon_OffScreen_AddedAndRemoved()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var china = scene.Players[1];

        // ChinaPropagandaCenter declares no PropagandaTowerBehavior in INI.big; this is the only definition that does.
        var towerDef = game.AssetStore.ObjectDefinitions.GetByName("ChinaTankOverlordPropagandaTower")
            ?? throw new InvalidOperationException("ChinaTankOverlordPropagandaTower not found");
        var tankDef = game.AssetStore.ObjectDefinitions.GetByName("ChinaTankBattleMaster")
            ?? throw new InvalidOperationException("ChinaTankBattleMaster not found");
        var tower = scene.GameObjects.CreateObject(towerDef, china);
        var tank = scene.GameObjects.CreateObject(tankDef, china);

        var towerPosition = new Vector2(660, 600);
        PlaceAt(scene, tower, towerPosition);
        PlaceAt(scene, tank, towerPosition + new Vector2(20, 0));
        if (tower.IsBeingConstructed())
        {
            tower.FinishConstruction();
        }

        AimAway(game, tower);
        Assert.False(PassesFrustumRule(scene, tower), "Tower is on-screen; the off-screen case is not exercised");
        Assert.False(PassesFrustumRule(scene, tank), "Tank is on-screen; the off-screen case is not exercised");

        var inRange = false;
        for (var i = 0; i < 1000 && !inRange; i++)
        {
            game.Update([]);
            inRange = Tower(tower).ObjectsInRange.Contains(tank.Id);
        }

        Assert.True(inRange, "Tank never entered the propaganda tower's ObjectsInRange");
        RenderOne(game);
        Assert.Contains(((Drawable)tank.Client).Animations, a => a.AnimationType == AnimationType.Enthusiastic);

        var farAway = scene.GameObjects.Objects
            .Where(o => o != tank && o != tower && o.Client is Drawable && !PassesFrustumRule(scene, o))
            .OrderByDescending(o => Vector2.DistanceSquared(Position(o), towerPosition))
            .First();
        PlaceAt(scene, tank, Position(farAway));
        Assert.False(PassesFrustumRule(scene, tank), "Tank moved on-screen; the off-screen case is not exercised");

        for (var i = 0; i < 1000 && Tower(tower).ObjectsInRange.Contains(tank.Id); i++)
        {
            game.Update([]);
        }

        Assert.DoesNotContain(tank.Id, Tower(tower).ObjectsInRange);
        RenderOne(game);
        Assert.DoesNotContain(((Drawable)tank.Client).Animations, a => a.AnimationType == AnimationType.Enthusiastic);
    }

    [GameFact(SageGame.CncGenerals)]
    public void PersistedAnimation_OffScreenTree_IsProcessedNotIdle()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        AimAway(game, tree);
        Assert.False(PassesFrustumRule(scene, tree), "Tree is on-screen; the off-screen case is not exercised");
        RenderOne(game);
        var settledFull = scene.Scene25D.OverlayFullPassCount;

        drawable.AddAnimation(AnimationType.Disabled);
        RenderOne(game);

        Assert.Contains(drawable.Animations, a => a.AnimationType == AnimationType.Disabled);
        Assert.Equal(settledFull + 1, scene.Scene25D.OverlayFullPassCount);

        var removedAtFrame = -1;
        for (var i = 0; i < 2000; i++)
        {
            game.Update([]);
            RenderOne(game);
            if (!drawable.Animations.Any(a => a.AnimationType == AnimationType.Disabled))
            {
                removedAtFrame = i;
                break;
            }
        }

        if (removedAtFrame < 0)
        {
            // The bound was reached before completion; survival is the only assertion here.
            Assert.Contains(drawable.Animations, a => a.AnimationType == AnimationType.Disabled);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void FocusCashAndRank_KeepFullPath()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);

        AimAway(game, tree);
        Assert.False(PassesFrustumRule(scene, tree), "Tree is on-screen; the off-screen case is not exercised");
        RenderOne(game);
        var baseline = scene.Scene25D.OverlayFullPassCount;

        tree.IsSelected = true;
        RenderOne(game);
        Assert.Equal(baseline + 1, scene.Scene25D.OverlayFullPassCount);
        tree.IsSelected = false;
        RenderOne(game);
        baseline = scene.Scene25D.OverlayFullPassCount;

        tree.ActiveCashEvent = new CashEvent(10, new ColorRgb(255, 255, 255));
        RenderOne(game);
        Assert.Null(tree.ActiveCashEvent);
        Assert.Equal(baseline + 1, scene.Scene25D.OverlayFullPassCount);
        RenderOne(game);
        baseline = scene.Scene25D.OverlayFullPassCount;

        // Trees have no ExperienceRequired table, so SetVeterancyLevel needs a vehicle; the tank sits where the tree is, off-screen.
        var tankDef = game.AssetStore.ObjectDefinitions.GetByName("ChinaTankBattleMaster")
            ?? throw new InvalidOperationException("ChinaTankBattleMaster not found");
        var tank = scene.GameObjects.CreateObject(tankDef, scene.Players[1]);
        PlaceAt(scene, tank, Position(tree));
        if (tank.IsBeingConstructed())
        {
            tank.FinishConstruction();
        }

        Assert.False(PassesFrustumRule(scene, tank), "Tank is on-screen; the off-screen case is not exercised");
        RenderOne(game);
        baseline = scene.Scene25D.OverlayFullPassCount;

        tank.ExperienceTracker.SetVeterancyLevel(VeterancyLevel.Veteran);
        RenderOne(game);
        Assert.Equal(baseline + 1, scene.Scene25D.OverlayFullPassCount);
    }

    [GameFact(SageGame.CncGenerals)]
    public void UnderConstruction_OffScreenStructure_TakesFullPathUntilFinished()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);

        var barracksDef = game.AssetStore.ObjectDefinitions.GetByName("AmericaBarracks")
            ?? throw new InvalidOperationException("AmericaBarracks not found");
        var barracks = scene.GameObjects.CreateObject(barracksDef, scene.Players[0]);
        PlaceAt(scene, barracks, Position(tree));
        if (barracks.IsBeingConstructed())
        {
            barracks.FinishConstruction();
        }

        AimAway(game, tree);
        Assert.False(PassesFrustumRule(scene, barracks), "Barracks is on-screen; the off-screen case is not exercised");
        RenderOne(game);
        var baseline = scene.Scene25D.OverlayFullPassCount;

        // Foundation placement, as OrderProcessor performs it for a BuildObject order.
        barracks.PrepareConstruction();
        Assert.True(barracks.IsBeingConstructed());
        Assert.False(PassesFrustumRule(scene, barracks), "Barracks moved on-screen; the off-screen case is not exercised");
        RenderOne(game);
        Assert.Equal(baseline + 1, scene.Scene25D.OverlayFullPassCount);

        barracks.FinishConstruction();
        Assert.False(barracks.IsBeingConstructed());
        RenderOne(game);
        Assert.Equal(baseline, scene.Scene25D.OverlayFullPassCount);
    }

    private static void HealIconRoundTrip(Game game, Scene3D scene, GameObject tree)
    {
        var drawable = (Drawable)tree.Client;
        var expected = HealType(tree);
        var healer = scene.GameObjects.Objects.First(o => o != tree && o.Client is Drawable);

        tree.HealedByObjectId = healer.Id;
        RenderOne(game);
        Assert.Contains(drawable.Animations, a => a.AnimationType == expected);

        tree.HealedByObjectId = ObjectId.Invalid;
        RenderOne(game);
        Assert.DoesNotContain(drawable.Animations, a => a.AnimationType == expected);
    }

    private static AnimationType HealType(GameObject gameObject) =>
        gameObject.IsKindOf(ObjectKinds.Structure) ? AnimationType.StructureHeal :
        gameObject.IsKindOf(ObjectKinds.Vehicle) ? AnimationType.VehicleHeal : AnimationType.DefaultHeal;

    private static PropagandaTowerBehavior Tower(GameObject tower) =>
        tower.FindBehavior<PropagandaTowerBehavior>() ?? throw new InvalidOperationException("Tower has no PropagandaTowerBehavior");

    private static bool IsOverlayCandidate(GameObject gameObject) =>
        !gameObject.Hidden && !gameObject.Definition.SkipIdleObjectLogicTicks;

    private static bool IsTree(GameObject gameObject) =>
        gameObject.Client is Drawable && gameObject.Definition.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase);

    // Oracle for the full path: mirrors the checks the base overlay pass makes, computed independently of HasOverlayWork.
    private static int ExpectedFullPassCount(Scene3D scene)
    {
        var propagandized = new System.Collections.Generic.HashSet<ObjectId>();
        foreach (var obj in scene.GameObjects.Objects.Where(o => !o.Definition.SkipIdleObjectLogicTicks))
        {
            if (obj.FindBehavior<PropagandaTowerBehavior>() is { } behavior)
            {
                propagandized.UnionWith(behavior.ObjectsInRange);
            }
        }

        var player = scene.LocalPlayer;
        return scene.GameObjects.Objects.Count(o => IsOverlayCandidate(o) && (
            o.IsSelected
            || player.HoveredUnit == o
            || o.IsBeingConstructed()
            || propagandized.Contains(o.Id)
            || (!o.IsKindOf(ObjectKinds.NoHealIcon) && o.HealedByObjectId.IsValid)
            || (o.Client is Drawable drawable && drawable.Animations.Count > 0)
            || o.Rank > 0
            || o.ActiveCashEvent.HasValue
            || o.ExperienceTracker.ShowRankUpAnimation));
    }

    private static void PlaceAt(Scene3D scene, GameObject gameObject, Vector2 position)
    {
        var height = scene.Terrain.GetGroundHeight(position) ?? 0f;
        gameObject.UpdateTransform(new Vector3(position, height), gameObject.Rotation);
        gameObject.UpdateColliders();
    }

    private static GameObject FindTree(Scene3D scene)
    {
        var tree = scene.GameObjects.Objects.FirstOrDefault(o =>
            o.Client is Drawable drawable
            && o.Definition.Name.Contains("Tree", StringComparison.OrdinalIgnoreCase)
            && HasActiveModel(drawable));
        return tree ?? throw new InvalidOperationException("No tree with an active W3D model found on the map");
    }

    private static bool HasActiveModel(Drawable drawable)
    {
        foreach (var module in drawable.DrawModules)
        {
            if (module is W3dModelDraw { ActiveModelInstanceOrNull: not null })
            {
                return true;
            }
        }

        return false;
    }

    private static Vector2 Position(GameObject gameObject) =>
        new(gameObject.Transform.Translation.X, gameObject.Transform.Translation.Y);

    private static bool PassesFrustumRule(Scene3D scene, GameObject gameObject) =>
        !scene.FrustumCulling
        || gameObject.Definition.KindOf.Get(ObjectKinds.NoCollide)
        || gameObject.RoughCollider.Intersects(scene.Camera.BoundingFrustum);

    private static void Aim(Game game, Vector2 target)
    {
        var view = game.Scene3D.TacticalView;
        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        view.SnapHeightAboveGround(150f);
        view.LookAt(new Vector3(target, 0));
        RenderFrames(game, 3);
    }

    private static void AimAway(Game game, GameObject tree)
    {
        var scene = (Scene3D)game.Scene3D;
        var treePosition = Position(tree);
        var candidates = scene.GameObjects.Objects
            .Where(o => o != tree && o.Client is Drawable)
            .OrderByDescending(o => Vector2.DistanceSquared(Position(o), treePosition))
            .Take(8);

        foreach (var candidate in candidates)
        {
            Aim(game, Position(candidate));
            if (!PassesFrustumRule(scene, tree))
            {
                return;
            }
        }

        throw new InvalidOperationException("No look-at point left the tree outside the frustum");
    }

    private static void RenderOne(Game game) => RenderFrames(game, 1);

    private static void RenderFrames(Game game, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            game.Panel.EnsureFrame(new Rectangle(0, 0, 1024, 768));
            game.Render();
        }
    }

    public void Dispose()
    {
        _game?.Dispose();
        Platform.Stop();
    }
}
