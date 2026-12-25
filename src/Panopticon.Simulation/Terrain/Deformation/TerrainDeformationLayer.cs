using System;
using System.Collections.Generic;
using Panopticon.Mathematics;

namespace Panopticon.Terrain;

/// <summary>
/// Sparse crater deltas over the height lattice with accumulated excavation. Each vertex keeps its accumulated
/// excavation and a signed delta against the copied base height: stamps excavate with diminishing returns and the
/// removed volume is deposited as rim and ejecta around the stamp, written through <see cref="ITerrainHeightTarget"/>
/// as base + delta. Each tile also stores a lazily allocated dirt exposure mask composed per texel by max, so
/// disc exposure is order independent and idempotent while ejecta exposure follows the ground's total rise;
/// the mask runs at 4 texels per lattice cell per axis, stored per tile next to the deltas.
/// </summary>
public sealed class TerrainDeformationLayer
{
    private const float EjectaNoiseWavelength = 4f;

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

    private readonly TerrainExcavationRules _rules;

    private readonly Dictionary<TerrainDeltaTileKey, TerrainDeltaTile> _tiles = new();

    public TerrainDeformationLayer(
        ITerrainHeightTarget target,
        int latticeWidth,
        int latticeHeight,
        float horizontalScale,
        int borderWidth,
        TerrainExcavationRules rules = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(latticeWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(latticeHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(horizontalScale);
        ArgumentOutOfRangeException.ThrowIfNegative(borderWidth);
        ValidateRules(rules ?? TerrainExcavationRules.Default);

        _target = target;
        _latticeWidth = latticeWidth;
        _latticeHeight = latticeHeight;
        _horizontalScale = horizontalScale;
        _borderWidth = borderWidth;
        _rules = rules ?? TerrainExcavationRules.Default;
    }

    public IReadOnlyDictionary<TerrainDeltaTileKey, TerrainDeltaTile> Tiles => _tiles;

    /// <summary>Increments once per <see cref="Apply"/> that changes at least one stored delta.</summary>
    public int Version { get; private set; }

    public int ExposureWidth => _latticeWidth * TerrainDeltaTile.ExposureTexelsPerCell;

    public int ExposureHeight => _latticeHeight * TerrainDeltaTile.ExposureTexelsPerCell;

    public TerrainDeformationResult Apply(in TerrainDeformationStamp stamp, ITerrainDepositFilter filter = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stamp.Radius);
        ArgumentOutOfRangeException.ThrowIfNegative(stamp.Depth);

        // No new excavation means nothing to remove, so in-disc ejecta from earlier stamps stays put.
        if (stamp.Depth == 0f)
        {
            return new TerrainDeformationResult(default, 0);
        }

        var ejectaRadius = stamp.Radius * _rules.EjectaOuterRadiusFactor;

        // Unclipped window in lattice coordinates. Out-of-lattice vertices take part in the deposit normalisation so
        // their share is dropped.
        var rawMinX = (int)MathF.Floor((stamp.Center.X - ejectaRadius) / _horizontalScale) + _borderWidth;
        var rawMaxX = (int)MathF.Ceiling((stamp.Center.X + ejectaRadius) / _horizontalScale) + _borderWidth;
        var rawMinY = (int)MathF.Floor((stamp.Center.Y - ejectaRadius) / _horizontalScale) + _borderWidth;
        var rawMaxY = (int)MathF.Ceiling((stamp.Center.Y + ejectaRadius) / _horizontalScale) + _borderWidth;

        if (rawMaxX < 0 || rawMaxY < 0 || rawMinX >= _latticeWidth || rawMinY >= _latticeHeight)
        {
            return new TerrainDeformationResult(default, 0);
        }

        var windowWidth = rawMaxX - rawMinX + 1;
        var windowHeight = rawMaxY - rawMinY + 1;
        var lowered = new bool[windowWidth * windowHeight];
        var (changed, removedCm) = Excavate(stamp, rawMinX, rawMinY, windowWidth, windowHeight, lowered);

        float[] riseMetres = null;

        if (removedCm > 0)
        {
            var deposited = Deposit(stamp, filter, rawMinX, rawMinY, windowWidth, windowHeight, lowered, removedCm);

            if (deposited > 0)
            {
                changed += deposited;
                riseMetres = CopyRise(rawMinX, rawMinY, windowWidth, windowHeight);
            }
        }

        if (changed == 0)
        {
            return new TerrainDeformationResult(default, 0);
        }

        var exposureBounds = WriteExposure(stamp, riseMetres, rawMinX, rawMinY, windowWidth, windowHeight);
        Version++;
        var (minX, maxX) = ClipAxis(stamp.Center.X, ejectaRadius, _latticeWidth);
        var (minY, maxY) = ClipAxis(stamp.Center.Y, ejectaRadius, _latticeHeight);
        var bounds = new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);

        return new TerrainDeformationResult(bounds, changed, exposureBounds);
    }

