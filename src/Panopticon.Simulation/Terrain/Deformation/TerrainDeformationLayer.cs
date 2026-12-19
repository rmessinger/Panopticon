using System;
using System.Collections.Generic;
using Panopticon.Mathematics;

namespace Panopticon.Terrain;

/// <summary>
/// Sparse lower-envelope crater deltas over the height lattice. Each vertex keeps the deepest stamp delta,
/// and composed heights are written through <see cref="ITerrainHeightTarget"/> as base + delta. Each tile also
/// stores a lazily allocated dirt exposure mask composed per texel by max, so exposure is order independent and
/// idempotent; the mask runs at 4 texels per lattice cell per axis, stored per tile next to the deltas.
/// </summary>
public sealed class TerrainDeformationLayer
{
    private const int MinDeltaCm = -32767;

    private const float DirtExposureRadiusScale = 1.2f;

    private const float ExposureEdgeStartMean = 0.80f;

    private const float ExposureEdgeAmplitude = 0.20f;

    private const float ExposureFeather = 0.10f;

    private const float ExposureNoiseWavelength = 4f;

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

    public int ExposureWidth => _latticeWidth * TerrainDeltaTile.ExposureTexelsPerCell;

    public int ExposureHeight => _latticeHeight * TerrainDeltaTile.ExposureTexelsPerCell;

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

        var exposureBounds = WriteExposure(stamp);
        Version++;
        var bounds = new Rectangle(
            changedMinX,
            changedMinY,
            changedMaxX - changedMinX + 1,
            changedMaxY - changedMinY + 1);
        return new TerrainDeformationResult(bounds, changed, exposureBounds);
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

    /// <summary>Stored dirt exposure byte at a whole-map exposure texel, or 0 when the tile does not exist or has no mask.</summary>
    public byte GetExposure(int texelX, int texelY)
    {
        ValidateExposureTexelIndex(texelX, texelY);

        return _tiles.TryGetValue(TileKey(texelX / TerrainDeltaTile.ExposureTexelsPerCell, texelY / TerrainDeltaTile.ExposureTexelsPerCell), out var tile)
            && tile.Exposure is not null
                ? tile.Exposure[LocalTexelIndex(texelX, texelY)]
                : (byte)0;
    }

    /// <summary>Copies the dirt exposure mask for a whole-map texel rectangle row-major; texels of tiles without a mask copy as 0.</summary>
    public void CopyExposure(Rectangle texelBounds, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(destination.Length, texelBounds.Width * texelBounds.Height);
        ArgumentOutOfRangeException.ThrowIfNegative(texelBounds.X);
        ArgumentOutOfRangeException.ThrowIfNegative(texelBounds.Y);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(texelBounds.Right, ExposureWidth);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(texelBounds.Bottom, ExposureHeight);

        destination.Clear();

        if (texelBounds.Width == 0 || texelBounds.Height == 0)
        {
            return;
        }

        var firstTileTx = texelBounds.X / TerrainDeltaTile.ExposureTexelsPerAxis;
        var lastTileTx = (texelBounds.Right - 1) / TerrainDeltaTile.ExposureTexelsPerAxis;

        for (var ty = texelBounds.Y; ty < texelBounds.Bottom; ty++)
        {
            var tileTy = ty / TerrainDeltaTile.ExposureTexelsPerAxis;
            var rowOffsetInTile = (ty % TerrainDeltaTile.ExposureTexelsPerAxis) * TerrainDeltaTile.ExposureTexelsPerAxis;
            var destinationRow = destination.Slice((ty - texelBounds.Y) * texelBounds.Width, texelBounds.Width);

            for (var column = firstTileTx; column <= lastTileTx; column++)
            {
                if (!_tiles.TryGetValue(new TerrainDeltaTileKey(column, tileTy), out var tile) || tile.Exposure is null)
                {
                    continue;
                }

                var tileOriginTx = column * TerrainDeltaTile.ExposureTexelsPerAxis;
                var sourceStart = Math.Clamp(texelBounds.X - tileOriginTx, 0, TerrainDeltaTile.ExposureTexelsPerAxis - 1);
                var sourceEnd = Math.Clamp((texelBounds.Right - 1) - tileOriginTx, 0, TerrainDeltaTile.ExposureTexelsPerAxis - 1);
                var destinationStart = Math.Max(texelBounds.X, tileOriginTx) - texelBounds.X;

                tile.Exposure.AsSpan(rowOffsetInTile + sourceStart, sourceEnd - sourceStart + 1)
                    .CopyTo(destinationRow.Slice(destinationStart));
            }
        }
    }

