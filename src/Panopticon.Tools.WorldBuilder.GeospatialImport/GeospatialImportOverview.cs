using System;
using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;
using Panopticon.Data.Map;
using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Headless 2D overview of an imported candidate, generated from the document itself: a
/// terrain image colored by elevation with simple hillshading, and an imagery mosaic
/// assembled from the retained chunk imagery. It renders only what the document holds, so
/// the imagery buffer is null when no retained chunk carries an imagery layer. Both buffers
/// are RGBA8, row-major, with row 0 = north, matching the package imagery order; the
/// buffers are deterministic for a given document and max width.
/// </summary>
/// <param name="Width">Overview lattice width in pixels.</param>
/// <param name="Height">Overview lattice height in pixels.</param>
/// <param name="TerrainRgba">
/// Elevation-colored terrain pixels (Width * Height * 4), hillshaded from the east and
/// south elevation differences.
/// </param>
/// <param name="ImageryRgba">
/// Nearest-sampled imagery mosaic (Width * Height * 4), or null when the document carries
/// no retained chunk imagery.
/// </param>
/// <param name="ImageryWidth">Imagery mosaic width; 0 when <paramref name="ImageryRgba"/> is null.</param>
/// <param name="ImageryHeight">Imagery mosaic height; 0 when <paramref name="ImageryRgba"/> is null.</param>
public sealed record GeospatialImportOverview(
    int Width,
    int Height,
    byte[] TerrainRgba,
    byte[]? ImageryRgba,
    int ImageryWidth,
    int ImageryHeight)
{
    private const float MinShadeFactor = 0.55f;

    private const float MaxShadeFactor = 1.15f;

    /// <summary>Game elevation units per shade unit; gentle relief still shades visibly.</summary>
    private const float HillshadeStrength = 6f;

    private static readonly (byte R, byte G, byte B) RampDeep = (0x1F, 0x3A, 0x5F);

    private static readonly (byte R, byte G, byte B) RampLow = (0x3E, 0x7D, 0x45);

    private static readonly (byte R, byte G, byte B) RampMid = (0x9C, 0x7A, 0x4A);

    private static readonly (byte R, byte G, byte B) RampHigh = (0xF2, 0xF2, 0xF2);

    /// <summary>
    /// Builds the overview from an imported document's height map and retained chunk
    /// imagery. The overview lattice uses every height-map lattice point (borders included)
    /// with nearest sampling down to <paramref name="maxWidth"/> per axis.
    /// </summary>
    public static GeospatialImportOverview FromDocument(EditorMap document, int maxWidth = 512)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxWidth, 16);

        var heightMap = document.MapFile.HeightMapData
            ?? throw new InvalidOperationException(
                "The document has no height map; the overview is derived from elevations.");

        var latticeWidth = (int)heightMap.Width;
        var latticeHeight = (int)heightMap.Height;
        var width = Math.Min(latticeWidth, maxWidth);
        var height = Math.Max(1, (int)Math.Round(latticeHeight * (long)width / (double)latticeWidth));

        var terrain = RenderTerrain(heightMap, width, height, latticeWidth, latticeHeight);

        var chunks = document.PackageContext?.Generated?.Chunks;
        byte[]? imagery = null;
        var imageryWidth = 0;
        var imageryHeight = 0;
        if (chunks is { Count: > 0 } && HasImagery(chunks))
        {
            var mosaic = BuildImageryMosaic(chunks, latticeWidth, latticeHeight);
            imagery = SampleLatticeToOverview(mosaic, width, height, latticeWidth, latticeHeight);
            imageryWidth = width;
            imageryHeight = height;
        }

        return new GeospatialImportOverview(width, height, terrain, imagery, imageryWidth, imageryHeight);
    }

    private static byte[] RenderTerrain(
        HeightMapData heightMap,
        int width,
        int height,
        int latticeWidth,
        int latticeHeight)
    {
        var elevations = heightMap.Elevations;
        var minZ = heightMap.MinZ;
        var maxZ = heightMap.MaxZ;
        var verticalScale = heightMap.VerticalScale;
        var terrain = new byte[width * height * 4];

        for (var oy = 0; oy < height; oy++)
        {
            // Row 0 is north; the lattice row index grows south to north, so it flips here.
            var ly = latticeHeight - 1 - LatticeCoordinate(oy, height, latticeHeight);
            for (var ox = 0; ox < width; ox++)
            {
                var lx = LatticeCoordinate(ox, width, latticeWidth);
                var elevation = elevations[lx, ly];
                var (r, g, b) = RampColor(Normalize(elevation * verticalScale, minZ, maxZ));

                // A southeast-facing slope descends toward its east and south neighbours,
                // which a northwest light makes brighter; the factor is clamped so flat
                // terrain stays neutral and steep relief saturates.
                var east = lx + 1 < latticeWidth ? elevations[lx + 1, ly] : elevation;
                var south = ly > 0 ? elevations[lx, ly - 1] : elevation;
                var descent = ((elevation - east) + (elevation - south)) * verticalScale;
                var shade = Math.Clamp(1f + (descent * HillshadeStrength), MinShadeFactor, MaxShadeFactor);

                var offset = ((oy * width) + ox) * 4;
                terrain[offset] = Multiply(r, shade);
                terrain[offset + 1] = Multiply(g, shade);
                terrain[offset + 2] = Multiply(b, shade);
                terrain[offset + 3] = 255;
            }
        }

        return terrain;
    }

    private static byte[] BuildImageryMosaic(
        IReadOnlyDictionary<ChunkKey, Chunk> chunks,
        int latticeWidth,
        int latticeHeight)
    {
        var mosaic = new byte[latticeWidth * latticeHeight * 4];
        foreach (var chunk in chunks.Values)
        {
            var imagery = chunk.Imagery;
            if (imagery is null || imagery.Width <= 0 || imagery.Height <= 0)
            {
                continue;
            }

            var coreWidth = CoreExtent(latticeWidth, chunk.Key.Cx);
            var coreHeight = CoreExtent(latticeHeight, chunk.Key.Cy);
            for (var j = 0; j < coreHeight; j++)
            {
                // Imagery rows are stored north first; the mosaic row index grows south to
                // north, so the chunk row order flips here.
                var py = ImagerySampleIndex(coreHeight - 1 - j, coreHeight, imagery.Height);
                for (var i = 0; i < coreWidth; i++)
                {
                    var px = ImagerySampleIndex(i, coreWidth, imagery.Width);
                    var source = ((py * imagery.Width) + px) * 4;
                    var target = (((chunk.Key.Cy * MapChunkGeometry.IntervalsPerChunkAxis) + j) * latticeWidth
                        + (chunk.Key.Cx * MapChunkGeometry.IntervalsPerChunkAxis) + i) * 4;
                    mosaic[target] = imagery.Rgba[source];
                    mosaic[target + 1] = imagery.Rgba[source + 1];
                    mosaic[target + 2] = imagery.Rgba[source + 2];
                    mosaic[target + 3] = imagery.Rgba[source + 3];
                }
            }
        }

        ReplicateUncoveredEdge(mosaic, latticeWidth, latticeHeight);
        return mosaic;
    }

    private static void ReplicateUncoveredEdge(byte[] mosaic, int latticeWidth, int latticeHeight)
    {
        // Chunk cells cover lattice intervals, so the final lattice row and column past the
        // last cell centre stay unwritten; replicate the neighbour inward to keep the
        // overview edge-complete.
        for (var y = 0; y < latticeHeight; y++)
        {
            var target = ((y * latticeWidth) + latticeWidth - 1) * 4;
            if (IsUnwritten(mosaic, target))
            {
                CopyPixel(mosaic, (y * latticeWidth + latticeWidth - 2) * 4, target);
            }
        }

        for (var x = 0; x < latticeWidth; x++)
        {
            var target = ((latticeHeight - 1) * latticeWidth + x) * 4;
            if (IsUnwritten(mosaic, target))
            {
                CopyPixel(mosaic, ((latticeHeight - 2) * latticeWidth + x) * 4, target);
            }
        }
    }

    private static bool IsUnwritten(byte[] mosaic, int offset) => mosaic[offset + 3] == 0;

    private static void CopyPixel(byte[] mosaic, int source, int target)
    {
        mosaic[target] = mosaic[source];
        mosaic[target + 1] = mosaic[source + 1];
        mosaic[target + 2] = mosaic[source + 2];
        mosaic[target + 3] = mosaic[source + 3];
    }

    private static byte[] SampleLatticeToOverview(
        byte[] latticePixels,
        int width,
        int height,
        int latticeWidth,
        int latticeHeight)
    {
        var overview = new byte[width * height * 4];
        for (var oy = 0; oy < height; oy++)
        {
            var ly = latticeHeight - 1 - LatticeCoordinate(oy, height, latticeHeight);
            for (var ox = 0; ox < width; ox++)
            {
                var lx = LatticeCoordinate(ox, width, latticeWidth);
                var source = ((ly * latticeWidth) + lx) * 4;
                var target = ((oy * width) + ox) * 4;
                overview[target] = latticePixels[source];
                overview[target + 1] = latticePixels[source + 1];
                overview[target + 2] = latticePixels[source + 2];
                overview[target + 3] = latticePixels[source + 3];
            }
        }

        return overview;
    }

    private static int CoreExtent(int latticePoints, int chunkIndex) =>
        Math.Min(MapChunkGeometry.CorePointsPerAxis, latticePoints - (chunkIndex * MapChunkGeometry.IntervalsPerChunkAxis));

    /// <summary>
    /// Nearest chunk-core point to imagery pixel: the imagery layer covers the chunk's core
    /// extent at its own resolution, so indices rescale whenever the resolutions differ.
    /// </summary>
    private static int ImagerySampleIndex(int coreIndex, int coreSize, int imagerySize)
    {
        var index = (int)((coreIndex + 0.5) * imagerySize / coreSize);
        return Math.Clamp(index, 0, imagerySize - 1);
    }

    private static int LatticeCoordinate(int overviewIndex, int overviewSize, int latticeSize)
    {
        var index = (int)((overviewIndex + 0.5) * latticeSize / overviewSize);
        return Math.Clamp(index, 0, latticeSize - 1);
    }

    private static bool HasImagery(IReadOnlyDictionary<ChunkKey, Chunk> chunks)
    {
        foreach (var chunk in chunks.Values)
        {
            if (chunk.Imagery is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static float Normalize(float elevationGameUnits, float minZ, float maxZ)
    {
        if (maxZ <= minZ)
        {
            return 0.5f;
        }

        return Math.Clamp((elevationGameUnits - minZ) / (maxZ - minZ), 0f, 1f);
    }

    private static (byte R, byte G, byte B) RampColor(float t)
    {
        const float third = 1f / 3f;
        if (t <= third)
        {
            return Lerp(RampDeep, RampLow, t / third);
        }

        if (t <= 2f * third)
        {
            return Lerp(RampLow, RampMid, (t - third) / third);
        }

        return Lerp(RampMid, RampHigh, (t - (2f * third)) / third);
    }

    private static (byte R, byte G, byte B) Lerp(
        (byte R, byte G, byte B) from,
        (byte R, byte G, byte B) to,
        float t)
    {
        return (
            (byte)Math.Round(from.R + ((to.R - from.R) * t)),
            (byte)Math.Round(from.G + ((to.G - from.G) * t)),
            (byte)Math.Round(from.B + ((to.B - from.B) * t)));
    }

    private static byte Multiply(byte channel, float shade) =>
        (byte)Math.Round(Math.Clamp(channel * shade, 0f, 255f));
}
