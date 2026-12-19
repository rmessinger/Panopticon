using System;

namespace Panopticon.Terrain;

/// <summary>Deltas for one 16 by 16 lattice tile, row-major. Base heights are copied from the target on allocation.</summary>
public sealed class TerrainDeltaTile
{
    public const int PointsPerAxis = 16;

    public const int PointCount = PointsPerAxis * PointsPerAxis;

    public TerrainDeltaTile(float[] baseHeights, short[] deltaCm)
    {
        ArgumentNullException.ThrowIfNull(baseHeights);
        ArgumentNullException.ThrowIfNull(deltaCm);
        ArgumentOutOfRangeException.ThrowIfNotEqual(baseHeights.Length, PointCount);
        ArgumentOutOfRangeException.ThrowIfNotEqual(deltaCm.Length, PointCount);

        BaseHeights = baseHeights;
        DeltaCm = deltaCm;
    }

    public float[] BaseHeights { get; }

    /// <summary>Whole centimetres, 0 down to -32767.</summary>
    public short[] DeltaCm { get; }
}
