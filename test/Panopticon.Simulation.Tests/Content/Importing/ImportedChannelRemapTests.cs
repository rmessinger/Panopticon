using System;
using Panopticon.Content.Importing;
using Xunit;

namespace Panopticon.Tests.Content.Importing;

public sealed class ImportedChannelRemapTests
{
    // Z is reconstructed as (z + 1) / 2 x 255 to match the shader's 2 x value - 1 decode. A zero Z therefore
    // stores the midpoint 128, not 0; storing 0 would decode as Z = -1.

    [Fact]
    public void FlatNormalReconstructsUnitZ()
    {
        var texel = Texel(0, 128, 0, 128);

        Apply(ImportedChannelRemap.NormalXInAlphaYInGreen, texel);

        Assert.Equal(new byte[] { 128, 128, 255, 255 }, texel);
    }

    [Fact]
    public void XOnlyKeepsXInRedAndMidpointZInBlue()
    {
        var texel = Texel(0, 128, 0, 255);

        Apply(ImportedChannelRemap.NormalXInAlphaYInGreen, texel);

        Assert.Equal(255, texel[0]);
        Assert.Equal(128, texel[1]);
        Assert.Equal(128, texel[2]);
        Assert.Equal(255, texel[3]);
    }

    [Fact]
    public void YOnlyKeepsYInGreenAndMidpointZInBlue()
    {
        var texel = Texel(0, 255, 0, 128);

        Apply(ImportedChannelRemap.NormalXInAlphaYInGreen, texel);

        Assert.Equal(128, texel[0]);
        Assert.Equal(255, texel[1]);
        Assert.Equal(128, texel[2]);
        Assert.Equal(255, texel[3]);
    }

    [Fact]
    public void NegativeYClampsZToMidpointWithoutNaN()
    {
        var texel = Texel(0, 0, 0, 128);

        Apply(ImportedChannelRemap.NormalXInAlphaYInGreen, texel);

        Assert.Equal(128, texel[0]);
        Assert.Equal(0, texel[1]);
        Assert.Equal(128, texel[2]);
        Assert.Equal(255, texel[3]);
    }

    [Fact]
    public void NormalXInRedYInAlphaMovesYToGreenAndPassesBlueThrough()
    {
        // Blue 50 differs from the value reconstruction from R = 230 and A = 64 would give (about 169),
        // so this fails if Z is rebuilt instead of passed through.
        var texel = Texel(230, 0, 50, 64);

        Apply(ImportedChannelRemap.NormalXInRedYInAlpha, texel);

        Assert.Equal(new byte[] { 230, 64, 50, 255 }, texel);
    }

    [Fact]
    public void NormalXInRedYInAlphaKeepsTheYSign()
    {
        var positiveY = Texel(128, 0, 0, 200);
        var negativeY = Texel(128, 0, 0, 50);

        Apply(ImportedChannelRemap.NormalXInRedYInAlpha, positiveY);
        Apply(ImportedChannelRemap.NormalXInRedYInAlpha, negativeY);

        Assert.True(positiveY[1] > 128);
        Assert.True(negativeY[1] < 128);
    }

    [Fact]
    public void NormalXInRedYInAlphaKeepsBlueWhenXySquaredExceedsOne()
    {
        // x = 1 and y = 1 give x^2 + y^2 = 2 > 1; the stored blue 90 must still pass through unchanged.
        var texel = Texel(255, 0, 90, 255);

        Apply(ImportedChannelRemap.NormalXInRedYInAlpha, texel);

        Assert.Equal(new byte[] { 255, 255, 90, 255 }, texel);
    }

    [Fact]
    public void OcclusionFromAlphaCopiesAlphaIntoRedAndLeavesTheRestUnchanged()
    {
        var texel = Texel(10, 20, 30, 40);

        Apply(ImportedChannelRemap.OcclusionFromAlpha, texel);

        Assert.Equal(new byte[] { 40, 20, 30, 40 }, texel);
    }

    [Fact]
    public void NoneLeavesTexelsUnchanged()
    {
        var texel = Texel(1, 2, 3, 4);

        Apply(ImportedChannelRemap.None, texel);

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, texel);
    }

    [Fact]
    public void BufferSizeMismatchIsRejected()
    {
        var texel = new byte[7];

        Assert.Throws<ArgumentException>(() =>
            ImportedChannelRemapApplier.Apply(ImportedChannelRemap.OcclusionFromAlpha, texel, 2, 1));
    }

    private static byte[] Texel(byte r, byte g, byte b, byte a)
    {
        return new[] { r, g, b, a };
    }

    private static void Apply(ImportedChannelRemap remap, byte[] texel)
    {
        ImportedChannelRemapApplier.Apply(remap, texel, width: 1, height: 1);
    }
}
