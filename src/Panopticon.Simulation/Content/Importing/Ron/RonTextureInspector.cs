#nullable enable

using System;
using System.IO;
using System.Text;
using Panopticon.Data.Tga;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Decoded Rise of Nations texture: dimensions, RGBA with alpha preserved (one byte per
/// channel, top-down row order as produced by <see cref="TgaFile"/>) and the number of texels
/// whose alpha is below 255. The caller emits the <c>alpha_policy_provisional</c> diagnostic
/// from <see cref="NonOpaqueTexelCount"/> and binds the normalized virtual texture path.
/// </summary>
/// <param name="Width">Texture width in texels.</param>
/// <param name="Height">Texture height in texels.</param>
/// <param name="Rgba">Width × Height × 4 bytes, row-major top-down, channels R, G, B, A.</param>
/// <param name="NonOpaqueTexelCount">Number of texels with alpha below 255.</param>
internal sealed record RonTextureInspection(
    int Width,
    int Height,
    byte[] Rgba,
    int NonOpaqueTexelCount);

/// <summary>
/// Standalone Rise of Nations texture inspection for importer integration (C14b). Decodes one
/// TGA stream through the existing <see cref="TgaFile"/> decoder with alpha preserved and
/// reports the dimensions plus the count of texels with alpha below 255. It owns no BH3 state
/// and keeps the decoder unchanged.
/// </summary>
/// <remarks>
/// <para>
/// Orientation and pixel formats the decoder cannot faithfully reproduce are rejected with
/// <see cref="NotSupportedException"/> carrying a stable reason constant: top-left or
/// right-to-left origin (the decoder assumes bottom-up, left-to-right), colour maps, and
/// grayscale with claimed alpha bits (the decoder writes alpha 255 there, which would destroy
/// the stored alpha). Plain grayscale without alpha bits decodes faithfully and is accepted.
/// </para>
/// <para>
/// Malformed or truncated input fails with <see cref="InvalidDataException"/> rather than
/// hanging or silently returning partial data. RLE packets are pre-scanned for bounds and
/// exact pixel coverage before decoding, and the decode read is guarded against reaching the
/// stream end early. Trailing bytes after complete pixel data are allowed, because genuine
/// TGA 2.0 footers follow the pixel data.
/// </para>
/// </remarks>
internal static class RonTextureInspector
{
    /// <summary>Descriptor marks a top-left origin; the decoder assumes bottom-up.</summary>
    public const string OriginTopLeftReason = "tga_origin_top_left";

    /// <summary>Descriptor marks a right-to-left origin; the decoder assumes left-to-right.</summary>
    public const string OriginRightToLeftReason = "tga_origin_right_to_left";

    /// <summary>The file carries a colour map; palettized data is not supported.</summary>
    public const string ColorMapReason = "tga_color_map";

    /// <summary>Grayscale with claimed alpha bits; the decoder cannot preserve that alpha.</summary>
    public const string GrayscaleAlphaReason = "tga_grayscale_alpha_unsupported";

    /// <summary>The image type is outside the supported uncompressed and RLE truecolor set.</summary>
    public const string ImageTypeReason = "tga_image_type_unsupported";

    /// <summary>The pixel size is outside the supported 8, 24, and 32 bit set.</summary>
    public const string PixelSizeReason = "tga_pixel_size_unsupported";

    /// <summary>Dimensions are zero, negative, or exceed the supported decoded size.</summary>
    public const string DimensionsReason = "tga_invalid_dimensions";

    /// <summary>An RLE packet is truncated, out of bounds, or overruns the pixel total.</summary>
    public const string RleMalformedReason = "tga_rle_malformed";

    /// <summary>The stream ends before the header or uncompressed pixel data is complete.</summary>
    public const string TruncatedReason = "tga_truncated";

    /// <summary>
    /// Decodes the TGA stream and reports dimensions, preserved RGBA, and the count of texels
    /// with alpha below 255. Throws <see cref="NotSupportedException"/> for unsupported
    /// orientation or format (with the matching reason constant in the message) and
    /// <see cref="InvalidDataException"/> for malformed or truncated input.
    /// </summary>
    public static RonTextureInspection Inspect(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);

        if (buffered.Length < 18)
        {
            throw new InvalidDataException($"Rise of Nations texture is shorter than a TGA header ({TruncatedReason}).");
        }

        buffered.Position = 0;

        // The id extent must be validated before parsing: TgaHeader.Parse would otherwise hit
        // the stream end while reading the id string instead of failing with a stable reason.
        var idLength = buffered.GetBuffer()[0];
        if (18 + idLength > buffered.Length)
        {
            throw new InvalidDataException($"Rise of Nations texture header claims more id bytes than the stream holds ({TruncatedReason}).");
        }

        TgaHeader header;
        using (var reader = new BinaryReader(buffered, Encoding.ASCII, leaveOpen: true))
        {
            header = TgaHeader.Parse(reader);
        }

        if (header.Width <= 0 || header.Height <= 0)
        {
            throw new InvalidDataException($"Rise of Nations texture has non-positive dimensions {header.Width}x{header.Height} ({DimensionsReason}).");
        }

        if (header.HasColorMap)
        {
            throw new NotSupportedException($"Rise of Nations texture uses a colour map ({ColorMapReason}).");
        }

        if (header.ImageType is not (TgaImageType.UncompressedRgb or TgaImageType.RunLengthEncodedRgb or TgaImageType.UncompressedBlackAndWhite))
        {
            throw new NotSupportedException($"Rise of Nations texture has an unsupported image type {header.ImageType} ({ImageTypeReason}).");
        }

        if ((header.ImageDescriptor & 0b0010_0000) != 0)
        {
            throw new NotSupportedException($"Rise of Nations texture has a top-left origin; the decoder assumes bottom-up ({OriginTopLeftReason}).");
        }

        if ((header.ImageDescriptor & 0b0001_0000) != 0)
        {
            throw new NotSupportedException($"Rise of Nations texture has a right-to-left origin; the decoder assumes left-to-right ({OriginRightToLeftReason}).");
        }

        var bytesPerPixel = header.ImagePixelSize / 8;
        if (header.ImageType == TgaImageType.UncompressedBlackAndWhite)
        {
            if (header.ImagePixelSize != 8)
            {
                throw new NotSupportedException($"Rise of Nations grayscale texture has an unsupported pixel size {header.ImagePixelSize} ({PixelSizeReason}).");
            }

            if ((header.ImageDescriptor & 0b0000_1111) != 0)
            {
                throw new NotSupportedException($"Rise of Nations grayscale texture claims alpha bits the decoder cannot preserve ({GrayscaleAlphaReason}).");
            }
        }
        else if (header.ImagePixelSize is not (24 or 32))
        {
            throw new NotSupportedException($"Rise of Nations texture has an unsupported pixel size {header.ImagePixelSize} ({PixelSizeReason}).");
        }

        var expectedDataLength = (long)header.Width * header.Height * bytesPerPixel;
        if (expectedDataLength > int.MaxValue)
        {
            throw new InvalidDataException($"Rise of Nations texture dimensions {header.Width}x{header.Height} exceed the supported decoded size ({DimensionsReason}).");
        }

        if (header.ImageType == TgaImageType.RunLengthEncodedRgb)
        {
            ValidateRunLengthEncodedPackets(buffered.GetBuffer(), (int)buffered.Length, header, bytesPerPixel);
        }

        buffered.Position = 0;
        using var guarded = new StrictEofStream(buffered);
        var tga = TgaFile.FromStream(guarded);
        var rgba = TgaFile.ConvertPixelsToRgba8(tga);

        var nonOpaqueTexels = 0;
        for (var i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] < 255)
            {
                nonOpaqueTexels++;
            }
        }

        return new RonTextureInspection(header.Width, header.Height, rgba, nonOpaqueTexels);
    }

    /// <summary>
    /// Pre-scan of RLE packet headers: every packet's bytes must lie within the stream and the
    /// packets must cover exactly Width × Height pixels. Without this the decoder would pad
    /// truncated run packets with partial bytes, or fail an overrun with an unclear error.
    /// </summary>
    private static void ValidateRunLengthEncodedPackets(byte[] buffer, int length, TgaHeader header, int bytesPerPixel)
    {
        var totalPixels = header.Width * header.Height;
        var index = 18 + header.IdLength;
        var decodedPixels = 0;

        while (decodedPixels < totalPixels)
        {
            if (index >= length)
            {
                throw new InvalidDataException($"Rise of Nations texture ends before its RLE packets cover {totalPixels} pixels ({RleMalformedReason}).");
            }

            var packet = buffer[index++];
            var pixelCount = (packet & 0b0111_1111) + 1;

            if ((packet & 0b1000_0000) == 0)
            {
                if (index + pixelCount * bytesPerPixel > length)
                {
                    throw new InvalidDataException($"Rise of Nations texture has a truncated RLE raw packet for {pixelCount} pixels ({RleMalformedReason}).");
                }

                index += pixelCount * bytesPerPixel;
            }
            else
            {
                if (index + bytesPerPixel > length)
                {
                    throw new InvalidDataException($"Rise of Nations texture has a truncated RLE run packet ({RleMalformedReason}).");
                }

                index += bytesPerPixel;
            }

            decodedPixels += pixelCount;
        }

        if (decodedPixels > totalPixels)
        {
            throw new InvalidDataException($"Rise of Nations texture RLE packets cover {decodedPixels} pixels but the header declares {totalPixels} ({RleMalformedReason}).");
        }
    }

    /// <summary>
    /// Read guard over the buffered texture bytes: a decode read that reaches the stream end
    /// before the requested bytes are available means truncated pixel data. Trailing bytes
    /// after complete pixel data are never read, so TGA 2.0 footers stay untouched.
    /// </summary>
    private sealed class StrictEofStream : Stream
    {
        private readonly MemoryStream _inner;

        public StrictEofStream(MemoryStream inner)
        {
            ArgumentNullException.ThrowIfNull(inner);
            _inner = inner;
        }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            if (read < count && _inner.Position >= _inner.Length)
            {
                throw new InvalidDataException($"Rise of Nations texture ends before its pixel data is complete ({TruncatedReason}).");
            }

            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            return _inner.Seek(offset, origin);
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
