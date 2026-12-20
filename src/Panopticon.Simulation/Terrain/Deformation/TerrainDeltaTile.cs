using System;

namespace Panopticon.Terrain;

/// <summary>Deltas and accumulated excavation for one 16 by 16 lattice tile, row-major. Base heights are copied from the target on allocation. A dirt exposure mask is allocated lazily per tile alongside the deltas.</summary>
public sealed class TerrainDeltaTile
{
    public const int PointsPerAxis = 16;

    public const int PointCount = PointsPerAxis * PointsPerAxis;

    public const int ExposureTexelsPerCell = 4;

    public const int ExposureTexelsPerAxis = PointsPerAxis * ExposureTexelsPerCell;

    public const int ExposureTexelCount = ExposureTexelsPerAxis * ExposureTexelsPerAxis;

    public TerrainDeltaTile(float[] baseHeights, short[] deltaCm, short[] excavationCm)
    {
        ArgumentNullException.ThrowIfNull(baseHeights);
        ArgumentNullException.ThrowIfNull(deltaCm);
        ArgumentNullException.ThrowIfNull(excavationCm);
        ArgumentOutOfRangeException.ThrowIfNotEqual(baseHeights.Length, PointCount);
        ArgumentOutOfRangeException.ThrowIfNotEqual(deltaCm.Length, PointCount);
        ArgumentOutOfRangeException.ThrowIfNotEqual(excavationCm.Length, PointCount);

        BaseHeights = baseHeights;
        DeltaCm = deltaCm;
        ExcavationCm = excavationCm;
    }

    public float[] BaseHeights { get; }

    /// <summary>Whole centimetres, signed: negative in bowls, positive under ejecta.</summary>
    public short[] DeltaCm { get; }

    /// <summary>Accumulated excavation in whole centimetres, 0 to 32767; see <see cref="TerrainExcavationRules.MaxExcavation"/>.</summary>
    public short[] ExcavationCm { get; }

    /// <summary>Dirt exposure mask, row-major with <see cref="ExposureTexelsPerAxis"/> texels per row; null until a stamp exposes dirt in this tile.</summary>
    public byte[] Exposure { get; private set; }

    internal byte[] GetOrAllocateExposure() => Exposure ??= new byte[ExposureTexelCount];
}
