#nullable enable

using System;
using System.Numerics;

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
/// are decoded from sRGB to linear, and the result is encoded back to sRGB. Base alpha is copied unchanged.
/// The mask is sampled at the base colour's texel; a mask of different size is sampled nearest-neighbour.
/// </summary>
internal static class Shogun2TintBaker
{
    /// <summary>
    /// Bakes one RGBA8 base colour image. <paramref name="blend"/> holds the per-slot weights; the blend is
    /// <c>(1,1,1)</c> when the part has no <c>faction_col</c> parameter (assumption, see
    /// <c>VmpfPartImporter.ResolveBlend</c>).
    /// </summary>
    /// <returns>Baked RGBA8 pixels, same size as the base image.</returns>
    public static byte[] Bake(
        ReadOnlySpan<byte> baseRgba,
        int width,
        int height,
        ReadOnlySpan<byte> maskRgba,
        int maskWidth,
        int maskHeight,
        Shogun2FactionColours colours,
        Vector3 blend)
    {
        ArgumentNullException.ThrowIfNull(colours);
        if (width <= 0 || height <= 0 || maskWidth <= 0 || maskHeight <= 0)
        {
            throw new ArgumentException("Tint bake images must have positive dimensions.");
        }

        if (baseRgba.Length != width * height * 4 || maskRgba.Length != maskWidth * maskHeight * 4)
        {
            throw new ArgumentException("Tint bake pixel data does not match its dimensions.");
        }

        var faction0 = Linear(colours.Colour0);
        var faction1 = Linear(colours.Colour1);
        var faction2 = Linear(colours.Colour2);
        var output = new byte[baseRgba.Length];

        for (var y = 0; y < height; y++)
        {
            var maskY = maskHeight == height ? y : (int)((long)y * maskHeight / height);
            for (var x = 0; x < width; x++)
            {
                var maskX = maskWidth == width ? x : (int)((long)x * maskWidth / width);
                var pixel = (y * width + x) * 4;
                var maskPixel = (maskY * maskWidth + maskX) * 4;

                var weight0 = Shogun2ColourSpace.SrgbByteToLinear(maskRgba[maskPixel]) * blend.X;
                var weight1 = Shogun2ColourSpace.SrgbByteToLinear(maskRgba[maskPixel + 1]) * blend.Y;
                var weight2 = Shogun2ColourSpace.SrgbByteToLinear(maskRgba[maskPixel + 2]) * blend.Z;

                for (var channel = 0; channel < 3; channel++)
                {
                    var c = Shogun2ColourSpace.SrgbByteToLinear(baseRgba[pixel + channel]);
                    c = Lerp(c, faction0[channel] * c, weight0);
                    c = Lerp(c, faction1[channel] * c, weight1);
                    c = Lerp(c, faction2[channel] * c, weight2);
                    output[pixel + channel] = Shogun2ColourSpace.LinearToSrgbByte(c);
                }

                output[pixel + 3] = baseRgba[pixel + 3];
            }
        }

        return output;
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

    private static float Lerp(float from, float to, float amount)
    {
        return from + (to - from) * amount;
    }
}
