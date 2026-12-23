using System;
using System.Collections.Generic;
using System.Diagnostics;
using Panopticon.Data.Dds;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

[Trait("Category", "Interactive")]
public sealed class Shogun2TextureTests
{
    private readonly ITestOutputHelper _output;

    public Shogun2TextureTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void DecodesHeadTextures()
    {
        Check(@"variantmodels\unitparts\japan\heads\ashigaru\tex\texture_basecolor.dds", 1152, DdsImageFormat.Bc7, true, 11);
        Check(@"variantmodels\unitparts\japan\heads\ashigaru\tex\texture_mra.dds", 1152, DdsImageFormat.Bc7, false, 11);
        Check(@"variantmodels\unitparts\japan\heads\ashigaru\tex\texture_normal.dds", 1152, DdsImageFormat.Bc3, false, 10);
        Check(@"variantmodels\unitparts\japan\heads\ashigaru\tex\texture_colour_mask.dds", 1152, DdsImageFormat.Bc1, false, 10, expectSingleBlackPixel: true);
    }

    [Shogun2Fact]
    public void DecodesArmstrongGunBaseColour()
    {
        Check(@"rigidmodels\artillery\textures\armstrong_gun\armstrong_gun_basecolor.dds", 2048, DdsImageFormat.Bc7, true, 12);
    }

    private void Check(
        string path,
        int expectedSize,
        DdsImageFormat format,
        bool srgb,
        uint mipCount,
        bool expectSingleBlackPixel = false)
    {
        var entry = Shogun2Install.CreateFileSystem().GetFile(path);
        Assert.NotNull(entry);
        var file = DdsFile.FromFileSystemEntry(entry!);
        Assert.Equal((uint)expectedSize, file.Header.Width);
        Assert.Equal((uint)expectedSize, file.Header.Height);
        Assert.Equal(format, file.ImageFormat);
        Assert.Equal(srgb, file.IsSrgb);
        Assert.Equal(mipCount, file.MipMapCount);

        var timer = Stopwatch.StartNew();
        using var image = DdsBlockDecoder.DecodeBaseMip(file);
        timer.Stop();
        var pixels = new HashSet<SixLabors.ImageSharp.PixelFormats.Rgba32>();
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                pixels.Add(image[x, y]);
            }
        }

        _output.WriteLine($"{path}: {timer.ElapsedMilliseconds} ms decode, {pixels.Count} distinct pixels");
        if (expectSingleBlackPixel)
        {
            var pixel = Assert.Single(pixels);
            Assert.Equal(new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 0, 0, 255), pixel);
        }
        else
        {
            Assert.True(pixels.Count > 1, $"{path} decoded to {pixels.Count} distinct pixels");
        }
    }
}
