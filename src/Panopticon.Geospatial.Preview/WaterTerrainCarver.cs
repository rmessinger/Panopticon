using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Grid;
using Panopticon.Terrain;

namespace Panopticon.Geospatial.Preview;

/// <summary>
/// Lowers the terrain lattice under selected water polygons so the flat water plane is not hidden
/// by the ground that carries it. Each covered sample goes to the bed (plane minus channel depth)
/// with a linear bank taper up to the plane minus <see cref="BankMarginGameUnits"/> at the edge.
/// </summary>
public static class WaterTerrainCarver
{
    /// <summary>Carved bank height below the water plane at the polygon edge, in game units (0.152 m at the default scale).</summary>
    public const double BankMarginGameUnits = 0.5d;

    /// <summary>Lattice cells over which the bank tapers from the edge to the bed.</summary>
    public const int TaperCells = 2;

    /// <summary>Horizontal taper length in game units.</summary>
    public const double TaperLengthGameUnits = TaperCells * ChunkLayout.SampleSpacingGameUnits;

    private static readonly GeometryFactory Factory = new();

    /// <summary>One lattice sample covered by a water piece, with its original and planned heights.</summary>
    public sealed record CarveSample(int LatticeX, int LatticeY, double DistanceToBoundary, double Original, double Target);

    /// <summary>
    /// Per-piece plan. <see cref="MinRealisedDepth"/> and <see cref="MedianRealisedDepth"/> are NaN when
    /// no sample is carved. Depths are plane minus the quantized target, in game units.
    /// </summary>
    public sealed record CarvePlan(
        IReadOnlyList<CarveSample> Samples,
        int CarvedCount,
        int FullDepthCount,
        int BelowOriginCount,
        double MinRealisedDepth,
        double MedianRealisedDepth);

    /// <summary>
    /// Planned height of one sample at <paramref name="distanceToBoundary"/> from the polygon edge,
    /// quantized to the resident height grid. Terrain is never raised: the result is at most <paramref name="original"/>.
    /// </summary>
    public static double TargetHeight(double original, double distanceToBoundary, double plane, double bed, double taperLength)
    {
        if (!double.IsFinite(bed) || bed < 0d)
        {
            throw new ArgumentOutOfRangeException(nameof(bed), bed, "The channel bed must be finite and nonnegative.");
        }

        if (!(taperLength > 0d) || !double.IsFinite(taperLength))
        {
            throw new ArgumentOutOfRangeException(nameof(taperLength), taperLength, "The taper length must be finite and positive.");
        }

        var top = plane - BankMarginGameUnits;
        var fraction = Math.Clamp(distanceToBoundary / taperLength, 0d, 1d);
        var target = QuantizeToResidentGrid(top + ((bed - top) * fraction));

        return Math.Min(original, target);
    }

    /// <summary>Round-half-even quantization onto the resident height grid step.</summary>
    public static double QuantizeToResidentGrid(double height) =>
        Math.Round(height / BridgeLandingBand.ElevationStep, MidpointRounding.ToEven) * BridgeLandingBand.ElevationStep;

    /// <summary>
    /// Plans the samples of one water piece. Covered lattice points (boundary included, holes excluded)
    /// inside the bounding box of the piece are sampled through <paramref name="sample"/>.
    /// </summary>
    public static CarvePlan Plan(
        Polygon piecePolygon,
        double plane,
        double depth,
        int latticeWidth,
        int latticeHeight,
        Func<int, int, double> sample)
    {
        ArgumentNullException.ThrowIfNull(piecePolygon);
        ArgumentNullException.ThrowIfNull(sample);
        if (latticeWidth <= 0 || latticeHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(latticeWidth), "The lattice must be nonempty.");
        }

        if (!(depth > 0d) || !double.IsFinite(depth))
        {
            throw new ArgumentOutOfRangeException(nameof(depth), depth, "The channel depth must be finite and positive.");
        }

        var bed = plane - depth;
        var boundary = piecePolygon.Boundary;
        var envelope = piecePolygon.EnvelopeInternal;
        var spacing = ChunkLayout.SampleSpacingGameUnits;
        var minX = Math.Max(0, (int)Math.Floor(envelope.MinX / spacing));
        var maxX = Math.Min(latticeWidth - 1, (int)Math.Ceiling(envelope.MaxX / spacing));
        var minY = Math.Max(0, (int)Math.Floor(envelope.MinY / spacing));
        var maxY = Math.Min(latticeHeight - 1, (int)Math.Ceiling(envelope.MaxY / spacing));

