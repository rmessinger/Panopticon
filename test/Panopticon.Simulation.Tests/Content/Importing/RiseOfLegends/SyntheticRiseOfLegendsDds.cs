#nullable enable

using System;
using System.Buffers.Binary;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Writes synthetic uncompressed 32-bit ARGB32 DDS payloads (stored as .tga
/// by the game, detected by magic never by extension). The pixel format uses
/// the common masks R 0x00FF0000, G 0x0000FF00, B 0x000000FF, A 0xFF000000,
/// so each pixel is one little endian u32 laid out B, G, R, A in bytes.
/// </summary>
internal static class SyntheticRiseOfLegendsDds
{
    public static byte[] UncompressedArgb32(int width, int height, ReadOnlySpan<(byte R, byte G, byte B, byte A)> pixels)
    {
        if (pixels.Length != width * height)
        {
            throw new ArgumentException($"Expected {width * height} pixels for {width}x{height}, got {pixels.Length}.");
        }

        var bytes = new byte[128 + (width * height * 4)];
        bytes[0] = (byte)'D';
        bytes[1] = (byte)'D';
        bytes[2] = (byte)'S';
        bytes[3] = (byte)' ';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 124); // header size
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0x1 | 0x2 | 0x4 | 0x1000); // caps, height, width, pixel format
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(20), (uint)(width * 4)); // pitch
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(76), 32); // pixel format size
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), 0x1 | 0x40); // alpha pixels, rgb
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(88), 32); // rgb bit count
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(92), 0x00FF0000); // red mask
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(96), 0x0000FF00); // green mask
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(100), 0x000000FF); // blue mask
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(104), 0xFF000000); // alpha mask

        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            var offset = 128 + (i * 4);
            bytes[offset] = pixel.B;
            bytes[offset + 1] = pixel.G;
            bytes[offset + 2] = pixel.R;
            bytes[offset + 3] = pixel.A;
        }

        return bytes;
    }

    public static byte[] DxtFiveMagic(int width, int height)
    {
        // Header-only DXT5 payload for tests that classify by signature without decoding.
        var bytes = UncompressedArgb32(4, 4, stackalloc (byte, byte, byte, byte)[16]);
        bytes[84] = (byte)'D';
        bytes[85] = (byte)'X';
        bytes[86] = (byte)'T';
        bytes[87] = (byte)'5';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), 0x4); // fourcc
        return bytes;
    }
}
