#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using Panopticon.Data.Dds;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>One decoded RGBA8 texture: dimensions plus tightly packed pixels.</summary>
/// <param name="Width">Pixel width, at least 1.</param>
/// <param name="Height">Pixel height, at least 1.</param>
/// <param name="RgbaPixels">Width * Height * 4 bytes, row-major top-down RGBA.</param>
internal sealed record LegendsDecodedTexture(int Width, int Height, byte[] RgbaPixels);

/// <summary>DDS header classification shared by <see cref="Decode"/> and the normal map decision.</summary>
internal enum LegendsTextureHeader
{
    /// <summary>DXT block payload the shared decoder handles.</summary>
    Compressed,

    /// <summary>Uncompressed 32-bit layout only <see cref="Decode"/> handles.</summary>
    Uncompressed32,

    /// <summary>Valid header, format nothing can decode.</summary>
    Unsupported,

    /// <summary>Payload too short or without the DDS magic.</summary>
    Malformed,
}

/// <summary>
/// Rise of Legends texture loading: unit textures are DDS payloads stored as .tga, detected by
/// the "DDS " magic, never by extension. DXT1/DXT3/DXT5 (and DX10 Bc7) decode through the shared
/// block decoder; uncompressed 32-bit DDS decodes here from the DDS_PIXELFORMAT masks, which the
/// shared decoder does not handle and which stays unmodified. Anything else is unsupported.
/// The team color composite follows the game's compiled unitdot3teamcolor pixel shader:
/// out = lerp(diffuse.rgb, teamColorMap.r * teamColor, teamColorMap.a), so the mask is the
/// team map's alpha and the shade its red, baked into an opaque PNG at import because C3 has
/// no team color input.
/// </summary>
internal static class RiseOfLegendsTextures
{
    public const string TextureMissingReason = "texture_missing";
    public const string TextureUnsupportedReason = "texture_unsupported";
    public const string TextureMalformedReason = "texture_malformed";
    public const string TeamColorMaskEmptyReason = "teamcolor_mask_empty";

    public const string DiffuseMapRole = "diffusemap";
    public const string NormalMapRole = "normalmap";
    public const string TeamColorMapRole = "teamcolormap";

    private const int DdsHeaderBytes = 128;
    private const uint Dxt1FourCc = 0x31545844; // "DXT1"
    private const uint Dxt3FourCc = 0x33545844; // "DXT3"
    private const uint Dxt5FourCc = 0x35545844; // "DXT5"
    private const uint RgbPixelFormatFlag = 0x40;

    private const int MaximumDimension = 1 << 15;

    /// <summary>
    /// Decodes one texture payload: the base mip as tightly packed RGBA8. Throws
    /// <see cref="NotSupportedException"/> for a non-DDS payload or an undecodable format, and
    /// <see cref="InvalidDataException"/> for a malformed or truncated one; counts stay bounded
    /// by the actual payload length.
    /// </summary>
    public static LegendsDecodedTexture Decode(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        var payload = buffered.ToArray();
        return ClassifyHeader(payload) switch
        {
            LegendsTextureHeader.Compressed => DecodeCompressed(payload),
            LegendsTextureHeader.Uncompressed32 => DecodeUncompressed(payload),
            LegendsTextureHeader.Malformed => throw new NotSupportedException("Rise of Legends texture is not a DDS payload."),
            _ => throw UnsupportedFormat(payload),
        };
    }

