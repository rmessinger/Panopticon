#nullable enable

using System;
using System.Numerics;
using System.Threading.Tasks;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Bakes the faction tint into a base colour texture. Rule source: game shader fragments,
/// <c>fx__variantstandardfragments.hlsl</c> lines 87 to 96 and <c>fx__variantcommon.hlsl</c>, extracted from the
/// checked-in game data:
/// <code>
/// mask = tex(colour_mask).rgb                       (linear; alpha unused)
/// c = lerp(c, F0*c, mask.r*blend.x)
/// c = lerp(c, F1*c, mask.g*blend.y)
/// c = lerp(c, F2*c, mask.b*blend.z)                 (applied in sequence; F are linear faction colours)
/// </code>
/// Each step is componentwise, so each colour channel is lerped with its own faction channel. Base colour and mask
/// are decoded from sRGB to linear through <see cref="Shogun2ColourSpace"/> tables, and the result is encoded back
/// to sRGB. Base alpha is copied unchanged. The mask is sampled at the base colour's texel; a mask of different size
/// is sampled nearest-neighbour.
/// </summary>
/// <remarks>
/// Rows run in parallel blocks. Each pixel is written once into the destination, so no intermediate float image is
/// allocated. <see cref="BakeTga"/> writes the uncompressed 32-bit TGA that <c>ImportedImageDecoder</c> reads, which
/// avoids a PNG encode; the RGBA form exists for tests and reference comparisons.
/// </remarks>
internal static class Shogun2TintBaker
{
    /// <summary>Rows per parallel work item.</summary>
    private const int RowsPerBlock = 64;

    /// <summary>Size of the uncompressed TGA header written by <see cref="CreateTgaBuffer"/>.</summary>
    public const int TgaHeaderSize = 18;

    /// <summary>
    /// Bakes one RGBA8 base colour image. <paramref name="blend"/> holds the per-slot weights; the blend is
    /// <c>(1,1,1)</c> when the part has no <c>faction_col</c> parameter (assumption, see
    /// <c>VmpfPartImporter.ResolveBlend</c>).
    /// </summary>
    /// <returns>Baked RGBA8 pixels, same size as the base image.</returns>
    public static byte[] Bake(
        byte[] baseRgba,
        int width,
        int height,
        byte[] maskRgba,
        int maskWidth,
        int maskHeight,
        Shogun2FactionColours colours,
        Vector3 blend)
    {
        Validate(baseRgba, width, height, maskRgba, maskWidth, maskHeight, colours);
        var output = new byte[width * height * 4];
        BakeCore(baseRgba, width, height, maskRgba, maskWidth, maskHeight, colours, blend, output, 0, bgraBottomUp: false);
        return output;
    }

    /// <summary>Allocates an uncompressed 32-bit TGA file of the given size with its header written.</summary>
    public static byte[] CreateTgaBuffer(int width, int height)
    {
        var file = new byte[TgaHeaderSize + width * height * 4];
        file[2] = 2; // uncompressed truecolour
        WriteUInt16(file, 12, width);
        WriteUInt16(file, 14, height);
        file[16] = 32; // bits per pixel
        file[17] = 0x08; // 8 alpha bits, bottom-left origin
        return file;
    }

    /// <summary>
    /// Fills a buffer from <see cref="CreateTgaBuffer"/> with the baked pixels in TGA layout: BGRA, rows bottom-up.
    /// </summary>
    public static void BakeTga(
        byte[] tgaFile,
        byte[] baseRgba,
        int width,
        int height,
        byte[] maskRgba,
        int maskWidth,
        int maskHeight,
        Shogun2FactionColours colours,
        Vector3 blend)
    {
        Validate(baseRgba, width, height, maskRgba, maskWidth, maskHeight, colours);
        if (tgaFile.Length != TgaHeaderSize + width * height * 4)
        {
            throw new ArgumentException("TGA buffer does not match the base image size.", nameof(tgaFile));
        }

        BakeCore(baseRgba, width, height, maskRgba, maskWidth, maskHeight, colours, blend, tgaFile, TgaHeaderSize, bgraBottomUp: true);
    }

