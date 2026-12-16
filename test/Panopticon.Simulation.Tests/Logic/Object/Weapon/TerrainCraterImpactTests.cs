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
using Panopticon.Terrain.Decals;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Logic.Object.Weapon;

// Crater path: CraterNugget lowers the terrain only from the weapon effect path, only when the
// flag is on, and only at explosive, above-ground, non-bridge, non-water impacts. The stock
// Tomahawk uses the default rule: largest damage ring 7.62 m gives a 3.81 m crater radius and
// 0.9525 m depth. The removed earth returns as a rim and ejecta out to 2.5 times the radius,
// kept off structures, bridge decks, and water by CraterDepositFilter.

[Collection("SerialGameTests")]
public class TerrainCraterImpactTests : IDisposable
{
    private const float Scale = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    // Upper bound for one elevation step on 8-bit maps; 16-bit maps are finer.
    private const float ElevationStepTolerance = 0.1905f;

    private static readonly Vector2 TargetXy = new(900f * Scale, 600f * Scale);

    private readonly ITestOutputHelper _output;

    private Game? _game;

    public TerrainCraterImpactTests(ITestOutputHelper output)
    {
        _output = output;
    }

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

    // 2.5 ejecta radii of the 15 m Scud crater = 37.5 m = 12.3 height-map cells.
    private const int ScudHalfExtent = 14;

    private static float[,] SampleLattice(Game game, (int X, int Y) centre, int halfExtent)
    {
        var heights = new float[2 * halfExtent + 1, 2 * halfExtent + 1];
        for (var dx = 0; dx < heights.GetLength(0); dx++)
        {
            for (var dy = 0; dy < heights.GetLength(1); dy++)
            {
                heights[dx, dy] = game.TerrainLogic.HeightMap.GetHeight(centre.X - halfExtent + dx, centre.Y - halfExtent + dy);
            }
        }

        return heights;
    }

    private static long SumDeltaCm(TerrainDeformationLayer layer)
    {
        long total = 0;
        foreach (var tile in layer.Tiles.Values)
        {
            foreach (var delta in tile.DeltaCm)
            {
                total += delta;
            }
        }

        return total;
    }

    private static (int X, int Y) LatticeCentre(Game game) =>
        game.TerrainLogic.HeightMap.GetTilePosition(new Vector3(TargetXy.X, TargetXy.Y, 0f))!.Value;

    [GameFact(SageGame.CncGenerals)]
    public void TomahawkGroundImpact_DigsTheResolvedDepthOnceWithEjectaBounds()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        var template = launcher.CurrentWeapon!.Template;
        Assert.Equal(2, CountNuggets<DamageNugget>(template));
        Assert.Equal(1, CountNuggets<CraterNugget>(template));
        var depth = TerrainDeformationSettings.Default.Resolve(template)!.Value.Depth;
        Assert.Equal(0.9525f, depth, 4);

        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var heightsChanged = 0;
        Rectangle? bounds = null;
        game.TerrainLogic.HeightsChanged += b => { heightsChanged++; bounds = b; };
        var before = SampleHeights(game, TargetXy);

        launcher.CurrentWeapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        var impactFrame = RunUntilImpact(game, launcher, 600);
        for (var frame = 0; frame < 60; frame++)
        {
            game.Update([]);
        }

        Assert.True(impactFrame >= 0, "Tomahawk never detonated.");
        Assert.Equal(1, heightsChanged);

        Assert.All(game.Scene3D.Terrain.Decals.Decals, decal => Assert.Equal(TerrainDecalTemplate.Scorch, decal.Template));

        var after = SampleHeights(game, TargetXy);
        var deepestDrop = Enumerable.Range(0, before.Length).Max(i => before[i] - after[i]);
        Assert.InRange(deepestDrop, depth - ElevationStepTolerance, depth + ElevationStepTolerance);

