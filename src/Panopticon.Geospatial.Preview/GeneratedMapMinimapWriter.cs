using System;
using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Grid;

namespace Panopticon.Geospatial.Preview;

/// <summary>
/// Builds the uncompressed 24-bit BGR TGA minimap for a generated package from its final chunks.
/// The image is sampled over the interchange lattice, so partial edge cores set the extent and
/// the aspect ratio. Chunks with imagery supply their pixels; chunks without imagery use a
/// deterministic material colour shaded by normalized height.
/// </summary>
internal static class GeneratedMapMinimapWriter
{
    private const int MaxDimension = 512;

    private const int TgaHeaderLength = 18;

    private const byte TgaUncompressedRgbImageType = 2;

    private const byte TgaBitsPerPixel = 24;

    private const int BytesPerPixel = 3;

    private const int ApronSamples = 2 * ChunkLayout.ApronSamplesPerSide;

    // Fallback colours, indexed by palette index modulo the length.
    private static readonly (byte Red, byte Green, byte Blue)[] FallbackPalette =
    [
        (96, 140, 72),
        (150, 118, 84),
        (128, 128, 128),
        (176, 158, 110),
        (88, 120, 150),
        (140, 96, 96),
        (120, 150, 120),
        (160, 130, 170),
    ];

    public static byte[] Build(int latticeWidth, int latticeHeight, int chunksX, int chunksY, IReadOnlyList<Chunk> chunks)
    {
        var (width, height) = Dimensions(latticeWidth, latticeHeight);
        var lookup = new Dictionary<(int X, int Y), Chunk>(chunks.Count);

        foreach (var chunk in chunks)
        {
            lookup[(chunk.Key.Cx, chunk.Key.Cy)] = chunk;
        }

        var layout = new LatticeLayout(latticeWidth, latticeHeight, chunksX, chunksY, lookup);
        var range = layout.HeightRange();
        var bytes = new byte[TgaHeaderLength + (width * height * BytesPerPixel)];
        WriteHeader(bytes, width, height);
        var offset = TgaHeaderLength;

        // TGA rows are stored bottom-up with ImageDescriptor 0, so file row 0 is the southern lattice row.
        for (var fileRow = 0; fileRow < height; fileRow++)
        {
            var latticeY = SampleIndex(fileRow, height, latticeHeight);

            for (var column = 0; column < width; column++)
            {
                var latticeX = SampleIndex(column, width, latticeWidth);
                var color = layout.PixelAt(latticeX, latticeY, range);

                bytes[offset] = color.Blue;
                bytes[offset + 1] = color.Green;
                bytes[offset + 2] = color.Red;
                offset += BytesPerPixel;
            }
        }

        return bytes;
    }

    private static (int Width, int Height) Dimensions(int latticeWidth, int latticeHeight)
    {
        var longest = Math.Max(latticeWidth, latticeHeight);

        if (longest <= MaxDimension)
        {
            return (latticeWidth, latticeHeight);
        }

        return (
            Math.Max(1, (int)((long)latticeWidth * MaxDimension / longest)),
            Math.Max(1, (int)((long)latticeHeight * MaxDimension / longest)));
    }

    // Center-of-pixel sampling; at native size this maps each output index to the same lattice index.
    private static int SampleIndex(int index, int outputSize, int latticeSize)
    {
        var sample = (int)((((2L * index) + 1) * latticeSize) / (2L * outputSize));

        return Math.Min(sample, latticeSize - 1);
    }

    private static void WriteHeader(byte[] bytes, int width, int height)
    {
        bytes[2] = TgaUncompressedRgbImageType;
        bytes[12] = (byte)(width & 0xFF);
        bytes[13] = (byte)((width >> 8) & 0xFF);
        bytes[14] = (byte)(height & 0xFF);
        bytes[15] = (byte)((height >> 8) & 0xFF);
        bytes[16] = TgaBitsPerPixel;
    }

