#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Loaders;
using Panopticon.Data.Dds;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// A soldier's gloss map read as the faction mask. <see cref="Alpha"/> holds one byte per texel when the map was read,
/// and <see cref="Reason"/> names why it was not: <c>missing</c>, <c>not BC3</c>, or <c>undecodable</c>.
/// </summary>
internal sealed record WarscapeFactionMask(string Path, byte[]? Alpha, int Width, int Height, string? Reason)
{
    /// <summary>True when the map was read and at least one texel has non-zero alpha.</summary>
    public bool HasWeight => Alpha is not null && Array.Exists(Alpha, value => value != 0);
}

/// <summary>
/// Bakes the EMPIRE faction colour into a soldier's diffuse texture. Rule source: the shipped <c>weighted.fx</c>, measured
/// on the install. Diffuse is decoded from sRGB to linear, the gloss alpha is the weight as stored (linear, not decoded),
/// and:
/// <code>
/// fc = pow(uniform / 255, 2.2)           (per channel; the faction's uniform colour)
/// out = lerp(c, fc * c, w), w = gloss.a / 255
/// out is encoded back to sRGB; diffuse alpha is copied unchanged.
/// </code>
/// The gloss sample is taken at the diffuse texel, nearest-neighbour when the sizes differ. This is not the SHOGUN 2
/// rule in <see cref="Shogun2TintBaker"/>, which blends a mask per faction slot; the two share only the TGA writer.
/// </summary>
/// <remarks>
/// One instance per composer. Each gloss map is read once and each (diffuse, gloss, faction) bake happens once; the
/// results are reused across the parts and models of that composer.
/// </remarks>
internal sealed class WarscapeFactionTintBaker
{
    /// <summary>MIME type of the baked TGA, as the embedded image source names it.</summary>
    public const string TgaMime = "image/x-tga";

    private const int BytesPerPixel = 4;

    private readonly FileSystem _fileSystem;
    private readonly Dictionary<string, WarscapeFactionMask> _masks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _baked = new(StringComparer.Ordinal);

    public WarscapeFactionTintBaker(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
    }

    /// <summary>Bakes performed by this instance (one per distinct diffuse, gloss, and faction).</summary>
    public int Bakes => _baked.Count;

    /// <summary>The gloss map at <paramref name="glossPath"/>, read once. Never throws for a bad map; see <see cref="WarscapeFactionMask.Reason"/>.</summary>
    public WarscapeFactionMask Mask(string glossPath)
    {
        ArgumentNullException.ThrowIfNull(glossPath);

        if (_masks.TryGetValue(glossPath, out var cached))
        {
            return cached;
        }

        var mask = ReadMask(glossPath);
        _masks[glossPath] = mask;
        return mask;
    }

