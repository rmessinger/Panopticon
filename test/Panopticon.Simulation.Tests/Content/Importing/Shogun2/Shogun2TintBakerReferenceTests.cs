using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Loaders;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Compares the optimised tint bake (row-parallel, precomputed columns, TGA output) with a naive per-pixel reference on
/// seeded synthetic textures. The reference uses the same colour-space tables and the same float expressions in the
/// same order, so the outputs must match byte for byte. Synthetic data only; no game assets.
/// </summary>
public sealed class Shogun2TintBakerReferenceTests
{
    private static readonly Shogun2FactionColours Takeda = new(
        "takeda",
        new Shogun2ColourTriple(195, 0, 0),
        new Shogun2ColourTriple(120, 0, 0),
        new Shogun2ColourTriple(25, 25, 25));

    [Theory]
    [InlineData(5, 3, 3, 2)]
    [InlineData(4, 4, 8, 8)]
    [InlineData(3, 3, 3, 3)]
    [InlineData(70, 9, 33, 5)]
    public void OptimisedBakeMatchesTheReferenceByteForByte(int width, int height, int maskWidth, int maskHeight)
    {
        var random = new Random(7);
        var baseRgba = RandomBytes(random, width * height * 4);
        var maskRgba = RandomBytes(random, maskWidth * maskHeight * 4);
        var blend = new Vector3(0.7f, 1f, 0.3f);

        var optimised = Shogun2TintBaker.Bake(baseRgba, width, height, maskRgba, maskWidth, maskHeight, Takeda, blend);
        var reference = ReferenceBake(baseRgba, width, height, maskRgba, maskWidth, maskHeight, Takeda, blend);

        Assert.Equal(reference, optimised);
    }

    [Fact]
    public void TgaBakeDecodesBackToTheSameRgbaPixels()
    {
        const int width = 6;
        const int height = 5;
        var random = new Random(11);
        var baseRgba = RandomBytes(random, width * height * 4);
        var maskRgba = RandomBytes(random, 3 * 2 * 4);
        var blend = Vector3.One;

        var tga = Shogun2TintBaker.CreateTgaBuffer(width, height);
        Shogun2TintBaker.BakeTga(tga, baseRgba, width, height, maskRgba, 3, 2, Takeda, blend);
        var decoded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateEmbeddedBytes(tga, "image/x-tga", "tint-test"),
            new MemoryFileSystem());

        Assert.Equal(width, decoded.Width);
        Assert.Equal(height, decoded.Height);
        Assert.Equal(ReferenceBake(baseRgba, width, height, maskRgba, 3, 2, Takeda, blend), decoded.RgbaPixels.ToArray());
    }

    /// <summary>Straightforward per-pixel bake: nearest mask sampling, one lerp per slot, sRGB tables at both ends.</summary>
    private static byte[] ReferenceBake(
        byte[] baseRgba,
        int width,
        int height,
        byte[] maskRgba,
        int maskWidth,
        int maskHeight,
        Shogun2FactionColours colours,
        Vector3 blend)
    {
        var output = new byte[baseRgba.Length];
        var faction = new[]
        {
            Linear(colours.Colour0),
            Linear(colours.Colour1),
            Linear(colours.Colour2),
        };
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var mx = maskWidth == width ? x : (int)((long)x * maskWidth / width);
                var my = maskHeight == height ? y : (int)((long)y * maskHeight / height);
                var mi = (my * maskWidth + mx) * 4;
                var pi = (y * width + x) * 4;
                var weights = new[]
                {
                    Shogun2ColourSpace.SrgbByteToLinear(maskRgba[mi]) * blend.X,
                    Shogun2ColourSpace.SrgbByteToLinear(maskRgba[mi + 1]) * blend.Y,
                    Shogun2ColourSpace.SrgbByteToLinear(maskRgba[mi + 2]) * blend.Z,
                };
                for (var channel = 0; channel < 3; channel++)
                {
                    var c = Shogun2ColourSpace.SrgbByteToLinear(baseRgba[pi + channel]);
                    for (var slot = 0; slot < 3; slot++)
                    {
                        c = c + (faction[slot][channel] * c - c) * weights[slot];
                    }

                    output[pi + channel] = Shogun2ColourSpace.LinearToSrgbByte(c);
                }

                output[pi + 3] = baseRgba[pi + 3];
            }
        }

        return output;
    }

    private static float[] Linear(Shogun2ColourTriple triple)
    {
        return
        [
            Shogun2ColourSpace.SrgbByteToLinear(triple.R),
            Shogun2ColourSpace.SrgbByteToLinear(triple.G),
            Shogun2ColourSpace.SrgbByteToLinear(triple.B),
        ];
    }

    private static byte[] RandomBytes(Random random, int count)
    {
        var bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }
}