    private readonly struct LatticeLayout
    {
        private readonly int _latticeWidth;
        private readonly int _latticeHeight;
        private readonly int _chunksX;
        private readonly int _chunksY;
        private readonly IReadOnlyDictionary<(int X, int Y), Chunk> _chunks;

        public LatticeLayout(int latticeWidth, int latticeHeight, int chunksX, int chunksY, IReadOnlyDictionary<(int X, int Y), Chunk> chunks)
        {
            _latticeWidth = latticeWidth;
            _latticeHeight = latticeHeight;
            _chunksX = chunksX;
            _chunksY = chunksY;
            _chunks = chunks;
        }

        // Stored height rows and columns carry one apron sample on each side; core points are trimmed on partial edges.
        public (float Min, float Max) HeightRange()
        {
            var min = float.PositiveInfinity;
            var max = float.NegativeInfinity;

            foreach (var chunk in _chunks.Values)
            {
                var coreWidth = CoreWidth(chunk.Key.Cx);
                var coreHeight = CoreHeight(chunk.Key.Cy);
                var stride = coreWidth + ApronSamples;

                for (var row = 1; row <= coreHeight; row++)
                {
                    for (var column = 1; column <= coreWidth; column++)
                    {
                        var value = chunk.Heights.Samples[(row * stride) + column];
                        min = Math.Min(min, value);
                        max = Math.Max(max, value);
                    }
                }
            }

            return (min, max);
        }

        public (byte Red, byte Green, byte Blue) PixelAt(int latticeX, int latticeY, (float Min, float Max) range)
        {
            // The last chunk owns the final lattice point at its local index 128.
            var chunkX = Math.Min(latticeX / ChunkLayout.IntervalsPerChunk, _chunksX - 1);
            var chunkY = Math.Min(latticeY / ChunkLayout.IntervalsPerChunk, _chunksY - 1);
            var localX = latticeX - (chunkX * ChunkLayout.IntervalsPerChunk);
            var localY = latticeY - (chunkY * ChunkLayout.IntervalsPerChunk);
            var chunk = _chunks[(chunkX, chunkY)];

            if (chunk.Imagery is { } imagery)
            {
                // Imagery rows run north first, so local Y 128 is the top row.
                var pixelsPerAxis = imagery.Width;
                var column = Math.Min(pixelsPerAxis - 1, localX * pixelsPerAxis / ChunkLayout.IntervalsPerChunk);
                var row = Math.Min(pixelsPerAxis - 1, (ChunkLayout.IntervalsPerChunk - localY) * pixelsPerAxis / ChunkLayout.IntervalsPerChunk);
                var index = ((row * pixelsPerAxis) + column) * 4;

                return (imagery.Rgba[index], imagery.Rgba[index + 1], imagery.Rgba[index + 2]);
            }

            var coreWidth = CoreWidth(chunkX);
            var materialIndex = chunk.Materials is { } materials
                ? materials.Indices[(localY * coreWidth) + localX]
                : (byte)0;
            var baseColor = FallbackPalette[materialIndex % FallbackPalette.Length];
            var span = range.Max - range.Min;
            var normalized = span > 0f
                ? (chunk.Heights.Samples[((localY + 1) * (coreWidth + ApronSamples)) + localX + 1] - range.Min) / span
                : 0.5f;
            var shade = 0.5f + (0.5f * normalized);

            return (
                (byte)Math.Round(baseColor.Red * shade),
                (byte)Math.Round(baseColor.Green * shade),
                (byte)Math.Round(baseColor.Blue * shade));
        }

        private int CoreWidth(int chunkX) =>
            Math.Min(ChunkLayout.PointsPerChunkAxis, _latticeWidth - (chunkX * ChunkLayout.IntervalsPerChunk));

        private int CoreHeight(int chunkY) =>
            Math.Min(ChunkLayout.PointsPerChunkAxis, _latticeHeight - (chunkY * ChunkLayout.IntervalsPerChunk));
    }
}
