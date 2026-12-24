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

// Contract: the shadow walk in Scene3D.BuildRenderList tests the frustum rule before the
// shadow-decal model lookup. An off-screen object with no pending condition-state change skips
// the lookup. An off-screen object with a pending change still takes it in the same frame, so the
// change applies as it did before. A decal is removed when its object leaves view, is hidden, or
// loses its model.

[Collection("SerialGameTests")]
public class Scene3DObjectCullingTests : IDisposable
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
    public void OffScreenObjects_DoNotResolveShadowDecalModels()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        Aim(game, Position(tree));

        var drawables = scene.GameObjects.Objects.Where(o => o.Client is Drawable).ToArray();
        var visible = drawables.Count(o => PassesFrustumRule(scene, o));

        Assert.True(visible < drawables.Length,
            $"Expected some drawables off-screen, but {visible} of {drawables.Length} pass the frustum rule");

        var expected = ExpectedLookups(scene);
        var before = scene.ShadowDecalModelLookupCount;
        RenderOne(game);
        var delta = scene.ShadowDecalModelLookupCount - before;

        Assert.True(delta < drawables.Length,
            $"Shadow-decal model lookups per frame were {delta}; expected fewer than the {drawables.Length} drawables");
        Assert.True(delta == expected,
            $"Shadow-decal model lookups per frame were {delta}; expected {expected} (in-frustum drawables plus off-screen drawables with pending condition-state changes)");
    }

    [GameFact(SageGame.CncGenerals)]
    public void TreeDecal_RemovedWhenObjectLeavesView()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        Aim(game, Position(tree));
        Assert.True(HasDecal(scene, drawable.ID), "Tree has no shadow decal while on screen");

        AimAway(game, tree);
        RenderOne(game);
        Assert.False(HasDecal(scene, drawable.ID), "Tree shadow decal survived while the tree was off-screen");
    }

    [GameFact(SageGame.CncGenerals)]
    public void TreeDecal_RemovedWhileObjectsHidden()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        Aim(game, Position(tree));
        Assert.True(HasDecal(scene, drawable.ID), "Tree has no shadow decal while on screen");

        scene.ShowObjects = false;
        RenderOne(game);
        Assert.Equal(0, scene.Terrain.ShadowDecals.Count);

        scene.ShowObjects = true;
        RenderOne(game);
        Assert.True(HasDecal(scene, drawable.ID), "Tree decal did not return after ShowObjects was re-enabled");
    }

    [GameFact(SageGame.CncGenerals)]
    public void TreeDecal_RemovedWhenHiddenOrWithoutModel()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        Aim(game, Position(tree));
        Assert.True(HasDecal(scene, drawable.ID), "Tree has no shadow decal while on screen");

        tree.Hidden = true;
        RenderOne(game);
        Assert.False(HasDecal(scene, drawable.ID), "Tree decal survived while the tree was hidden");
        tree.Hidden = false;
        RenderOne(game);
        Assert.True(HasDecal(scene, drawable.ID), "Tree decal did not return after unhiding");

        var names = ActiveModel(drawable).Model.SubObjects.Select(s => s.Name).ToArray();
        Assert.NotEmpty(names);
        foreach (var name in names)
        {
            drawable.HiddenSubObjects[name] = true;
        }

        RenderOne(game);
        Assert.False(HasDecal(scene, drawable.ID), "Tree decal survived while all of its mesh sub-objects were hidden");

        drawable.HiddenSubObjects.Clear();
        RenderOne(game);
        Assert.True(HasDecal(scene, drawable.ID), "Tree decal did not return after sub-object visibility was restored");
    }

    [GameFact(SageGame.CncGenerals)]
    public void NoCollideTree_IsNeverCulled()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        Aim(game, Position(tree));
        Assert.True(HasDecal(scene, drawable.ID), "Tree has no shadow decal while on screen");

        AimAway(game, tree);
        var noCollide = tree.Definition.KindOf.Get(ObjectKinds.NoCollide);
        try
        {
            tree.Definition.KindOf.Set(ObjectKinds.NoCollide, true);

            Assert.False(tree.RoughCollider.Intersects(scene.Camera.BoundingFrustum),
                "Test setup: tree is still inside the frustum");
            var expected = ExpectedLookups(scene);

            var before = scene.ShadowDecalModelLookupCount;
            RenderOne(game);
            var delta = scene.ShadowDecalModelLookupCount - before;

            Assert.True(HasDecal(scene, drawable.ID), "NoCollide tree lost its shadow decal while off-screen");
            Assert.True(delta == expected,
                $"Shadow-decal model lookups per frame were {delta}; expected {expected} (NoCollide objects count as in-frustum)");
        }
        finally
        {
            tree.Definition.KindOf.Set(ObjectKinds.NoCollide, noCollide);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void CullingOff_ResolvesEveryDrawable()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        var tree = FindTree(scene);
        Aim(game, Position(tree));

        var total = scene.GameObjects.Objects.Count(o => o.Client is Drawable);
        var previous = scene.FrustumCulling;
        try
        {
            scene.FrustumCulling = false;
            var before = scene.ShadowDecalModelLookupCount;
            RenderOne(game);
            var delta = scene.ShadowDecalModelLookupCount - before;

            Assert.True(delta == total,
                $"Shadow-decal model lookups per frame were {delta}; expected {total} (every drawable with culling off)");
        }
        finally
        {
            scene.FrustumCulling = previous;
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void OffScreenObject_PendingConditionStateChange_AppliesInTheSameFrame()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        AimAway(game, tree);
        Assert.False(PassesFrustumRule(scene, tree), "Tree is on-screen; the off-screen case is not exercised");

        RenderOne(game);
        Assert.False(tree.ModelConditionFlags.BitsChanged,
            "Settled off-screen tree has pending condition-state changes before the test change");

        tree.ModelConditionFlags.Set(ModelConditionFlag.Night, true);
        Assert.True(tree.ModelConditionFlags.BitsChanged, "Setting Night did not mark condition flags as changed");

        RenderOne(game);
        Assert.False(tree.ModelConditionFlags.BitsChanged,
            "Off-screen tree kept its pending condition-state change after a frame; the draw-module refresh did not run in that frame");
        Assert.False(HasDecal(scene, drawable.ID), "Off-screen tree registered a shadow decal");
    }

    [GameFact(SageGame.CncGenerals)]
    public void NoCollideObject_OffFrustum_PendingConditionStateChange_AppliesInTheSameFrame()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        AimAway(game, tree);
        var noCollide = tree.Definition.KindOf.Get(ObjectKinds.NoCollide);
        try
        {
            tree.Definition.KindOf.Set(ObjectKinds.NoCollide, true);
            Assert.False(tree.RoughCollider.Intersects(scene.Camera.BoundingFrustum),
                "Tree collider intersects the frustum; the off-frustum case is not exercised");

            RenderOne(game);

            tree.ModelConditionFlags.Set(ModelConditionFlag.Night, true);
            Assert.True(tree.ModelConditionFlags.BitsChanged, "Setting Night did not mark condition flags as changed");

            RenderOne(game);
            Assert.False(tree.ModelConditionFlags.BitsChanged,
                "NoCollide off-frustum tree kept its pending condition-state change after a frame");
            Assert.True(HasDecal(scene, drawable.ID),
                "NoCollide off-frustum tree has no shadow decal; NoCollide objects should count as in-frustum");
        }
        finally
        {
            tree.Definition.KindOf.Set(ObjectKinds.NoCollide, noCollide);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void OffScreenObject_WithoutPendingChange_IsNotLookedUp()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        AimAway(game, tree);
        RenderOne(game);
        Assert.False(PassesFrustumRule(scene, tree), "Tree is on-screen; the off-screen case is not exercised");
        Assert.False(tree.ModelConditionFlags.BitsChanged,
            "Settled off-screen tree has pending condition-state changes");

        var expected = ExpectedLookups(scene);
        var before = scene.ShadowDecalModelLookupCount;
        RenderOne(game);
        var delta = scene.ShadowDecalModelLookupCount - before;

        Assert.True(delta == expected,
            $"Shadow-decal model lookups per frame were {delta}; expected {expected} (in-frustum drawables plus off-screen drawables with pending changes)");
        Assert.False(HasDecal(scene, drawable.ID), "Off-screen tree without a pending change registered a shadow decal");
    }

    [GameFact(SageGame.CncGenerals)]
    public void OffScreenHiddenOrSoldObject_KeepsPendingChange()
    {
        using var game = _game = CreateGame();
        var scene = (Scene3D)game.Scene3D;
        scene.FrustumCulling = true;
        var tree = FindTree(scene);
        var drawable = (Drawable)tree.Client;

        AimAway(game, tree);
        RenderOne(game);
        Assert.False(PassesFrustumRule(scene, tree), "Tree is on-screen; the off-screen case is not exercised");

        try
        {
            tree.Hidden = true;
            tree.ModelConditionFlags.Set(ModelConditionFlag.Night, true);
            RenderOne(game);
            Assert.True(tree.ModelConditionFlags.BitsChanged,
                "Hidden off-screen tree had its pending condition-state change applied");
            Assert.False(HasDecal(scene, drawable.ID), "Hidden off-screen tree registered a shadow decal");

            tree.Hidden = false;
            tree.ModelConditionFlags.Set(ModelConditionFlag.Sold, true);
            RenderOne(game);
            Assert.True(tree.ModelConditionFlags.BitsChanged,
                "Sold off-screen tree had its pending condition-state change applied");
            Assert.False(HasDecal(scene, drawable.ID), "Sold off-screen tree registered a shadow decal");
        }
        finally
        {
            tree.Hidden = false;
            tree.ModelConditionFlags.Set(ModelConditionFlag.Sold, false);
        }
    }

    private static Vector2 Position(GameObject gameObject) =>
        new(gameObject.Transform.Translation.X, gameObject.Transform.Translation.Y);

    private static bool PassesFrustumRule(Scene3D scene, GameObject gameObject) =>
        !scene.FrustumCulling
        || gameObject.Definition.KindOf.Get(ObjectKinds.NoCollide)
        || gameObject.RoughCollider.Intersects(scene.Camera.BoundingFrustum);

    // Lookups per frame: in-frustum drawables, plus off-screen drawables with a pending condition-state change.
    private static int ExpectedLookups(Scene3D scene) =>
        scene.GameObjects.Objects.Count(o => o.Client is Drawable && (PassesFrustumRule(scene, o) || o.ModelConditionFlags.BitsChanged));

    private static bool HasDecal(Scene3D scene, uint id) =>
        scene.Terrain.ShadowDecals.Entries.Any(decal => decal.Id == id);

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

    private static ModelInstance ActiveModel(Drawable drawable)
    {
        foreach (var module in drawable.DrawModules)
        {
            if (module is W3dModelDraw { ActiveModelInstanceOrNull: { } instance })
            {
                return instance;
            }
        }

        throw new InvalidOperationException("Tree has no active W3D model instance");
    }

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