        var samples = new List<CarveSample>();

        for (var latticeY = minY; latticeY <= maxY; latticeY++)
        {
            for (var latticeX = minX; latticeX <= maxX; latticeX++)
            {
                var point = Factory.CreatePoint(new Coordinate(latticeX * spacing, latticeY * spacing));

                if (!piecePolygon.Covers(point))
                {
                    continue;
                }

                var distance = boundary.Distance(point);
                var original = sample(latticeX, latticeY);
                var target = TargetHeight(original, distance, plane, bed, TaperLengthGameUnits);
                samples.Add(new CarveSample(latticeX, latticeY, distance, original, target));
            }
        }

        var carved = 0;
        var fullDepth = 0;
        var belowOrigin = 0;
        var realisedDepths = new List<double>();

        foreach (var entry in samples)
        {
            if (entry.Target < 0d)
            {
                belowOrigin++;
            }

            if (entry.Target < entry.Original)
            {
                carved++;
                realisedDepths.Add(plane - entry.Target);

                if (entry.DistanceToBoundary >= TaperLengthGameUnits)
                {
                    fullDepth++;
                }
            }
        }

        realisedDepths.Sort();

        return new CarvePlan(
            samples,
            carved,
            fullDepth,
            belowOrigin,
            realisedDepths.Count == 0 ? double.NaN : realisedDepths[0],
            Median(realisedDepths));
    }

    /// <summary>
    /// Writes the lowest planned target per lattice point into every chunk copy that carries it (core
    /// and neighbour apron). Chunks are replaced with new height layers; the sample arrays are not mutated.
    /// Returns the number of lattice points whose written height changed.
    /// </summary>
    public static int Apply(List<Chunk> chunks, int latticeWidth, int latticeHeight, IEnumerable<CarveSample> samples)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        ArgumentNullException.ThrowIfNull(samples);

        var lowest = new Dictionary<(int X, int Y), double>();

        foreach (var sample in samples)
        {
            var key = (sample.LatticeX, sample.LatticeY);
            lowest[key] = lowest.TryGetValue(key, out var current) ? Math.Min(current, sample.Target) : sample.Target;
        }

        if (lowest.Count == 0)
        {
            return 0;
        }

        var workingCopies = new float[]?[chunks.Count];
        var dirty = new bool[chunks.Count];
        var changed = 0;

        foreach (var ((latticeX, latticeY), target) in lowest.OrderBy(pair => pair.Key.X).ThenBy(pair => pair.Key.Y))
        {
            var quantized = (float)target;
            var pointChanged = false;

            for (var chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
            {
                var chunk = chunks[chunkIndex];
                var originX = chunk.Key.Cx * ChunkLayout.IntervalsPerChunk;
                var originY = chunk.Key.Cy * ChunkLayout.IntervalsPerChunk;
                var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeWidth - originX);
                var coreHeight = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeHeight - originY);
                var column = latticeX - originX + 1;
                var row = latticeY - originY + 1;

                if (column < 0 || column > coreWidth + 1 || row < 0 || row > coreHeight + 1)
                {
                    continue;
                }

                var index = (row * (coreWidth + 2)) + column;
                var samplesCopy = workingCopies[chunkIndex] ??= chunk.Heights.Samples.ToArray();

                if (samplesCopy[index] == quantized)
                {
                    continue;
                }

                samplesCopy[index] = quantized;
                dirty[chunkIndex] = true;
                pointChanged = true;
            }

            if (pointChanged)
            {
                changed++;
            }
        }

        for (var chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
        {
            if (dirty[chunkIndex])
            {
                chunks[chunkIndex] = chunks[chunkIndex] with { Heights = new HeightLayer(workingCopies[chunkIndex]!) };
            }
        }

        return changed;
    }

    private static double Median(IReadOnlyList<double> sorted)
    {
        if (sorted.Count == 0)
        {
            return double.NaN;
        }

        var middle = sorted.Count / 2;

        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2d;
    }
}