    /// <summary>Linear R, G, B of an sRGB triple.</summary>
    internal static float[] Linear(Shogun2ColourTriple triple)
    {
        return
        [
            Shogun2ColourSpace.SrgbByteToLinear(triple.R),
            Shogun2ColourSpace.SrgbByteToLinear(triple.G),
            Shogun2ColourSpace.SrgbByteToLinear(triple.B),
        ];
    }

    private static void BakeCore(
        byte[] baseRgba,
        int width,
        int height,
        byte[] maskRgba,
        int maskWidth,
        int maskHeight,
        Shogun2FactionColours colours,
        Vector3 blend,
        byte[] destination,
        int destinationOffset,
        bool bgraBottomUp)
    {
        var faction0 = Linear(colours.Colour0);
        var faction1 = Linear(colours.Colour1);
        var faction2 = Linear(colours.Colour2);
        var maskColumns = new int[width];
        for (var x = 0; x < width; x++)
        {
            maskColumns[x] = maskWidth == width ? x : (int)((long)x * maskWidth / width);
        }

        var blocks = (height + RowsPerBlock - 1) / RowsPerBlock;
        Parallel.For(0, blocks, block =>
        {
            var yEnd = Math.Min(height, (block + 1) * RowsPerBlock);
            for (var y = block * RowsPerBlock; y < yEnd; y++)
            {
                var maskY = maskHeight == height ? y : (int)((long)y * maskHeight / height);
                var maskRow = maskY * maskWidth;
                var sourceRow = y * width * 4;
                var destinationRow = destinationOffset + (bgraBottomUp ? height - 1 - y : y) * width * 4;
                for (var x = 0; x < width; x++)
                {
                    var maskPixel = (maskRow + maskColumns[x]) * 4;
                    var weight0 = Shogun2ColourSpace.SrgbByteToLinear(maskRgba[maskPixel]) * blend.X;
                    var weight1 = Shogun2ColourSpace.SrgbByteToLinear(maskRgba[maskPixel + 1]) * blend.Y;
                    var weight2 = Shogun2ColourSpace.SrgbByteToLinear(maskRgba[maskPixel + 2]) * blend.Z;

                    var source = sourceRow + x * 4;
                    var target = destinationRow + x * 4;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var c = Shogun2ColourSpace.SrgbByteToLinear(baseRgba[source + channel]);
                        c = Lerp(c, faction0[channel] * c, weight0);
                        c = Lerp(c, faction1[channel] * c, weight1);
                        c = Lerp(c, faction2[channel] * c, weight2);
                        // TGA stores B, G, R; the RGBA form keeps the channel order.
                        var slot = bgraBottomUp ? 2 - channel : channel;
                        destination[target + slot] = Shogun2ColourSpace.LinearToSrgbByte(c);
                    }

                    destination[target + 3] = baseRgba[source + 3];
                }
            }
        });
    }

    private static void Validate(
        byte[] baseRgba,
        int width,
        int height,
        byte[] maskRgba,
        int maskWidth,
        int maskHeight,
        Shogun2FactionColours colours)
    {
        ArgumentNullException.ThrowIfNull(baseRgba);
        ArgumentNullException.ThrowIfNull(maskRgba);
        ArgumentNullException.ThrowIfNull(colours);
        if (width <= 0 || height <= 0 || maskWidth <= 0 || maskHeight <= 0)
        {
            throw new ArgumentException("Tint bake images must have positive dimensions.");
        }

        if (baseRgba.Length != width * height * 4 || maskRgba.Length != maskWidth * maskHeight * 4)
        {
            throw new ArgumentException("Tint bake pixel data does not match its dimensions.");
        }
    }

    private static float Lerp(float from, float to, float amount)
    {
        return from + (to - from) * amount;
    }

    private static void WriteUInt16(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
    }
}
