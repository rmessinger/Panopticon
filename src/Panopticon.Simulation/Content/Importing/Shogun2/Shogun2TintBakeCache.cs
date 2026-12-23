#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Panopticon.Content.Loaders;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// A baked base colour: an uncompressed TGA file for an embedded image source, the baked size, whether the mask was
/// resampled to the base size, and the phase times in milliseconds.
/// </summary>
internal sealed record Shogun2TintBakeResult(
    byte[] ImageBytes,
    int Width,
    int Height,
    bool MaskResampled,
    double DecodeMs,
    double BakeMs,
    double EncodeMs)
{
    public double TotalMs => DecodeMs + BakeMs + EncodeMs;
}

/// <summary>One bake performed by a cache: the base colour path, the atlas size, and the phase times.</summary>
internal sealed record Shogun2TintBakeRecord(string BasePath, int Width, int Height, double DecodeMs, double BakeMs, double EncodeMs);

/// <summary>
/// Bakes and reuses tinted base colour textures. The key is the base path, mask path, faction triples, and blend, so a
/// texture shared by several parts or mesh imports bakes once per (stem, triples, blend). Decoding uses
/// <see cref="ImportedImageDecoder"/>, the DDS path of the imported-texture pipeline. Each image is decoded once per
/// bake. The baked result is an uncompressed TGA, the cheapest encoding the decoder reads back.
/// </summary>
internal sealed class Shogun2TintBakeCache
{
    private readonly Dictionary<string, Shogun2TintBakeResult> _baked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Bakes performed (one per distinct key).</summary>
    public int Bakes { get; private set; }

    /// <summary>Requests answered from the cache.</summary>
    public int Hits { get; private set; }

    /// <summary>Every bake, in order.</summary>
    public List<Shogun2TintBakeRecord> Records { get; } = [];

    /// <summary>Sum of the decode, bake, and encode times in milliseconds.</summary>
    public double TotalMs => Sum(r => r.DecodeMs + r.BakeMs + r.EncodeMs);

    public double TotalDecodeMs => Sum(r => r.DecodeMs);

    public double TotalBakeMs => Sum(r => r.BakeMs);

    public double TotalEncodeMs => Sum(r => r.EncodeMs);

    public double MaxDecodeMs => Max(r => r.DecodeMs);

    public double MaxBakeMs => Max(r => r.BakeMs);

    public double MaxEncodeMs => Max(r => r.EncodeMs);

    /// <summary>Largest single bake in milliseconds (decode, bake, and encode together).</summary>
    public double MaxTotalMs => Max(r => r.DecodeMs + r.BakeMs + r.EncodeMs);

    /// <summary>The bake with the most pixels, or null when nothing was baked.</summary>
    public Shogun2TintBakeRecord? Largest
    {
        get
        {
            Shogun2TintBakeRecord? largest = null;
            foreach (var record in Records)
            {
                if (largest is null || (long)record.Width * record.Height > (long)largest.Width * largest.Height)
                {
                    largest = record;
                }
            }

            return largest;
        }
    }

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

        var decodeStart = Stopwatch.GetTimestamp();
        var baseImage = ImportedImageDecoder.Decode(ImportedImageSource.CreateVirtualPath(basePath), context.FileSystem);
        var maskImage = ImportedImageDecoder.Decode(ImportedImageSource.CreateVirtualPath(maskPath), context.FileSystem);
        var basePixels = PixelArray(baseImage.RgbaPixels);
        var maskPixels = PixelArray(maskImage.RgbaPixels);
        var decodeMs = Stopwatch.GetElapsedTime(decodeStart).TotalMilliseconds;

        var encodeStart = Stopwatch.GetTimestamp();
        var tga = Shogun2TintBaker.CreateTgaBuffer(baseImage.Width, baseImage.Height);
        var allocateMs = Stopwatch.GetElapsedTime(encodeStart).TotalMilliseconds;

        var bakeStart = Stopwatch.GetTimestamp();
        Shogun2TintBaker.BakeTga(
            tga,
            basePixels,
            baseImage.Width,
            baseImage.Height,
            maskPixels,
            maskImage.Width,
            maskImage.Height,
            colours,
            blend);
        var bakeMs = Stopwatch.GetElapsedTime(bakeStart).TotalMilliseconds;

        var result = new Shogun2TintBakeResult(
            tga,
            baseImage.Width,
            baseImage.Height,
            maskImage.Width != baseImage.Width || maskImage.Height != baseImage.Height,
            decodeMs,
            bakeMs,
            allocateMs);
        _baked[key] = result;
        Bakes++;
        Records.Add(new Shogun2TintBakeRecord(basePath, result.Width, result.Height, decodeMs, bakeMs, allocateMs));
        return result;
    }

    /// <summary>The decoded RGBA array without a copy when the decoder kept one; a copy otherwise.</summary>
    private static byte[] PixelArray(ReadOnlyMemory<byte> pixels)
    {
        return MemoryMarshal.TryGetArray(pixels, out var segment) && segment.Offset == 0 && segment.Count == pixels.Length
            ? segment.Array!
            : pixels.ToArray();
    }

    private double Sum(Func<Shogun2TintBakeRecord, double> select)
    {
        var total = 0.0;
        foreach (var record in Records)
        {
            total += select(record);
        }

        return total;
    }

    private double Max(Func<Shogun2TintBakeRecord, double> select)
    {
        var max = 0.0;
        foreach (var record in Records)
        {
            max = Math.Max(max, select(record));
        }

        return max;
    }
}
