using System;
using Panopticon.Content.Importing.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Bake maths of <see cref="Shogun2TintBaker"/> on in-memory pixels. Colours use the Takeda triples as stored in the
/// faction table shape: primary (195,0,0), secondary (120,0,0), tertiary (25,25,25).
/// </summary>
public sealed class Shogun2TintBakerTests
{
    private static readonly Shogun2FactionColours Takeda = new(
        "takeda",
        new Shogun2ColourTriple(195, 0, 0),
        new Shogun2ColourTriple(120, 0, 0),
        new Shogun2ColourTriple(25, 25, 25));

    private static readonly System.Numerics.Vector3 AllOn = System.Numerics.Vector3.One;

    [Fact]
    public void PureRedMaskAppliesThePrimaryColour()
    {
        var output = Bake(White(), Pixel(255, 0, 0), AllOn);

        Assert.Equal(new byte[] { 195, 0, 0, 255 }, output);
    }

    [Fact]
    public void PureGreenMaskAppliesTheSecondaryColour()
    {
        var output = Bake(White(), Pixel(0, 255, 0), AllOn);

        Assert.Equal(new byte[] { 120, 0, 0, 255 }, output);
    }

    [Fact]
    public void PureBlueMaskAppliesTheTertiaryColour()
    {
        var output = Bake(White(), Pixel(0, 0, 255), AllOn);

        Assert.Equal(new byte[] { 25, 25, 25, 255 }, output);
    }

    [Fact]
    public void MixedMaskAppliesTheStagesInSequence()
    {
        // Full red then full green on a white base: channel R is primary * secondary, G and B drop to zero
        // because the faction triples have zero green and blue.
        var output = Bake(White(), Pixel(255, 255, 0), AllOn);

        var expectedRed = ReferenceEncode(ReferenceDecode(195) * ReferenceDecode(120));
        Assert.InRange((int)output[0], expectedRed - 1, expectedRed + 1);
        Assert.Equal(0, output[1]);
        Assert.Equal(0, output[2]);
        Assert.Equal(255, output[3]);
    }

    [Fact]
    public void HalfWeightMaskBlendsHalfwayBetweenTheBaseAndTheStageResult()
    {
        // Mask red 128 decodes to linear 0.2159; the primary stage lerps white toward the faction colour by that weight.
        var weight = ReferenceDecode(128);
        var output = Bake(White(), Pixel(128, 0, 0), AllOn);

        var expectedRed = ReferenceEncode(1.0 + (ReferenceDecode(195) - 1.0) * weight);
        var expectedGreen = ReferenceEncode(1.0 + (0.0 - 1.0) * weight);
        Assert.InRange((int)output[0], expectedRed - 1, expectedRed + 1);
        Assert.InRange((int)output[1], expectedGreen - 1, expectedGreen + 1);
        Assert.InRange((int)output[2], expectedGreen - 1, expectedGreen + 1);
    }

    [Fact]
    public void BlendOffLeavesTheColourUnchanged()
    {
        var source = new byte[] { 200, 100, 50, 255 };

        var output = Bake(source, Pixel(255, 255, 255), System.Numerics.Vector3.Zero);

        Assert.Equal(source, output);
    }

    [Fact]
    public void BlendSelectsSlotsIndividually()
    {
        // Only the primary slot is on: a full mask in every channel gives the primary colour alone.
        var output = Bake(White(), Pixel(255, 255, 255), new System.Numerics.Vector3(1f, 0f, 0f));

        Assert.Equal(new byte[] { 195, 0, 0, 255 }, output);
    }

    [Fact]
    public void BaseAlphaIsPreserved()
    {
        var source = new byte[] { 255, 255, 255, 77 };

        var output = Bake(source, Pixel(255, 0, 0), AllOn);

        Assert.Equal(77, output[3]);
        Assert.Equal(195, output[0]);
    }

    [Fact]
    public void SmallerMaskIsSampledNearestNeighbour()
    {
        var base2x2 = new byte[] { 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255 };

        var output = Shogun2TintBaker.Bake(base2x2, 2, 2, Pixel(255, 0, 0), 1, 1, Takeda, AllOn);

        for (var pixel = 0; pixel < 4; pixel++)
        {
            Assert.Equal(new byte[] { 195, 0, 0, 255 }, output.AsSpan(pixel * 4, 4).ToArray());
        }
    }

    [Fact]
    public void MismatchedBufferLengthIsRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            Shogun2TintBaker.Bake(new byte[7], 1, 2, Pixel(0, 0, 0), 1, 1, Takeda, AllOn));
    }

    [Fact]
    public void SrgbToLinearMatchesTheStandardValue()
    {
        // sRGB 128 is 0.2158605 linear (IEC 61966-2-1).
        Assert.InRange(Shogun2ColourSpace.SrgbByteToLinear(128), 0.2158f - 1e-4f, 0.2158f + 1e-4f);
    }

    [Fact]
    public void SrgbToLinearAndBackIsExactForEveryByte()
    {
        for (var value = 0; value <= byte.MaxValue; value++)
        {
            var linear = Shogun2ColourSpace.SrgbByteToLinear((byte)value);
            Assert.Equal((byte)value, Shogun2ColourSpace.LinearToSrgbByte(linear));
        }
    }

    private static byte[] White()
    {
        return new byte[] { 255, 255, 255, 255 };
    }

    private static byte[] Pixel(byte r, byte g, byte b)
    {
        return new byte[] { r, g, b, 255 };
    }

    private static byte[] Bake(byte[] baseRgba, byte[] maskRgba, System.Numerics.Vector3 blend)
    {
        return Shogun2TintBaker.Bake(baseRgba, 1, 1, maskRgba, 1, 1, Takeda, blend);
    }

    private static double ReferenceDecode(int srgbByte)
    {
        var encoded = srgbByte / 255.0;
        return encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);
    }

    private static int ReferenceEncode(double linear)
    {
        var encoded = linear <= 0.0031308 ? 12.92 * linear : 1.055 * Math.Pow(linear, 1.0 / 2.4) - 0.055;
        return (int)Math.Round(encoded * 255.0);
    }
}