    /// <summary>
    /// The TGA file of the diffuse at <paramref name="diffusePath"/> tinted by <paramref name="colour"/> through
    /// <paramref name="mask"/>. The mask must have been read (<see cref="WarscapeFactionMask.Alpha"/> not null).
    /// </summary>
    public byte[] Tga(string diffusePath, WarscapeFactionMask mask, EmpireFactionColour colour)
    {
        ArgumentNullException.ThrowIfNull(diffusePath);
        ArgumentNullException.ThrowIfNull(mask);
        ArgumentNullException.ThrowIfNull(colour);
        if (mask.Alpha is null)
        {
            throw new ArgumentException("The gloss map was not read.", nameof(mask));
        }

        var key = string.Join(
            "|",
            diffusePath,
            mask.Path,
            colour.Faction,
            colour.R.ToString("R", CultureInfo.InvariantCulture),
            colour.G.ToString("R", CultureInfo.InvariantCulture),
            colour.B.ToString("R", CultureInfo.InvariantCulture));
        if (_baked.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var diffuse = ImportedImageDecoder.Decode(ImportedImageSource.CreateVirtualPath(diffusePath), _fileSystem);
        var rgba = BakeRgba(
            diffuse.RgbaPixels.ToArray(),
            diffuse.Width,
            diffuse.Height,
            mask.Alpha,
            mask.Width,
            mask.Height,
            colour.Linear);

        var tga = Shogun2TintBaker.CreateTgaBuffer(diffuse.Width, diffuse.Height);
        for (var y = 0; y < diffuse.Height; y++)
        {
            // TGA rows are stored bottom-up in BGRA order.
            var source = y * diffuse.Width * BytesPerPixel;
            var target = Shogun2TintBaker.TgaHeaderSize + (diffuse.Height - 1 - y) * diffuse.Width * BytesPerPixel;
            for (var x = 0; x < diffuse.Width; x++)
            {
                var from = source + x * BytesPerPixel;
                var to = target + x * BytesPerPixel;
                tga[to] = rgba[from + 2];
                tga[to + 1] = rgba[from + 1];
                tga[to + 2] = rgba[from];
                tga[to + 3] = rgba[from + 3];
            }
        }

        _baked[key] = tga;
        return tga;
    }

    /// <summary>
    /// The baked RGBA8 pixels of one diffuse image. <paramref name="linearFaction"/> is <c>fc</c>, already linear. The
    /// weight of each texel is its alpha byte divided by 255, not sRGB decoded. A weight of 0 returns the diffuse colour
    /// bytes unchanged.
    /// </summary>
    internal static byte[] BakeRgba(
        byte[] diffuse,
        int width,
        int height,
        byte[] alpha,
        int alphaWidth,
        int alphaHeight,
        Vector3 linearFaction)
    {
        ArgumentNullException.ThrowIfNull(diffuse);
        ArgumentNullException.ThrowIfNull(alpha);
        if (width <= 0 || height <= 0 || alphaWidth <= 0 || alphaHeight <= 0)
        {
            throw new ArgumentException("Tint bake images must have positive dimensions.");
        }

        if (diffuse.Length != width * height * BytesPerPixel || alpha.Length != alphaWidth * alphaHeight)
        {
            throw new ArgumentException("Tint bake pixel data does not match its dimensions.");
        }

        var factionChannels = new[] { linearFaction.X, linearFaction.Y, linearFaction.Z };
        var output = new byte[diffuse.Length];
        for (var y = 0; y < height; y++)
        {
            var alphaY = alphaHeight == height ? y : (int)((long)y * alphaHeight / height);
            for (var x = 0; x < width; x++)
            {
                var alphaX = alphaWidth == width ? x : (int)((long)x * alphaWidth / width);
                var weight = alpha[alphaY * alphaWidth + alphaX] / 255f;
                var pixel = (y * width + x) * BytesPerPixel;
                for (var channel = 0; channel < 3; channel++)
                {
                    if (weight == 0f)
                    {
                        output[pixel + channel] = diffuse[pixel + channel];
                        continue;
                    }

                    var c = Shogun2ColourSpace.SrgbByteToLinear(diffuse[pixel + channel]);
                    var tinted = factionChannels[channel] * c;
                    var blended = c + (tinted - c) * weight;
                    output[pixel + channel] = Shogun2ColourSpace.LinearToSrgbByte(blended);
                }

                output[pixel + 3] = diffuse[pixel + 3];
            }
        }

        return output;
    }

    private static bool IsReadFailure(Exception exception)
    {
        return exception is InvalidDataException
            or NotSupportedException
            or IOException
            or ArgumentException
            or IndexOutOfRangeException
            or OverflowException;
    }

    private WarscapeFactionMask ReadMask(string path)
    {
        var entry = _fileSystem.GetFile(path);
        if (entry is null)
        {
            return new WarscapeFactionMask(path, null, 0, 0, "missing");
        }

        DdsFile dds;
        try
        {
            using var stream = entry.Open();
            dds = DdsFile.FromStream(stream);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            return new WarscapeFactionMask(path, null, 0, 0, "undecodable");
        }

        if (dds.ImageFormat != DdsImageFormat.Bc3)
        {
            return new WarscapeFactionMask(path, null, 0, 0, $"not BC3 ({dds.ImageFormat})");
        }

        DecodedImportedImage image;
        try
        {
            image = ImportedImageDecoder.Decode(ImportedImageSource.CreateVirtualPath(path), _fileSystem);
        }
        catch (Exception exception) when (IsReadFailure(exception))
        {
            return new WarscapeFactionMask(path, null, 0, 0, "undecodable");
        }

        var rgba = image.RgbaPixels.Span;
        var alpha = new byte[image.Width * image.Height];
        for (var texel = 0; texel < alpha.Length; texel++)
        {
            alpha[texel] = rgba[texel * BytesPerPixel + 3];
        }

        return new WarscapeFactionMask(path, alpha, image.Width, image.Height, null);
    }
}
