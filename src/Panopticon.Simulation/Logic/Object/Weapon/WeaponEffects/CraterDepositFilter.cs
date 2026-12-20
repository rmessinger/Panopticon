using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Terrain;

namespace Panopticon.Logic.Object;

/// <summary>
/// Keeps weapon crater ejecta off structure footprints, generated bridge decks, and water. Built once per stamp from the
/// structure colliders around the impact; a rejected vertex leaves the deposit normalisation, so its share goes to the rest.
/// </summary>
public sealed class CraterDepositFilter : ITerrainDepositFilter
{
    // The ejecta ring reaches 2.5 radii; the wider query also catches structures whose collider reaches the ring from farther out.
    private const float QueryRadiusFactor = 2f;

    private readonly TerrainLogic _terrain;
    private readonly List<Collider> _colliders;
    private readonly float _horizontalScale;
    private readonly int _borderWidth;

    private CraterDepositFilter(TerrainLogic terrain, List<Collider> colliders)
    {
        _terrain = terrain;
        _colliders = colliders;
        _horizontalScale = HeightMap.HorizontalScale;
        _borderWidth = terrain.HeightMap.BorderWidth;
    }

    public static CraterDepositFilter Create(IGame game, in Vector2 centre, float ejectaRadius)
    {
        var colliders = new List<Collider>();
        foreach (var structure in game.PartitionCellManager.QueryObjects(
            null,
            new Vector3(centre.X, centre.Y, 0f),
            ejectaRadius * QueryRadiusFactor,
            new PartitionQueries.KindOfQuery(ObjectKinds.Structure)))
        {
            colliders.AddRange(structure.Colliders);
        }

        return new CraterDepositFilter(game.TerrainLogic, colliders);
    }

    public bool CanDeposit(int x, int y)
    {
        var worldX = (x - _borderWidth) * _horizontalScale;
        var worldY = (y - _borderWidth) * _horizontalScale;
        var point = new Vector2(worldX, worldY);

        foreach (var collider in _colliders)
        {
            if (collider.Contains(point))
            {
                return false;
            }
        }

        if (_terrain.GetGeneratedBridgeSurfaceHeight(worldX, worldY) is not null)
        {
            return false;
        }

        return !_terrain.IsUnderwater(worldX, worldY);
    }
}