    /// <summary>
    /// Classifies the DDS header without decoding, on the same switch
    /// <see cref="Decode"/> applies, so callers can route per format before
    /// committing to a decode.
    /// </summary>
    public static LegendsTextureHeader ClassifyHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < DdsHeaderBytes || BinaryPrimitives.ReadUInt32LittleEndian(payload) != 0x20534444)
        {
            return LegendsTextureHeader.Malformed;
        }

        var fourCc = BinaryPrimitives.ReadUInt32LittleEndian(payload[84..]);
        if (fourCc is Dxt1FourCc or Dxt3FourCc or Dxt5FourCc)
        {
            return LegendsTextureHeader.Compressed;
        }

        var pixelFormatFlags = BinaryPrimitives.ReadUInt32LittleEndian(payload[80..]);
        var bitCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[88..]);
        return fourCc == 0 && (pixelFormatFlags & RgbPixelFormatFlag) != 0 && bitCount == 32
            ? LegendsTextureHeader.Uncompressed32
            : LegendsTextureHeader.Unsupported;
    }

    private static NotSupportedException UnsupportedFormat(byte[] payload)
    {
        var fourCc = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(84));
        var pixelFormatFlags = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(80));
        var bitCount = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(88));
        return new NotSupportedException(
            $"Rise of Legends texture FourCC {fourCc} with pixel format flags {pixelFormatFlags} and {bitCount} bits per pixel is not supported.");
    }

    /// <summary>
    /// Bakes the team color into the diffuse texels: out = lerp(diffuse.rgb,
    /// teamColorMap.r * teamColor, teamColorMap.a) per channel, output alpha 255. The team map is
    /// nearest-sampled when its size differs. The result must be embedded, not bound by path.
    /// </summary>
    public static byte[] CompositeTeamColor(
        LegendsDecodedTexture diffuse,
        LegendsDecodedTexture teamColorMap,
        Vector3 teamColor)
    {
        ValidateTeamColor(teamColor);

        var output = new byte[diffuse.RgbaPixels.Length];
        for (var y = 0; y < diffuse.Height; y++)
        {
            var teamY = Math.Min(teamColorMap.Height - 1, y * teamColorMap.Height / diffuse.Height);
            for (var x = 0; x < diffuse.Width; x++)
            {
                var teamX = Math.Min(teamColorMap.Width - 1, x * teamColorMap.Width / diffuse.Width);
                var teamIndex = (teamY * teamColorMap.Width) + teamX;
                var alpha = teamColorMap.RgbaPixels[(teamIndex * 4) + 3] / 255f;
                var shade = teamColorMap.RgbaPixels[teamIndex * 4] / 255f;
                var diffuseIndex = ((y * diffuse.Width) + x) * 4;
                output[diffuseIndex + 3] = 255;
                for (var channel = 0; channel < 3; channel++)
                {
                    var diffuseValue = diffuse.RgbaPixels[diffuseIndex + channel] / 255f;
                    var teamValue = shade * GetChannel(ref teamColor, channel);
                    var blended = diffuseValue + ((teamValue - diffuseValue) * alpha);
                    output[diffuseIndex + channel] = (byte)MathF.Round(Math.Clamp(blended * 255f, 0f, 255f));
                }
            }
        }

        return output;
    }

    /// <summary>True when every texel of the team map carries alpha 0: no texel takes the shade.</summary>
    public static bool TeamColorMaskIsEmpty(LegendsDecodedTexture teamColorMap)
    {
        for (var i = 3; i < teamColorMap.RgbaPixels.Length; i += 4)
        {
            if (teamColorMap.RgbaPixels[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Encodes RGBA8 pixels as a PNG byte image for an embedded import source.</summary>
    public static byte[] EncodePng(int width, int height, byte[] rgbaPixels)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgbaPixels, width, height);
        using var encoded = new MemoryStream();
        image.SaveAsPng(encoded);
        return encoded.ToArray();
    }

    /// <summary>
    /// A truncated compressed payload can surface from the shared decoder as
    /// <see cref="IndexOutOfRangeException"/> or <see cref="EndOfStreamException"/>; both are
    /// wrapped as <see cref="InvalidDataException"/> so every decode failure stays in the two
    /// classified exception types the importer records.
    /// </summary>
    private static LegendsDecodedTexture DecodeCompressed(byte[] payload)
    {
        try
        {
            var dds = DdsFile.FromStream(new MemoryStream(payload));
            using var image = DdsBlockDecoder.DecodeBaseMip(dds);
            var pixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(pixels);
            return new LegendsDecodedTexture(image.Width, image.Height, pixels);
        }
        catch (Exception exception) when (exception is IndexOutOfRangeException or EndOfStreamException)
        {
            throw new InvalidDataException(
                "Rise of Legends compressed DDS payload is truncated or malformed.",
                exception);
        }
    }

    /// <summary>
    /// Uncompressed 32-bit DDS decode straight from the pixel format masks. The shared
    /// DdsFile/DdsBlockDecoder pair does not handle this layout, so the header is validated here:
    /// bounded dimensions and an exact base-mip length before any allocation.
    /// </summary>
    private static LegendsDecodedTexture DecodeUncompressed(byte[] payload)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(4)) != 124)
        {
            throw new InvalidDataException("Rise of Legends uncompressed DDS header size is not 124 bytes.");
        }

        var width = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(16));
        var height = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(12));
        if (width < 1 || height < 1 || width > MaximumDimension || height > MaximumDimension)
        {
            throw new InvalidDataException($"Rise of Legends uncompressed DDS declares {width}x{height} texels.");
        }

        var redMask = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(92));
        var greenMask = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(96));
        var blueMask = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(100));
        var alphaMask = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(104));
        if (redMask == 0 || greenMask == 0 || blueMask == 0
            || !IsContiguousMask(redMask) || !IsContiguousMask(greenMask) || !IsContiguousMask(blueMask)
            || (alphaMask != 0 && !IsContiguousMask(alphaMask)))
        {
            throw new NotSupportedException("Rise of Legends uncompressed DDS pixel format masks are not contiguous channels.");
        }

        int pixelCount = checked((int)width) * checked((int)height);
        int needed = DdsHeaderBytes + (pixelCount * 4);
        if (payload.Length < needed)
        {
            throw new InvalidDataException(
                $"Rise of Legends uncompressed DDS needs {needed} bytes for {width}x{height} texels but carries {payload.Length}.");
        }

        var pixels = new byte[pixelCount * 4];
        for (var i = 0; i < pixelCount; i++)
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(DdsHeaderBytes + (i * 4)));
            pixels[(i * 4) + 0] = DecodeChannel(value, redMask);
            pixels[(i * 4) + 1] = DecodeChannel(value, greenMask);
            pixels[(i * 4) + 2] = DecodeChannel(value, blueMask);
            pixels[(i * 4) + 3] = alphaMask == 0 ? (byte)255 : DecodeChannel(value, alphaMask);
        }

        return new LegendsDecodedTexture((int)width, (int)height, pixels);
    }

    private static bool IsContiguousMask(uint mask)
    {
        if (mask == 0)
        {
            return true;
        }

        var lowest = mask & (uint)-(int)mask;
        var contiguous = mask + lowest;
        return (contiguous & (contiguous - 1)) == 0;
    }

    private static byte DecodeChannel(uint value, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        var shift = 0;
        while (((mask >> shift) & 1) == 0)
        {
            shift++;
        }

        var bits = 0;
        while (shift + bits < 32 && ((mask >> (shift + bits)) & 1) != 0)
        {
            bits++;
        }

        var maximum = (1u << bits) - 1;
        var channel = (value >> shift) & maximum;
        return (byte)((channel * 255u + (maximum / 2u)) / maximum);
    }

    private static void ValidateTeamColor(Vector3 teamColor)
    {
        if (!IsFiniteUnit(teamColor.X) || !IsFiniteUnit(teamColor.Y) || !IsFiniteUnit(teamColor.Z))
        {
            throw new ArgumentException(
                $"Team color ({teamColor.X}, {teamColor.Y}, {teamColor.Z}) must be finite and within [0, 1].",
                nameof(teamColor));
        }
    }

    private static bool IsFiniteUnit(float value)
    {
        return float.IsFinite(value) && value >= 0f && value <= 1f;
    }

    private static float GetChannel(ref Vector3 vector, int channel)
    {
        return channel switch
        {
            0 => vector.X,
            1 => vector.Y,
            _ => vector.Z,
        };
    }
}
