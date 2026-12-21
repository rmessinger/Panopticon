using System;
using System.IO;
using System.Text;
using Panopticon.Data.Dds;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Data.Dds;

public class DdsFileTests
{
    private readonly ITestOutputHelper _output;

    public DdsFileTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void CanReadDdsTextures()
    {
        InstalledFilesTestData.ReadFiles(".dds", _output, entry =>
        {
            if (!DdsFile.IsDdsFile(entry))
            {
                return;
            }

            var ddsFile = DdsFile.FromFileSystemEntry(entry);

            Assert.True(ddsFile.MipMaps.Length > 0);
        });
    }

    [Theory]
    [InlineData(71, DdsImageFormat.Bc1, false)]
    [InlineData(72, DdsImageFormat.Bc1, true)]
    [InlineData(77, DdsImageFormat.Bc3, false)]
    [InlineData(78, DdsImageFormat.Bc3, true)]
    [InlineData(98, DdsImageFormat.Bc7, false)]
    [InlineData(99, DdsImageFormat.Bc7, true)]
    public void ReadsDx10Formats(uint dxgi, DdsImageFormat expectedFormat, bool expectedSrgb)
    {
        var bytes = SyntheticDdsBuilder.Build(8, 8, FourCc("DX10"), new byte[64], 1, dxgi, miscFlags2: 3);
        using var stream = new MemoryStream(bytes);
        var file = DdsFile.FromStream(stream);
        Assert.Equal(expectedFormat, file.ImageFormat);
        Assert.Equal(expectedSrgb, file.IsSrgb);
        Assert.Equal(3u, file.AlphaMode);
    }

    [Fact]
    public void RejectsUnsupportedDxgiWithValue()
    {
        var bytes = SyntheticDdsBuilder.Build(4, 4, FourCc("DX10"), new byte[8], 1, 74);
        using var stream = new MemoryStream(bytes);
        var exception = Assert.Throws<NotSupportedException>(() => DdsFile.FromStream(stream));
        Assert.Contains("74", exception.Message);
    }

    [Theory]
    [InlineData(0, 1, "0")]
    [InlineData(3, 2, "2")]
    public void RejectsUnsupportedDimensionOrArray(uint dimension, uint arraySize, string expected)
    {
        var bytes = SyntheticDdsBuilder.Build(4, 4, FourCc("DX10"), new byte[8], 1, 71, dimension, arraySize);
        using var stream = new MemoryStream(bytes);
        var exception = Assert.Throws<NotSupportedException>(() => DdsFile.FromStream(stream));
        Assert.Contains(expected, exception.Message);
    }

    [Fact]
    public void ReadsBc7MipSizes()
    {
        var bytes = SyntheticDdsBuilder.Build(8, 8, FourCc("DX10"), new byte[80], 2, 98);
        using var stream = new MemoryStream(bytes);
        var file = DdsFile.FromStream(stream);
        Assert.Equal(2u, file.MipMapCount);
        Assert.Equal(8u, file.MipMaps[0].Width);
        Assert.Equal(8u, file.MipMaps[0].Height);
        Assert.Equal(4u, file.MipMaps[1].Width);
        Assert.Equal(4u, file.MipMaps[1].Height);
    }

    private static uint FourCc(string value)
    {
        return BitConverter.ToUInt32(Encoding.ASCII.GetBytes(value));
    }
}
