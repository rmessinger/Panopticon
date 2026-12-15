using System;

namespace Panopticon.Terrain;

/// <summary>Deltas for one 16 by 16 lattice tile, row-major. Base heights are copied from the target on allocation. A dirt exposure mask is allocated lazily per tile alongside the deltas.</summary>
public sealed class TerrainDeltaTile
{
    public const int PointsPerAxis = 16;

    public const int PointCount = PointsPerAxis * PointsPerAxis;

    public const int ExposureTexelsPerCell = 4;

    public const int ExposureTexelsPerAxis = PointsPerAxis * ExposureTexelsPerCell;

    public const int ExposureTexelCount = ExposureTexelsPerAxis * ExposureTexelsPerAxis;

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

    /// <summary>Dirt exposure mask, row-major with <see cref="ExposureTexelsPerAxis"/> texels per row; null until a stamp exposes dirt in this tile.</summary>
    public byte[] Exposure { get; private set; }

    internal byte[] GetOrAllocateExposure() => Exposure ??= new byte[ExposureTexelCount];
}
