using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Terrain;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Logic.Object.Weapon;

// Crater path: CraterNugget lowers the terrain only from the weapon effect path, only when the
// flag is on, and only at explosive, above-ground, non-bridge, non-water impacts.
// The stock Tomahawk resolves no crater under the default rule (primary radius 3.048 m gives a
// 1.524 m crater radius, below the 3.048 m minimum), so the impact tests set an explicit
// CraterRadius override on the launcher template.

[Collection("SerialGameTests")]
public class TerrainCraterImpactTests : IDisposable
{
    private const float Scale = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    // Upper bound for one elevation step on 8-bit maps; 16-bit maps are finer.
    private const float ElevationStepTolerance = 0.1905f;

    private static readonly Vector2 TargetXy = new(900f * Scale, 600f * Scale);

    private Game? _game;

    private Game CreateGame(bool terrainDeformation)
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);

        Platform.Start();
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true, TerrainDeformation = terrainDeformation }, null);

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

    private GameObject Spawn(string definition, Vector3 position, Player owner)
    {
        var def = _game!.AssetStore.ObjectDefinitions.GetByName(definition)
            ?? throw new InvalidOperationException($"{definition} not found");
        var obj = _game.Scene3D.GameObjects.CreateObject(def, owner);
        obj.UpdateTransform(position, null);
        return obj;
    }

    private static Vector3 GroundAt(Game game, Vector2 xy) => new(xy.X, xy.Y, game.TerrainLogic.GetGroundHeight(xy.X, xy.Y));

    private static void SetCraterOverride(WeaponTemplate template, float radius)
    {
        template.CraterRadius = radius;
        template.EnsureCraterNugget();
    }

    private static int CountNuggets<T>(WeaponTemplate template) => template.Nuggets.OfType<T>().Count();

    // Advances until a projectile from the launcher has been seen and is gone. Returns the frame, or -1.
    private static int RunUntilImpact(Game game, GameObject launcher, int budget)
    {
        var sawProjectile = false;
        for (var frame = 0; frame < budget; frame++)
        {
            game.Update([]);
            var inFlight = game.Scene3D.GameObjects.Objects.Any(o => o.IsProjectile && o.CreatedByObjectID == launcher.Id);
            sawProjectile |= inFlight;
            if (sawProjectile && !inFlight)
            {
                return frame;
            }
        }

        return -1;
    }

    private static float[] SampleHeights(Game game, Vector2 centre)
    {
        var samples = new List<float>();
        for (var dy = -3; dy <= 3; dy++)
        {
            for (var dx = -3; dx <= 3; dx++)
            {
                samples.Add(game.TerrainLogic.GetGroundHeight(centre.X + dx, centre.Y + dy));
            }
        }

        return samples.ToArray();
    }

    [GameFact(SageGame.CncGenerals)]
    public void TomahawkGroundImpact_LowersTerrainByResolvedDepthAndFiresHeightsChangedOnce()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        var template = launcher.CurrentWeapon!.Template;
        Assert.Equal(2, CountNuggets<DamageNugget>(template));
        SetCraterOverride(template, 4f);
        Assert.Equal(1, CountNuggets<CraterNugget>(template));
        var depth = TerrainDeformationSettings.Default.Resolve(template)!.Value.Depth;

        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var heightsChanged = 0;
        game.TerrainLogic.HeightsChanged += _ => heightsChanged++;
        var before = SampleHeights(game, TargetXy);

        launcher.CurrentWeapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        var impactFrame = RunUntilImpact(game, launcher, 600);
        for (var frame = 0; frame < 60; frame++)
        {
            game.Update([]);
        }

        Assert.True(impactFrame >= 0, "Tomahawk never detonated.");
        Assert.Equal(1, heightsChanged);

        var after = SampleHeights(game, TargetXy);
        var deepestDrop = Enumerable.Range(0, before.Length).Max(i => before[i] - after[i]);
        Assert.InRange(deepestDrop, depth - ElevationStepTolerance, depth + ElevationStepTolerance);
    }

    [GameFact(SageGame.CncGenerals)]
    public void TomahawkDefaults_ResolveNoCrater()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), game.Scene3D.Players[2]);

        Assert.Null(TerrainDeformationSettings.Default.Resolve(launcher.CurrentWeapon!.Template));
        Assert.Equal(0, CountNuggets<CraterNugget>(launcher.CurrentWeapon.Template));
    }

    [GameFact(SageGame.CncGenerals)]
    public void FlagOff_TomahawkImpactChangesNoHeight()
    {
        using var game = _game = CreateGame(terrainDeformation: false);
        var scene = game.Scene3D;
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        SetCraterOverride(launcher.CurrentWeapon!.Template, 4f);
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var heightsChanged = 0;
        game.TerrainLogic.HeightsChanged += _ => heightsChanged++;
        var before = SampleHeights(game, TargetXy);

        launcher.CurrentWeapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        var impactFrame = RunUntilImpact(game, launcher, 600);

        Assert.True(impactFrame >= 0, "Tomahawk never detonated.");
        Assert.Equal(0, heightsChanged);
        Assert.Equal(before, SampleHeights(game, TargetXy));
    }

    [GameFact(SageGame.CncGenerals)]
    public void NonExplosiveWeapon_ChangesNoHeight()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var infantry = Spawn("AmericaInfantryRanger", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        var weapon = infantry.CurrentWeapon!;
        Assert.Equal(0, CountNuggets<CraterNugget>(weapon.Template));
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var heightsChanged = 0;
        game.TerrainLogic.HeightsChanged += _ => heightsChanged++;
        var before = SampleHeights(game, TargetXy);

        weapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        var context = new WeaponEffectExecutionContext(weapon, game.GameEngine);
        foreach (var nugget in weapon.Template.Nuggets)
        {
            nugget.Execute(context);
        }

        Assert.Equal(0, heightsChanged);
        Assert.Equal(before, SampleHeights(game, TargetXy));
    }

    [GameFact(SageGame.CncGenerals)]
    public void AirBurst_ChangesNoHeight_GroundBurstDoes()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        var weapon = launcher.CurrentWeapon!;
        SetCraterOverride(weapon.Template, 4f);
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var heightsChanged = 0;
        game.TerrainLogic.HeightsChanged += _ => heightsChanged++;
        var crater = Assert.Single(weapon.Template.Nuggets.OfType<CraterNugget>());
        var context = new WeaponEffectExecutionContext(weapon, game.GameEngine);

        var airBurst = GroundAt(game, TargetXy) + new Vector3(0, 0, 50f);
        weapon.SetTarget(new WeaponTarget(airBurst));
        var before = SampleHeights(game, TargetXy);
        crater.Execute(context);
        Assert.Equal(0, heightsChanged);
        Assert.Equal(before, SampleHeights(game, TargetXy));

        weapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        crater.Execute(context);
        Assert.Equal(1, heightsChanged);
    }

    [GameFact(SageGame.CncGenerals)]
    public void ImpactOnBridgeDeck_ChangesNoHeight_OffDeckDoes()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        var weapon = launcher.CurrentWeapon!;
        SetCraterOverride(weapon.Template, 4f);
        var crater = Assert.Single(weapon.Template.Nuggets.OfType<CraterNugget>());
        var context = new WeaponEffectExecutionContext(weapon, game.GameEngine);
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var groundZ = game.TerrainLogic.GetGroundHeight(TargetXy.X, TargetXy.Y);
        var deck = new (Vector3 A, Vector3 B, Vector3 C)[]
        {
            (new Vector3(TargetXy.X - 50f, TargetXy.Y - 50f, groundZ), new Vector3(TargetXy.X + 50f, TargetXy.Y - 50f, groundZ), new Vector3(TargetXy.X + 50f, TargetXy.Y + 50f, groundZ)),
            (new Vector3(TargetXy.X - 50f, TargetXy.Y - 50f, groundZ), new Vector3(TargetXy.X + 50f, TargetXy.Y + 50f, groundZ), new Vector3(TargetXy.X - 50f, TargetXy.Y + 50f, groundZ)),
        };
        game.TerrainLogic.RegisterBridgeSurface(BridgeSurface.CreateFromTriangles(deck));

        var heightsChanged = 0;
        game.TerrainLogic.HeightsChanged += _ => heightsChanged++;
        var before = SampleHeights(game, TargetXy);

        weapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        crater.Execute(context);
        Assert.Equal(0, heightsChanged);
        Assert.Equal(before, SampleHeights(game, TargetXy));

        game.TerrainLogic.ClearBridgeSurfaces();
        crater.Execute(context);
        Assert.Equal(1, heightsChanged);
    }

    public void Dispose()
    {
        _game?.Dispose();
        Platform.Stop();
    }
}