        // The bounds cover the ejecta ring out to 2.5 radii, so each axis spans at least twice that.
        Assert.NotNull(bounds);
        Assert.True(bounds.Value.Width * HeightMap.HorizontalScale >= 2f * 2.5f * 3.81f, $"Ejecta bounds width {bounds.Value.Width} cells is narrower than the 2.5-radius ring.");
        Assert.True(bounds.Value.Height * HeightMap.HorizontalScale >= 2f * 2.5f * 3.81f, $"Ejecta bounds height {bounds.Value.Height} cells is narrower than the 2.5-radius ring.");
    }

    [GameFact(SageGame.CncGenerals)]
    public void TomahawkDefaults_ResolveCraterFromLargestRing()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), game.Scene3D.Players[2]);
        var template = launcher.CurrentWeapon!.Template;

        Assert.Null(template.CraterRadius);
        Assert.Null(template.CraterDepth);
        var crater = TerrainDeformationSettings.Default.Resolve(template);
        Assert.NotNull(crater);
        Assert.Equal(3.81f, crater.Value.Radius, 3);
        Assert.Equal(0.9525f, crater.Value.Depth, 4);
        Assert.Equal(1, CountNuggets<CraterNugget>(template));
    }

    [GameFact(SageGame.CncGenerals)]
    public void FlagOff_TomahawkImpactChangesNoHeight()
    {
        using var game = _game = CreateGame(terrainDeformation: false);
        var scene = game.Scene3D;
        var launcher = Spawn("AmericaVehicleTomahawk", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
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

    [GameFact(SageGame.CncGenerals)]
    public void ScudCrater_RaisesTheRimAndLeavesANearbyUnitInPlace()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var launcher = Spawn("GLAVehicleScudLauncher", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        var resolved = TerrainDeformationSettings.Default.Resolve(launcher.CurrentWeapon!.Template);
        Assert.NotNull(resolved);
        Assert.Equal(15f, resolved.Value.Radius, 3);
        Assert.Equal(3f, resolved.Value.Depth, 4);

        // On the rim, just outside the 15 m bowl.
        var ranger = Spawn("AmericaInfantryRanger", new Vector3(TargetXy.X + 15f + HeightMap.HorizontalScale, TargetXy.Y, 0), scene.Players[0]);
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var unitBefore = ranger.Translation;
        var heightsChanged = 0;
        game.TerrainLogic.HeightsChanged += _ => heightsChanged++;
        var centre = LatticeCentre(game);
        var before = SampleLattice(game, centre, ScudHalfExtent);

        var weapon = launcher.CurrentWeapon!;
        var crater = Assert.Single(weapon.Template.Nuggets.OfType<CraterNugget>());
        var context = new WeaponEffectExecutionContext(weapon, game.GameEngine);
        weapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        crater.Execute(context);

        Assert.Equal(1, heightsChanged);

        var after = SampleLattice(game, centre, ScudHalfExtent);
        var rimVertices = 0;
        var maxRise = 0f;
        for (var dx = 0; dx <= 2 * ScudHalfExtent; dx++)
        {
            for (var dy = 0; dy <= 2 * ScudHalfExtent; dy++)
            {
                var world = game.TerrainLogic.HeightMap.GetPosition(centre.X - ScudHalfExtent + dx, centre.Y - ScudHalfExtent + dy);
                var groundXy = new Vector2(world.X, world.Y);
                var distance = Vector2.Distance(groundXy, TargetXy);
                if (distance is < 15f or >= 22.5f)
                {
                    continue;
                }

                var rise = after[dx, dy] - before[dx, dy];
                rimVertices += rise > ElevationStepTolerance ? 1 : 0;
                maxRise = MathF.Max(maxRise, rise);
            }
        }

        Assert.True(rimVertices > 0, $"No rim vertex rose by more than one elevation step; max rise {maxRise:0.###} m.");
        _output.WriteLine($"Rim (15 to 22.5 m): {rimVertices} vertices above one step, max rise {maxRise:0.####} m.");

        // Units are not re-snapped to the deformed surface.
        Assert.Equal(unitBefore, ranger.Translation);
        _output.WriteLine($"Unit position immediate delta: {(ranger.Translation - unitBefore).Length()}");
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        Assert.Equal(unitBefore, ranger.Translation);
        _output.WriteLine($"Unit position after 30 frames delta: {(ranger.Translation - unitBefore).Length()}");
    }

    [GameFact(SageGame.CncGenerals)]
    public void ScudCraterNextToAStructure_RaisesNoFootprintVertexAndConservesTheDeposit()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var launcher = Spawn("GLAVehicleScudLauncher", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        var plant = Spawn("AmericaPowerPlant", new Vector3(TargetXy.X, TargetXy.Y, 0), scene.Players[0]);
        plant.UpdateTransform(new Vector3(TargetXy.X + 15f + plant.Geometry.BoundingCircleRadius + 2f, TargetXy.Y, 0), null);
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        // The footprint must be visible to the ejecta query, or the filter would never see its colliders.
        Assert.Contains(plant, game.PartitionCellManager.QueryObjects(
            null,
            new Vector3(TargetXy.X, TargetXy.Y, 0f),
            2f * 2.5f * 15f,
            new PartitionQueries.KindOfQuery(ObjectKinds.Structure)));

        var heightsChanged = 0;
        Rectangle? bounds = null;
        game.TerrainLogic.HeightsChanged += b => { heightsChanged++; bounds = b; };
        var centre = LatticeCentre(game);
        var before = SampleLattice(game, centre, ScudHalfExtent);

        var weapon = launcher.CurrentWeapon!;
        var crater = Assert.Single(weapon.Template.Nuggets.OfType<CraterNugget>());
        var context = new WeaponEffectExecutionContext(weapon, game.GameEngine);
        weapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        crater.Execute(context);

        Assert.Equal(1, heightsChanged);
        Assert.NotNull(bounds);

        var minX = centre.X - ScudHalfExtent;
        var minY = centre.Y - ScudHalfExtent;
        var underCount = 0;
        var underInReach = 0;
        var raisedFree = 0;
        for (var x = bounds.Value.Left; x < bounds.Value.Right; x++)
        {
            for (var y = bounds.Value.Top; y < bounds.Value.Bottom; y++)
            {
                var world = game.TerrainLogic.HeightMap.GetPosition(x, y);
                var groundXy = new Vector2(world.X, world.Y);
                var delta = game.TerrainLogic.Deformation.GetDelta(x, y);
                if (plant.Colliders.Any(collider => collider.Contains(groundXy)))
                {
                    underCount++;
                    Assert.Equal(before[x - minX, y - minY], game.TerrainLogic.HeightMap.GetHeight(x, y));
                    Assert.Equal(0f, delta);
                    if (Vector2.Distance(groundXy, TargetXy) is >= 15f and <= 37.5f)
                    {
                        underInReach++;
                    }
                }
                else if (Vector2.Distance(groundXy, TargetXy) is >= 15f and <= 37.5f && delta > 0f)
                {
                    raisedFree++;
                }
            }
        }

        Assert.True(underCount > 0, "No lattice vertex fell inside the structure footprint.");
        Assert.True(underInReach > 0, "No footprint vertex inside the 15 to 37.5 m ejecta reach.");
        Assert.Equal(0L, SumDeltaCm(game.TerrainLogic.Deformation));
        Assert.True(raisedFree > 0, "No vertex outside the footprint received deposit in the ejecta reach.");
        _output.WriteLine($"Structure: underCount {underCount}, underInReach {underInReach}, raisedFree {raisedFree}, SumDeltaCm {SumDeltaCm(game.TerrainLogic.Deformation)}, bounds {bounds.Value.Width}x{bounds.Value.Height} cells, plant radius {plant.Geometry.BoundingCircleRadius:0.##} m.");
    }

    [GameFact(SageGame.CncGenerals)]
    public void ScudCraterUnderAGeneratedBridgeDeck_RaisesNoDeckVertex()
    {
        using var game = _game = CreateGame(terrainDeformation: true);
        var scene = game.Scene3D;
        var launcher = Spawn("GLAVehicleScudLauncher", new Vector3(600f * Scale, 600f * Scale, 0), scene.Players[2]);
        for (var frame = 0; frame < 30; frame++)
        {
            game.Update([]);
        }

        var groundZ = game.TerrainLogic.GetGroundHeight(TargetXy.X, TargetXy.Y);
        // The deck starts outside the 15 m bowl: the filter gates ejecta only, so the bowl itself would still dig under it.
        var deck = new (Vector3 A, Vector3 B, Vector3 C)[]
        {
            (new Vector3(TargetXy.X + 16f, TargetXy.Y - 40f, groundZ + 5f), new Vector3(TargetXy.X + 60f, TargetXy.Y - 40f, groundZ + 5f), new Vector3(TargetXy.X + 60f, TargetXy.Y + 40f, groundZ + 5f)),
            (new Vector3(TargetXy.X + 16f, TargetXy.Y - 40f, groundZ + 5f), new Vector3(TargetXy.X + 60f, TargetXy.Y + 40f, groundZ + 5f), new Vector3(TargetXy.X + 16f, TargetXy.Y + 40f, groundZ + 5f)),
        };
        game.TerrainLogic.RegisterBridgeSurface(BridgeSurface.CreateFromTriangles(deck));

        var heightsChanged = 0;
        Rectangle? bounds = null;
        game.TerrainLogic.HeightsChanged += b => { heightsChanged++; bounds = b; };
        var centre = LatticeCentre(game);
        var before = SampleLattice(game, centre, ScudHalfExtent);

        var weapon = launcher.CurrentWeapon!;
        var crater = Assert.Single(weapon.Template.Nuggets.OfType<CraterNugget>());
        var context = new WeaponEffectExecutionContext(weapon, game.GameEngine);
        weapon.SetTarget(new WeaponTarget(GroundAt(game, TargetXy)));
        crater.Execute(context);

        Assert.Equal(1, heightsChanged);
        Assert.NotNull(bounds);

        var minX = centre.X - ScudHalfExtent;
        var minY = centre.Y - ScudHalfExtent;
        var onDeckCount = 0;
        var onDeckInReach = 0;
        var raisedOffDeck = 0;
        for (var x = bounds.Value.Left; x < bounds.Value.Right; x++)
        {
            for (var y = bounds.Value.Top; y < bounds.Value.Bottom; y++)
            {
                var world = game.TerrainLogic.HeightMap.GetPosition(x, y);
                var groundXy = new Vector2(world.X, world.Y);
                var delta = game.TerrainLogic.Deformation.GetDelta(x, y);
                var distance = Vector2.Distance(groundXy, TargetXy);
                if (game.TerrainLogic.GetGeneratedBridgeSurfaceHeight(world.X, world.Y) is not null)
                {
                    onDeckCount++;
                    Assert.Equal(before[x - minX, y - minY], game.TerrainLogic.HeightMap.GetHeight(x, y));
                    Assert.Equal(0f, delta);
                    if (distance <= 37.5f)
                    {
                        onDeckInReach++;
                    }
                }
                else if (distance is >= 15f and <= 37.5f && delta > 0f)
                {
                    raisedOffDeck++;
                }
            }
        }

        Assert.True(onDeckCount > 0, "No lattice vertex lay under the deck.");
        Assert.True(onDeckInReach > 0, "No deck vertex inside the 37.5 m ejecta reach.");
        Assert.Equal(0L, SumDeltaCm(game.TerrainLogic.Deformation));
        Assert.True(raisedOffDeck > 0, "No off-deck vertex in the ejecta reach received deposit.");
        _output.WriteLine($"Deck: onDeckCount {onDeckCount}, onDeckInReach {onDeckInReach}, raisedOffDeck {raisedOffDeck}, SumDeltaCm {SumDeltaCm(game.TerrainLogic.Deformation)}.");

        game.TerrainLogic.ClearBridgeSurfaces();
    }

    public void Dispose()
    {
        _game?.Dispose();
        Platform.Stop();
    }
}