    public float GetDelta(int x, int y)
    {
        ValidateLatticeIndex(x, y);

        return _tiles.TryGetValue(TileKey(x, y), out var tile)
            ? tile.DeltaCm[LocalIndex(x, y)] / 100f
            : 0f;
    }

    /// <summary>Accumulated excavation in metres at a lattice vertex, or 0 when the tile does not exist.</summary>
    public float GetExcavation(int x, int y)
    {
        ValidateLatticeIndex(x, y);

        return _tiles.TryGetValue(TileKey(x, y), out var tile)
            ? tile.ExcavationCm[LocalIndex(x, y)] / 100f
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

    /// <summary>Excavates the stamp disc over in-lattice vertices and reports how many changed plus the removed volume in centimetres.</summary>
    private (int Changed, long RemovedCm) Excavate(
        in TerrainDeformationStamp stamp,
        int windowMinX,
        int windowMinY,
        int windowWidth,
        int windowHeight,
        bool[] lowered)
    {
        var changed = 0;
        long removedCm = 0;

        for (var y = Math.Max(windowMinY, 0); y <= Math.Min(windowMinY + windowHeight - 1, _latticeHeight - 1); y++)
        {
            for (var x = Math.Max(windowMinX, 0); x <= Math.Min(windowMinX + windowWidth - 1, _latticeWidth - 1); x++)
            {
                var dx = ((x - _borderWidth) * _horizontalScale) - stamp.Center.X;
                var dy = ((y - _borderWidth) * _horizontalScale) - stamp.Center.Y;
                var distance = MathF.Sqrt((dx * dx) + (dy * dy));

                if (distance >= stamp.Radius)
                {
                    continue;
                }

                var normalised = distance / stamp.Radius;
                var stampDepthCm = stamp.Depth * (1f - (normalised * normalised)) * 100f;
                var tile = GetOrAllocateTile(x, y);
                var index = LocalIndex(x, y);
                var newExcavationCm = ComposeExcavation(tile.ExcavationCm[index], stampDepthCm);
                var dropCm = tile.DeltaCm[index] + newExcavationCm;
                tile.ExcavationCm[index] = (short)newExcavationCm;

                if (dropCm <= 0)
                {
                    continue;
                }

                tile.DeltaCm[index] = (short)-newExcavationCm;
                _target.SetHeight(x, y, tile.BaseHeights[index] - (newExcavationCm / 100f));
                removedCm += dropCm;
                lowered[((y - windowMinY) * windowWidth) + (x - windowMinX)] = true;
                changed++;
            }
        }

        return (changed, removedCm);
    }

    /// <summary>
    /// Spreads the removed volume over the rim and ejecta ring, including out-of-lattice vertices in the
    /// normalisation, and returns how many in-lattice vertices received deposit.
    /// </summary>
    private int Deposit(
        in TerrainDeformationStamp stamp,
        ITerrainDepositFilter filter,
        int windowMinX,
        int windowMinY,
        int windowWidth,
        int windowHeight,
        bool[] lowered,
        long removedCm)
    {
        // Deposit volume is the removed volume minus the compacted share, in exact integer arithmetic so the
        // layer-wide height sum falls by Round(removedCm * (1 - EjectaFactor)) centimetres.
        var depositTotalCm = (int)(removedCm - Math.Round(removedCm * (1.0 - _rules.EjectaFactor)));

        if (depositTotalCm <= 0)
        {
            return 0;
        }

        var innerRadius = stamp.Radius * _rules.RimInnerRadiusFactor;
        var ejectaRadius = stamp.Radius * _rules.EjectaOuterRadiusFactor;
        var seed = StampSeed(stamp);
        var candidates = new List<(int X, int Y, double Weight)>();
        var weightSum = 0.0;

        for (var y = windowMinY; y <= windowMinY + windowHeight - 1; y++)
        {
            for (var x = windowMinX; x <= windowMinX + windowWidth - 1; x++)
            {
                var worldX = (x - _borderWidth) * _horizontalScale;
                var worldY = (y - _borderWidth) * _horizontalScale;
                var dx = worldX - stamp.Center.X;
                var dy = worldY - stamp.Center.Y;
                var distance = MathF.Sqrt((dx * dx) + (dy * dy));

                if (distance < innerRadius || distance > ejectaRadius || lowered[((y - windowMinY) * windowWidth) + (x - windowMinX)])
                {
                    continue;
                }

                var noise = (2f * TerrainNoise.ValueNoise(worldX / EjectaNoiseWavelength, worldY / EjectaNoiseWavelength, seed)) - 1f;
                var weight = MathF.Pow(stamp.Radius / distance, 3f) * (1f + (_rules.EdgeNoise * noise));

                if (weight <= 0f)
                {
                    continue;
                }

                weightSum += weight;

                if (x < 0 || y < 0 || x >= _latticeWidth || y >= _latticeHeight)
                {
                    continue;
                }

                if (filter is not null && !filter.CanDeposit(x, y))
                {
                    weightSum -= weight;
                    continue;
                }

                candidates.Add((x, y, weight));
            }
        }

        if (weightSum <= 0d || candidates.Count == 0)
        {
            return 0;
        }

        var shares = DistributeByLargestRemainder(candidates, weightSum, depositTotalCm);
        var changed = 0;

        for (var i = 0; i < candidates.Count; i++)
        {
            if (shares[i] <= 0)
            {
                continue;
            }

            var (x, y, _) = candidates[i];
            var tile = GetOrAllocateTile(x, y);
            var index = LocalIndex(x, y);
            var delta = Math.Clamp(tile.DeltaCm[index] + shares[i], short.MinValue, short.MaxValue);
            tile.DeltaCm[index] = (short)delta;
            _target.SetHeight(x, y, tile.BaseHeights[index] + (delta / 100f));
            changed++;
        }

        return changed;
    }

    /// <summary>Metres each window vertex stands above its base height; 0 for lowered, untouched, and out-of-lattice vertices.</summary>
    private float[] CopyRise(int windowMinX, int windowMinY, int windowWidth, int windowHeight)
    {
        var rise = new float[windowWidth * windowHeight];

        for (var y = Math.Max(windowMinY, 0); y <= Math.Min(windowMinY + windowHeight - 1, _latticeHeight - 1); y++)
        {
            for (var x = Math.Max(windowMinX, 0); x <= Math.Min(windowMinX + windowWidth - 1, _latticeWidth - 1); x++)
            {
                rise[((y - windowMinY) * windowWidth) + (x - windowMinX)] = MathF.Max(GetDelta(x, y), 0f);
            }
        }

        return rise;
    }

    /// <summary>Splits the deposit whole centimetres across weighted candidates by largest remainder; ties break toward smaller y, then smaller x.</summary>
    private static int[] DistributeByLargestRemainder(List<(int X, int Y, double Weight)> candidates, double weightSum, int depositTotalCm)
    {
        var shares = new int[candidates.Count];
        var remainders = new double[candidates.Count];
        var floorSum = 0;

        for (var i = 0; i < candidates.Count; i++)
        {
            var exact = depositTotalCm * candidates[i].Weight / weightSum;
            shares[i] = (int)Math.Floor(exact);
            remainders[i] = exact - shares[i];
            floorSum += shares[i];
        }

        var order = new int[candidates.Count];

        for (var i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        Array.Sort(order, (left, right) =>
        {
            var byRemainder = remainders[right].CompareTo(remainders[left]);

            if (byRemainder != 0)
            {
                return byRemainder;
            }

            var byY = candidates[left].Y.CompareTo(candidates[right].Y);

            return byY != 0 ? byY : candidates[left].X.CompareTo(candidates[right].X);
        });

        var remaining = depositTotalCm - floorSum;

        for (var i = 0; i < remaining && i < order.Length; i++)
        {
            shares[order[i]]++;
        }

        return shares;
    }

    private int ComposeExcavation(int excavationCm, float stampDepthCm)
    {
        // Numerically stable form of (E^k + p^k)^(1/k): factoring out the larger term keeps the smaller one and
        // avoids overflow, and k = 1 reduces to plain addition.
        var k = _rules.CompositionExponent;
        var larger = MathF.Max(excavationCm, stampDepthCm);
        var smaller = MathF.Min(excavationCm, stampDepthCm);

        if (larger <= 0f)
        {
            return 0;
        }

        var composed = larger * MathF.Pow(1f + MathF.Pow(smaller / larger, k), 1f / k);

        return (int)MathF.Round(MathF.Min(composed, MathF.Round(_rules.MaxExcavation * 100f)));
    }

    private static uint StampSeed(in TerrainDeformationStamp stamp)
    {
        // Rounding the centre keeps the edge noise stable for the same stamp location across applies.
        return unchecked(((uint)(int)MathF.Round(stamp.Center.X * 4f) * 73856093u) ^ ((uint)(int)MathF.Round(stamp.Center.Y * 4f) * 19349663u));
    }

    /// <summary>Composes one stamp's dirt exposure disc plus the raised ground around it into the tile masks by per-texel max and returns the tight changed-texel rectangle.</summary>
    private Rectangle WriteExposure(in TerrainDeformationStamp stamp, float[] riseMetres, int windowMinX, int windowMinY, int windowWidth, int windowHeight)
    {
        var dirtRadius = stamp.Radius * DirtExposureRadiusScale;
        var ejectaRadius = stamp.Radius * _rules.EjectaOuterRadiusFactor;
        var centreLatticeX = (stamp.Center.X / _horizontalScale) + _borderWidth;
        var centreLatticeY = (stamp.Center.Y / _horizontalScale) + _borderWidth;

        // One cell of margin beyond the ejecta reach so the bilinear interpolation sees every contributing window cell.
        var reachCells = riseMetres is null
            ? dirtRadius / _horizontalScale
            : (ejectaRadius + _horizontalScale) / _horizontalScale;
        var texelMinX = (int)Math.Clamp(MathF.Floor((centreLatticeX - reachCells) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureWidth - 1);
        var texelMaxX = (int)Math.Clamp(MathF.Ceiling((centreLatticeX + reachCells) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureWidth - 1);
        var texelMinY = (int)Math.Clamp(MathF.Floor((centreLatticeY - reachCells) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureHeight - 1);
        var texelMaxY = (int)Math.Clamp(MathF.Ceiling((centreLatticeY + reachCells) * TerrainDeltaTile.ExposureTexelsPerCell), 0f, ExposureHeight - 1);
        var seed = StampSeed(stamp);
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
                var value = 0;

                if (normalised < 1f)
                {
                    var noise = TerrainNoise.ValueNoise(worldX / ExposureNoiseWavelength, worldY / ExposureNoiseWavelength, seed);
                    var edgeStart = ExposureEdgeStartMean + (ExposureEdgeAmplitude * (noise - 0.5f));
                    value = (int)MathF.Round(255f * (1f - TerrainNoise.Smoothstep(edgeStart, edgeStart + ExposureFeather, normalised)));
                }

                if (riseMetres is not null)
                {
                    var rise = SampleRise(riseMetres, windowMinX, windowMinY, windowWidth, windowHeight, latticeX, latticeY);
                    var ejectaValue = (int)MathF.Round(255f * Math.Clamp(rise / _rules.EjectaExposureThickness, 0f, 1f));
                    value = Math.Max(value, ejectaValue);
                }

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

                mask[index] = (byte)value;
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

    /// <summary>Bilinear rise at a texel centre; samples outside the window rectangle read as 0.</summary>
    private static float SampleRise(float[] riseMetres, int windowMinX, int windowMinY, int windowWidth, int windowHeight, float latticeX, float latticeY)
    {
        float Cell(int sampleX, int sampleY) =>
            sampleX < windowMinX || sampleY < windowMinY || sampleX >= windowMinX + windowWidth || sampleY >= windowMinY + windowHeight
                ? 0f
                : riseMetres[((sampleY - windowMinY) * windowWidth) + (sampleX - windowMinX)];

        var x0 = (int)MathF.Floor(latticeX);
        var y0 = (int)MathF.Floor(latticeY);
        var fx = latticeX - x0;
        var fy = latticeY - y0;
        var top = ((1f - fx) * Cell(x0, y0)) + (fx * Cell(x0 + 1, y0));
        var bottom = ((1f - fx) * Cell(x0, y0 + 1)) + (fx * Cell(x0 + 1, y0 + 1));

        return ((1f - fy) * top) + (fy * bottom);
    }

    private (int Min, int Max) ClipAxis(float centre, float radius, int extent)
    {
        var min = MathF.Floor((centre - radius) / _horizontalScale) + _borderWidth;
        var max = MathF.Ceiling((centre + radius) / _horizontalScale) + _borderWidth;
        return ((int)Math.Clamp(min, 0, extent - 1), (int)Math.Clamp(max, 0, extent - 1));
    }

    private static void ValidateRules(TerrainExcavationRules rules)
    {
        Ensure.Finite(rules.CompositionExponent, "CompositionExponent must be a finite number.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rules.CompositionExponent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rules.MaxExcavation);
        ArgumentOutOfRangeException.ThrowIfNegative(rules.EjectaFactor);
        ArgumentOutOfRangeException.ThrowIfNegative(rules.RimInnerRadiusFactor);
        ArgumentOutOfRangeException.ThrowIfLessThan(rules.EjectaOuterRadiusFactor, rules.RimInnerRadiusFactor);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rules.EjectaExposureThickness);
        ArgumentOutOfRangeException.ThrowIfLessThan(rules.EdgeNoise, 0f);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rules.EdgeNoise, 1f);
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

        var tile = new TerrainDeltaTile(baseHeights, new short[TerrainDeltaTile.PointCount], new short[TerrainDeltaTile.PointCount]);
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
