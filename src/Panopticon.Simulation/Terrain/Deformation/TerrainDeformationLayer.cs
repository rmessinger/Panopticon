using System;
using System.Collections.Generic;
using Panopticon.Mathematics;

namespace Panopticon.Terrain;

/// <summary>
/// Sparse lower-envelope crater deltas over the height lattice. Each vertex keeps the deepest stamp delta,
/// and composed heights are written through <see cref="ITerrainHeightTarget"/> as base + delta.
/// </summary>
public sealed class TerrainDeformationLayer
{
    private const int MinDeltaCm = -32767;

    private readonly ITerrainHeightTarget _target;

    private readonly int _latticeWidth;

    private readonly int _latticeHeight;

    private readonly float _horizontalScale;

    private readonly int _borderWidth;

    private readonly Dictionary<TerrainDeltaTileKey, TerrainDeltaTile> _tiles = new();

    public TerrainDeformationLayer(
        ITerrainHeightTarget target,
        int latticeWidth,
        int latticeHeight,
        float horizontalScale,
        int borderWidth)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(latticeWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(latticeHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(horizontalScale);
        ArgumentOutOfRangeException.ThrowIfNegative(borderWidth);

        _target = target;
        _latticeWidth = latticeWidth;
        _latticeHeight = latticeHeight;
        _horizontalScale = horizontalScale;
        _borderWidth = borderWidth;
    }

    public IReadOnlyDictionary<TerrainDeltaTileKey, TerrainDeltaTile> Tiles => _tiles;

    /// <summary>Increments once per <see cref="Apply"/> that changes at least one stored delta.</summary>
    public int Version { get; private set; }

    public TerrainDeformationResult Apply(in TerrainDeformationStamp stamp)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stamp.Radius);
        ArgumentOutOfRangeException.ThrowIfNegative(stamp.Depth);

        var (minX, maxX) = ClipAxis(stamp.Center.X, stamp.Radius, _latticeWidth);
        var (minY, maxY) = ClipAxis(stamp.Center.Y, stamp.Radius, _latticeHeight);

        var changed = 0;
        var changedMinX = int.MaxValue;
        var changedMinY = int.MaxValue;
        var changedMaxX = int.MinValue;
        var changedMaxY = int.MinValue;

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var dx = ((x - _borderWidth) * _horizontalScale) - stamp.Center.X;
                var dy = ((y - _borderWidth) * _horizontalScale) - stamp.Center.Y;
                var distance = MathF.Sqrt((dx * dx) + (dy * dy));

                if (distance >= stamp.Radius)
                {
                    continue;
                }

                var normalised = distance / stamp.Radius;
                var stampDeltaCm = ToDeltaCm(-stamp.Depth * (1f - (normalised * normalised)));

                var tile = GetOrAllocateTile(x, y);
                var index = LocalIndex(x, y);

                if (stampDeltaCm >= tile.DeltaCm[index])
                {
                    continue;
                }

                tile.DeltaCm[index] = stampDeltaCm;
                _target.SetHeight(x, y, tile.BaseHeights[index] + (stampDeltaCm / 100f));

                changed++;
                changedMinX = Math.Min(changedMinX, x);
                changedMinY = Math.Min(changedMinY, y);
                changedMaxX = Math.Max(changedMaxX, x);
                changedMaxY = Math.Max(changedMaxY, y);
            }
        }

        if (changed == 0)
        {
            return new TerrainDeformationResult(default, 0);
        }

        Version++;
        var bounds = new Rectangle(
            changedMinX,
            changedMinY,
            changedMaxX - changedMinX + 1,
            changedMaxY - changedMinY + 1);
        return new TerrainDeformationResult(bounds, changed);
    }

    public float GetDelta(int x, int y)
    {
        ValidateLatticeIndex(x, y);

        return _tiles.TryGetValue(TileKey(x, y), out var tile)
            ? tile.DeltaCm[LocalIndex(x, y)] / 100f
            : 0f;
    }

    public float GetBaseHeight(int x, int y)
    {
        ValidateLatticeIndex(x, y);

        return _tiles.TryGetValue(TileKey(x, y), out var tile)
            ? tile.BaseHeights[LocalIndex(x, y)]
            : _target.GetHeight(x, y);
    }

    private (int Min, int Max) ClipAxis(float centre, float radius, int extent)
    {
        var min = MathF.Floor((centre - radius) / _horizontalScale) + _borderWidth;
        var max = MathF.Ceiling((centre + radius) / _horizontalScale) + _borderWidth;
        return ((int)Math.Clamp(min, 0, extent - 1), (int)Math.Clamp(max, 0, extent - 1));
    }

    private static short ToDeltaCm(float deltaMetres)
    {
        return (short)MathF.Round(Math.Clamp(deltaMetres * 100f, MinDeltaCm, 0f));
    }

    private TerrainDeltaTile GetOrAllocateTile(int x, int y)
    {
        var key = TileKey(x, y);

        if (_tiles.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var baseHeights = new float[TerrainDeltaTile.PointCount];
        var originX = key.Tx * TerrainDeltaTile.PointsPerAxis;
        var originY = key.Ty * TerrainDeltaTile.PointsPerAxis;

        for (var j = 0; j < TerrainDeltaTile.PointsPerAxis; j++)
        {
            for (var i = 0; i < TerrainDeltaTile.PointsPerAxis; i++)
            {
                var latticeX = originX + i;
                var latticeY = originY + j;

                if (latticeX < _latticeWidth && latticeY < _latticeHeight)
                {
                    baseHeights[(j * TerrainDeltaTile.PointsPerAxis) + i] = _target.GetHeight(latticeX, latticeY);
                }
            }
        }

        var tile = new TerrainDeltaTile(baseHeights, new short[TerrainDeltaTile.PointCount]);
        _tiles[key] = tile;
        return tile;
    }

    private void ValidateLatticeIndex(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, _latticeWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, _latticeHeight);
    }

    private static TerrainDeltaTileKey TileKey(int x, int y) =>
        new(x / TerrainDeltaTile.PointsPerAxis, y / TerrainDeltaTile.PointsPerAxis);

    private static int LocalIndex(int x, int y) =>
        ((y % TerrainDeltaTile.PointsPerAxis) * TerrainDeltaTile.PointsPerAxis) + (x % TerrainDeltaTile.PointsPerAxis);
}
