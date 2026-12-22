#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using Panopticon.Content.Loaders;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>A baked base colour: PNG bytes for an embedded image source, the baked size, whether the mask was
/// resampled to the base size, and the bake time (decode, bake, and encode).</summary>
internal sealed record Shogun2TintBakeResult(byte[] PngBytes, int Width, int Height, bool MaskResampled, double Milliseconds);

/// <summary>
/// Bakes and reuses tinted base colour textures. The key is the base path, mask path, faction triples, and blend, so a
/// texture shared by several parts or mesh imports bakes once per (stem, triples, blend). Decoding uses
/// <see cref="ImportedImageDecoder"/>, the DDS path of the imported-texture pipeline.
/// </summary>
internal sealed class Shogun2TintBakeCache
{
    private readonly Dictionary<string, Shogun2TintBakeResult> _baked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Bakes performed.</summary>
    public int Bakes { get; private set; }

    /// <summary>Requests answered from the cache.</summary>
    public int Hits { get; private set; }

    /// <summary>Sum of the bake times in milliseconds.</summary>
    public double TotalBakeMs { get; private set; }

    /// <summary>Longest single bake in milliseconds.</summary>
    public double MaxBakeMs { get; private set; }

    public Shogun2TintBakeResult GetOrBake(
        string basePath,
        string maskPath,
        Shogun2FactionColours colours,
        Vector3 blend,
        AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(basePath);
        ArgumentNullException.ThrowIfNull(maskPath);
        ArgumentNullException.ThrowIfNull(colours);
        ArgumentNullException.ThrowIfNull(context);

        var key = string.Join(
            "|",
            basePath,
            maskPath,
            colours.Key,
            blend.X.ToString("R", CultureInfo.InvariantCulture),
            blend.Y.ToString("R", CultureInfo.InvariantCulture),
            blend.Z.ToString("R", CultureInfo.InvariantCulture));
        if (_baked.TryGetValue(key, out var cached))
        {
            Hits++;
            return cached;
        }

        var started = Stopwatch.GetTimestamp();
        var baseImage = ImportedImageDecoder.Decode(ImportedImageSource.CreateVirtualPath(basePath), context.FileSystem);
        var maskImage = ImportedImageDecoder.Decode(ImportedImageSource.CreateVirtualPath(maskPath), context.FileSystem);
        var baked = Shogun2TintBaker.Bake(
            baseImage.RgbaPixels.Span,
            baseImage.Width,
            baseImage.Height,
            maskImage.RgbaPixels.Span,
            maskImage.Width,
            maskImage.Height,
            colours,
            blend);
        var png = EncodePng(baked, baseImage.Width, baseImage.Height);
        var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        var result = new Shogun2TintBakeResult(
            png,
            baseImage.Width,
            baseImage.Height,
            maskImage.Width != baseImage.Width || maskImage.Height != baseImage.Height,
            milliseconds);
        _baked[key] = result;
        Bakes++;
        TotalBakeMs += milliseconds;
        MaxBakeMs = Math.Max(MaxBakeMs, milliseconds);
        return result;
    }

    private static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.Save(stream, new PngEncoder { CompressionLevel = PngCompressionLevel.BestSpeed });
        return stream.ToArray();
    }
}
