using System;
using System.Numerics;
using Panopticon.Terrain;

namespace Panopticon.Logic.Object;

/// <summary>
/// Lowers the terrain under an explosive impact and keeps the ejecta off structure footprints, bridge decks,
/// and water. Appended once to a template whose crater resolves (<see cref="WeaponTemplate.EnsureCraterNugget"/>).
/// Simulation state, so it never runs from an FX list.
/// </summary>
public sealed class CraterNugget : WeaponEffectNugget
{
    internal override void Execute(WeaponEffectExecutionContext context)
    {
        var game = context.GameEngine.Game;
        if (!game.Configuration.TerrainDeformation)
        {
            return;
        }

        var target = context.Weapon.CurrentTarget;
        if (target == null)
        {
            return;
        }

        if (TerrainDeformationSettings.Default.Resolve(context.Weapon.Template) is not { } crater)
        {
            return;
        }

        var centre = DamageNugget.GetBlastCentre(context.Weapon.ParentGameObject, target);
        if (!CanCraterAt(game.TerrainLogic, centre, crater.Radius))
        {
            return;
        }

        var stamp = new TerrainDeformationStamp(new Vector2(centre.X, centre.Y), crater.Radius, crater.Depth);
        game.TerrainLogic.ApplyDeformation(stamp, CraterDepositFilter.Create(game, stamp.Center, crater.Radius * TerrainExcavationRules.Default.EjectaOuterRadiusFactor));
    }

    private static bool CanCraterAt(TerrainLogic terrain, Vector3 centre, float radius)
    {
        var maxHeightAboveGround = 0.5f * radius;
        if (centre.Z - terrain.GetGroundHeight(centre.X, centre.Y) > maxHeightAboveGround)
        {
            return false;
        }

        if (terrain.GetGeneratedBridgeSurfaceHeight(centre.X, centre.Y, centre.Z) is { } deckZ
            && MathF.Abs(centre.Z - deckZ) <= maxHeightAboveGround)
        {
            return false;
        }

        return !terrain.IsUnderwater(centre.X, centre.Y);
    }
}
