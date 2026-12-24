#nullable enable

using System;
using System.IO;
using System.Text;
using Panopticon.Content.Importing.Ron;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Install-free texture inspector tests over synthetic TGAs: exact RGBA preservation for
/// uncompressed BGRA and RLE raw plus repeat packets, non-opaque texel counting, and classified
/// rejections (orientation, colour map, grayscale alpha, unsupported formats, malformed or
/// truncated input) asserted against the stable reason constants rather than mere failure.
/// </summary>
public sealed class RonTextureInspectorTests
{
    [Fact]
    public void ReasonConstants_AreStable()
    {
        Assert.Equal("tga_origin_top_left", RonTextureInspector.OriginTopLeftReason);
        Assert.Equal("tga_origin_right_to_left", RonTextureInspector.OriginRightToLeftReason);
        Assert.Equal("tga_color_map", RonTextureInspector.ColorMapReason);
        Assert.Equal("tga_grayscale_alpha_unsupported", RonTextureInspector.GrayscaleAlphaReason);
        Assert.Equal("tga_image_type_unsupported", RonTextureInspector.ImageTypeReason);
        Assert.Equal("tga_pixel_size_unsupported", RonTextureInspector.PixelSizeReason);
        Assert.Equal("tga_invalid_dimensions", RonTextureInspector.DimensionsReason);
        Assert.Equal("tga_rle_malformed", RonTextureInspector.RleMalformedReason);
        Assert.Equal("tga_truncated", RonTextureInspector.TruncatedReason);
    }

    [Fact]
    public void UncompressedBgra32_PreservesExactRgbaIncludingNonOpaqueAlpha()
    {
        // Logical top-down pixels: (255,0,0,255) (0,255,0,254) / (0,0,255,0) (255,255,255,1).
        var tga = CreateTga(
            width: 2,
            height: 2,
            imageType: 2,
            pixelSize: 32,
            descriptor: 0x08,
            Bgra(0, 0, 255, 0), // Bottom row first: TGA stores bottom-up.
            Bgra(255, 255, 255, 1),
            Bgra(255, 0, 0, 255),
            Bgra(0, 255, 0, 254));

        var inspection = RonTextureInspector.Inspect(new MemoryStream(tga));

        Assert.Equal(2, inspection.Width);
        Assert.Equal(2, inspection.Height);
        Assert.Equal(
            new byte[]
            {
                255, 0, 0, 255,
                0, 255, 0, 254,
                0, 0, 255, 0,
                255, 255, 255, 1,
            },
            inspection.Rgba);
        Assert.Equal(3, inspection.NonOpaqueTexelCount);
    }

    [Fact]
    public void RunLengthEncoded_RawAndRepeatPackets_PreserveExactRgba()
    {
        // Bottom row via one raw packet, top row via one repeat packet of three pixels.
        var tga = CreateTga(
            width: 3,
            height: 2,
            imageType: 10,
            pixelSize: 32,
            descriptor: 0x08,
            RawPacket(Bgra(40, 50, 60, 255), Bgra(70, 80, 90, 0), Bgra(100, 110, 120, 128)),
            RunPacket(3, Bgra(10, 20, 30, 200)));

        var inspection = RonTextureInspector.Inspect(new MemoryStream(tga));

        Assert.Equal(3, inspection.Width);
        Assert.Equal(2, inspection.Height);
        Assert.Equal(
            new byte[]
            {
                10, 20, 30, 200,
                10, 20, 30, 200,
                10, 20, 30, 200,
                40, 50, 60, 255,
                70, 80, 90, 0,
                100, 110, 120, 128,
            },
            inspection.Rgba);
        Assert.Equal(5, inspection.NonOpaqueTexelCount);
    }

