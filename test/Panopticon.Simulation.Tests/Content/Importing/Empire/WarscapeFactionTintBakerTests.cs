using System.Numerics;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Data.Dds;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Synthetic checks of the EMPIRE faction bake and gloss-map reads. No install needed. The expected bytes are computed by
/// hand from the rule: decode the diffuse sRGB to linear, blend <c>lerp(c, fc * c, w)</c> with <c>w = alpha / 255</c>
/// (not decoded), encode to sRGB. Britain's uniform is (192, 22, 16). A pixel of (200, 100, 50, 77) gives, for
/// alpha 255, (151, 2, 0), and for alpha 128, (178, 71, 34). Both keep alpha 77.
/// </summary>
public sealed class WarscapeFactionTintBakerTests
{
    private const uint Dxt1FourCc = 0x31545844;
    private const string GlossPath = "unitmodels/euro_line_infantry_gloss_map.dds";

    private static readonly Vector3 Britain = new EmpireFactionColour("britain", 192f, 22f, 16f).Linear;
    private static readonly byte[] Pixel = [200, 100, 50, 77];

    [Fact]
    public void ZeroWeightReturnsTheDiffuseBytesExactly()
    {
        var baked = WarscapeFactionTintBaker.BakeRgba(Pixel, 1, 1, [0], 1, 1, Britain);

        Assert.Equal(new byte[] { 200, 100, 50, 77 }, baked);
    }

    [Fact]
    public void FullWeightGivesTheLinearTintEncodedBackToSrgbAndKeepsAlpha()
    {
        var baked = WarscapeFactionTintBaker.BakeRgba(Pixel, 1, 1, [255], 1, 1, Britain);

        Assert.Equal(new byte[] { 151, 2, 0, 77 }, baked);
    }

    [Fact]
    public void MiddleWeightBlendsLinearlyOverTheAlphaByte()
    {
        // Weight 128/255. Sampling the weight through sRGB decode would give about 0.216 instead, and a byte-space
        // blend would give different bytes; either would fail this test.
        var baked = WarscapeFactionTintBaker.BakeRgba(Pixel, 1, 1, [128], 1, 1, Britain);

        Assert.Equal(new byte[] { 178, 71, 34, 77 }, baked);
    }

    [Fact]
    public void SmallerMaskIsSampledNearestAtEachDiffuseTexel()
    {
        // Two diffuse texels, one mask texel at full weight: both texels take the full tint.
        var twoPixels = new byte[] { 200, 100, 50, 77, 200, 100, 50, 77 };

        var baked = WarscapeFactionTintBaker.BakeRgba(twoPixels, 2, 1, [255], 1, 1, Britain);

        Assert.Equal(new byte[] { 151, 2, 0, 77, 151, 2, 0, 77 }, baked);
    }

    [Fact]
    public void MaskWithNoNonZeroAlphaHasNoWeight()
    {
        var zero = new WarscapeFactionMask(GlossPath, [0, 0, 0, 0], 2, 2, null);
        var one = new WarscapeFactionMask(GlossPath, [0, 0, 1, 0], 2, 2, null);

        Assert.False(zero.HasWeight);
        Assert.True(one.HasWeight);
    }

    [Fact]
    public void MissingGlossMapIsNamedAsMissingAndNotRead()
    {
        var content = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        WarscapeFactionMask? mask = null;

        WarscapeTestHelpers.Mount(fileSystem => mask = new WarscapeFactionTintBaker(fileSystem).Mask(GlossPath), content);

        Assert.NotNull(mask);
        Assert.Equal("missing", mask!.Reason);
        Assert.Null(mask.Alpha);
        Assert.False(mask.HasWeight);
    }

    [Fact]
    public void UndecodableGlossMapIsNamedAsUndecodable()
    {
        var content = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        content.AddBinary(GlossPath);
        WarscapeFactionMask? mask = null;

        WarscapeTestHelpers.Mount(fileSystem => mask = new WarscapeFactionTintBaker(fileSystem).Mask(GlossPath), content);

        Assert.Equal("undecodable", mask!.Reason);
        Assert.Null(mask.Alpha);
    }

    [Fact]
    public void GlossMapThatIsNotBc3IsNamedAsNotBc3()
    {
        var content = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        content.AddBytes(GlossPath, SyntheticDdsBuilder.Build(4, 4, Dxt1FourCc, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        WarscapeFactionMask? mask = null;

        WarscapeTestHelpers.Mount(fileSystem => mask = new WarscapeFactionTintBaker(fileSystem).Mask(GlossPath), content);

        Assert.Equal("not BC3 (Bc1)", mask!.Reason);
        Assert.Null(mask.Alpha);
    }
}