    /// <summary>Composes one stamp's dirt exposure disc into the tile masks by per-texel max and returns the tight changed-texel rectangle.</summary>
    private Rectangle WriteExposure(in TerrainDeformationStamp stamp)
    {
        var dirtRadius = stamp.Radius * DirtExposureRadiusScale;
        var centreLatticeX = (stamp.Center.X / _horizontalScale) + _borderWidth;
        var centreLatticeY = (stamp.Center.Y / _horizontalScale) + _borderWidth;
        var texelMinX = (int)Math.Clamp(MathF.Floor((centreLatticeX - (dirtRadius / _horizontalScale)) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureWidth - 1);
        var texelMaxX = (int)Math.Clamp(MathF.Ceiling((centreLatticeX + (dirtRadius / _horizontalScale)) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureWidth - 1);
        var texelMinY = (int)Math.Clamp(MathF.Floor((centreLatticeY - (dirtRadius / _horizontalScale)) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureHeight - 1);
        var texelMaxY = (int)Math.Clamp(MathF.Ceiling((centreLatticeY + (dirtRadius / _horizontalScale)) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureHeight - 1);

        // Rounding the centre keeps the edge noise stable for the same stamp location across applies.
        var seed = unchecked(((uint)(int)MathF.Round(stamp.Center.X * 4f) * 73856093u) ^ ((uint)(int)MathF.Round(stamp.Center.Y * 4f) * 19349663u));
        var exposureMinX = int.MaxValue;
        var exposureMinY = int.MaxValue;
        var exposureMaxX = int.MinValue;
        var exposureMaxY = int.MinValue;

        for (var ty = texelMinY; ty <= texelMaxY; ty++)
        {
            for (var tx = texelMinX; tx <= texelMaxX; tx++)
            {
                var latticeX = (tx + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell;
                var latticeY = (ty + 0.5f) / TerrainDeltaTile.ExposureTexelsPerCell;
                var worldX = (latticeX - _borderWidth) * _horizontalScale;
                var worldY = (latticeY - _borderWidth) * _horizontalScale;
                var dx = worldX - stamp.Center.X;
                var dy = worldY - stamp.Center.Y;
                var normalised = MathF.Sqrt((dx * dx) + (dy * dy)) / dirtRadius;

                if (normalised >= 1f)
                {
                    continue;
                }

                var noise = TerrainNoise.ValueNoise(worldX / ExposureNoiseWavelength, worldY / ExposureNoiseWavelength, seed);
                var edgeStart = ExposureEdgeStartMean + (ExposureEdgeAmplitude * (noise - 0.5f));
                var value = (byte)MathF.Round(255f * (1f - TerrainNoise.Smoothstep(edgeStart, edgeStart + ExposureFeather, normalised)));

                if (value == 0)
                {
                    continue;
                }

                var tile = GetOrAllocateTile(tx / TerrainDeltaTile.ExposureTexelsPerCell, ty / TerrainDeltaTile.ExposureTexelsPerCell);
                var mask = tile.GetOrAllocateExposure();
                var index = ((ty % TerrainDeltaTile.ExposureTexelsPerAxis) * TerrainDeltaTile.ExposureTexelsPerAxis) + (tx % TerrainDeltaTile.ExposureTexelsPerAxis);

                if (value <= mask[index])
                {
                    continue;
                }

                mask[index] = value;
                exposureMinX = Math.Min(exposureMinX, tx);
                exposureMinY = Math.Min(exposureMinY, ty);
                exposureMaxX = Math.Max(exposureMaxX, tx);
                exposureMaxY = Math.Max(exposureMaxY, ty);
            }
        }

        if (exposureMinX == int.MaxValue)
        {
            return default;
        }

        return new Rectangle(
            exposureMinX,
            exposureMinY,
            exposureMaxX - exposureMinX + 1,
            exposureMaxY - exposureMinY + 1);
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

    private void ValidateExposureTexelIndex(int texelX, int texelY)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(texelX);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(texelX, ExposureWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(texelY);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(texelY, ExposureHeight);
    }

    private static TerrainDeltaTileKey TileKey(int x, int y) =>
        new(x / TerrainDeltaTile.PointsPerAxis, y / TerrainDeltaTile.PointsPerAxis);

    private static int LocalIndex(int x, int y) =>
        ((y % TerrainDeltaTile.PointsPerAxis) * TerrainDeltaTile.PointsPerAxis) + (x % TerrainDeltaTile.PointsPerAxis);

    private static int LocalTexelIndex(int texelX, int texelY) =>
        ((texelY % TerrainDeltaTile.ExposureTexelsPerAxis) * TerrainDeltaTile.ExposureTexelsPerAxis) + (texelX % TerrainDeltaTile.ExposureTexelsPerAxis);
}