    [Theory]
    [InlineData(0b0010_0000, "tga_origin_top_left")]
    [InlineData(0b0001_0000, "tga_origin_right_to_left")]
    public void UnsupportedOrigin_IsRejectedWithStableReason(byte descriptorBits, string reason)
    {
        var tga = CreateTga(
            width: 1,
            height: 1,
            imageType: 2,
            pixelSize: 32,
            (byte)(0x08 | descriptorBits),
            Bgra(1, 2, 3, 255));

        var exception = Assert.Throws<NotSupportedException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ColorMapped_IsRejectedWithStableReason()
    {
        var tga = CreateTga(width: 2, height: 1, imageType: 2, pixelSize: 32, descriptor: 0, payload: [], colorMap: true);

        var exception = Assert.Throws<NotSupportedException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(RonTextureInspector.ColorMapReason, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GrayscaleWithAlphaBits_IsRejectedWithStableReason()
    {
        // The corpus's only such file is an 8-bit grayscale UI texture claiming 8 alpha bits.
        var tga = CreateTga(width: 2, height: 1, imageType: 3, pixelSize: 8, descriptor: 0x08, new byte[] { 10, 200 });

        var exception = Assert.Throws<NotSupportedException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(RonTextureInspector.GrayscaleAlphaReason, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GrayscaleWithoutAlphaBits_DecodesFaithfully()
    {
        var tga = CreateTga(width: 2, height: 1, imageType: 3, pixelSize: 8, descriptor: 0, new byte[] { 10, 200 });

        var inspection = RonTextureInspector.Inspect(new MemoryStream(tga));

        Assert.Equal(new byte[] { 10, 10, 10, 255, 200, 200, 200, 255 }, inspection.Rgba);
        Assert.Equal(0, inspection.NonOpaqueTexelCount);
    }

    [Fact]
    public void UncompressedBgr24_DecodesAsOpaqueRgba()
    {
        var tga = CreateTga(
            width: 2,
            height: 1,
            imageType: 2,
            pixelSize: 24,
            descriptor: 0,
            new byte[] { 3, 2, 1, 6, 5, 4 });

        var inspection = RonTextureInspector.Inspect(new MemoryStream(tga));

        Assert.Equal(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255 }, inspection.Rgba);
        Assert.Equal(0, inspection.NonOpaqueTexelCount);
    }

    [Theory]
    [InlineData(2, 16, 0)]
    [InlineData(3, 16, 0)]
    [InlineData(3, 24, 0)]
    public void UnsupportedPixelSize_IsRejectedWithStableReason(int imageType, int pixelSize, int descriptor)
    {
        var tga = CreateTga(width: 2, height: 1, imageType: (byte)imageType, pixelSize: (byte)pixelSize, descriptor: (byte)descriptor, new byte[] { 1, 2, 3, 4 });

        var exception = Assert.Throws<NotSupportedException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(RonTextureInspector.PixelSizeReason, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnsupportedImageType_IsRejectedWithStableReason()
    {
        var tga = CreateTga(width: 1, height: 1, imageType: 11, pixelSize: 8, descriptor: 0);

        var exception = Assert.Throws<NotSupportedException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(RonTextureInspector.ImageTypeReason, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    [InlineData(32767, 32767)]
    public void InvalidDimensions_AreRejectedWithStableReason(int width, int height)
    {
        var tga = CreateTga(width: width, height: height, imageType: 2, pixelSize: 32, descriptor: 0);

        var exception = Assert.Throws<InvalidDataException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(RonTextureInspector.DimensionsReason, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new byte[] { 0x81, 1, 2, 3 })] // Run packet for 2 pixels with only 3 of 4 bytes.
    [InlineData(new byte[] { 0x01, 1, 2, 3, 4, 5, 6, 7 })] // Raw packet for 2 pixels with only 7 of 8 bytes.
    [InlineData(new byte[] { 0x82, 1, 2, 3, 4 })] // Run packet for 3 pixels over a 2 pixel header.
    [InlineData(new byte[] { })] // No packets at all.
    public void MalformedRlePackets_AreRejectedWithoutHanging(byte[] payload)
    {
        var tga = CreateTga(width: 2, height: 1, imageType: 10, pixelSize: 32, descriptor: 0, payload);

        var exception = Assert.Throws<InvalidDataException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(RonTextureInspector.RleMalformedReason, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedUncompressedPayload_IsRejectedWithStableReason()
    {
        var tga = CreateTga(width: 2, height: 2, imageType: 2, pixelSize: 32, descriptor: 0, new byte[] { 1, 2, 3, 4, 5, 6 });

        var exception = Assert.Throws<InvalidDataException>(
            () => RonTextureInspector.Inspect(new MemoryStream(tga)));

        Assert.Contains(RonTextureInspector.TruncatedReason, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 })]
    [InlineData(new byte[] { 255, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 2, 0, 32, 0 })] // Id length 255 past a full header.
    public void TruncatedHeaderOrId_IsRejectedWithStableReason(byte[] bytes)
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => RonTextureInspector.Inspect(new MemoryStream(bytes)));

        Assert.Contains(RonTextureInspector.TruncatedReason, exception.Message, StringComparison.Ordinal);
    }

    private static byte[] Bgra(byte r, byte g, byte b, byte a)
    {
        return [b, g, r, a];
    }

    private static byte[] RawPacket(params byte[][] pixels)
    {
        var packet = new byte[1 + pixels.Length * 4];
        packet[0] = (byte)(pixels.Length - 1);
        var index = 1;
        foreach (var pixel in pixels)
        {
            Array.Copy(pixel, 0, packet, index, 4);
            index += 4;
        }

        return packet;
    }

    private static byte[] RunPacket(int count, byte[] bgra)
    {
        var packet = new byte[1 + 4];
        packet[0] = (byte)(0x80 | (count - 1));
        Array.Copy(bgra, 0, packet, 1, 4);
        return packet;
    }

    private static byte[] CreateTga(
        int width,
        int height,
        byte imageType,
        byte pixelSize,
        byte descriptor,
        byte[] payload,
        bool colorMap = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        WriteTgaHeader(writer, width, height, imageType, pixelSize, descriptor, colorMap);
        writer.Write(payload);

        return stream.ToArray();
    }

    private static byte[] CreateTga(
        int width,
        int height,
        byte imageType,
        byte pixelSize,
        byte descriptor,
        params byte[][] payloadParts)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        WriteTgaHeader(writer, width, height, imageType, pixelSize, descriptor, colorMap: false);

        foreach (var part in payloadParts)
        {
            writer.Write(part);
        }

        return stream.ToArray();
    }

    private static void WriteTgaHeader(
        BinaryWriter writer,
        int width,
        int height,
        byte imageType,
        byte pixelSize,
        byte descriptor,
        bool colorMap)
    {
        writer.Write((byte)0); // id length
        writer.Write(colorMap ? (byte)1 : (byte)0); // colour map type
        writer.Write(imageType);
        writer.Write((short)0); // colour map origin
        writer.Write((short)0); // colour map length
        writer.Write((byte)0); // colour map entry size
        writer.Write((short)0); // x origin
        writer.Write((short)0); // y origin
        writer.Write((short)width);
        writer.Write((short)height);
        writer.Write(pixelSize);
        writer.Write(descriptor);
    }
}
