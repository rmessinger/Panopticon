using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Sampling;

namespace Panopticon.Geospatial.Generation;

internal sealed class ImageryChunkCache
{
    private const string FormatVersion = "imagery-png-v1";

    // Whole-span hashing overflows Int32 byte counts for large rasters, so samples are hashed in
    // bounded blocks. The digest equals the one-shot SHA-256 of the concatenated bytes.
    private const int HashBlockSamples = 1_048_576;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _directory;

    private readonly string _rasterSha256;

    public ImageryChunkCache(string directory, LocalMapGrid grid, GeospatialRaster<double> raster, SamplingOptions policy, int pixelsPerSample)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(raster);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelsPerSample);
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
        _rasterSha256 = HashSamples(raster.Samples.Span);
        Grid = grid;
        Raster = raster;
        Policy = policy;
        PixelsPerSample = pixelsPerSample;
    }

    private LocalMapGrid Grid { get; }

    private GeospatialRaster<double> Raster { get; }

    private SamplingOptions Policy { get; }

    private int PixelsPerSample { get; }

    public int HitCount { get; private set; }

    public int MissCount { get; private set; }

    public bool TryRead(int cx, int cy, out ImageryChunk? chunk, out SamplingStatsSnapshot? stats)
    {
        var key = ComputeKey(Grid, Raster, Policy, PixelsPerSample, _rasterSha256, cx, cy);
        var pngPath = Path.Combine(_directory, key + ".png");
        var metadataPath = Path.Combine(_directory, key + ".json");
        chunk = null;
        stats = null;

        try
        {
            if (!File.Exists(pngPath) || !File.Exists(metadataPath))
            {
                MissCount++;
                return false;
            }

            var png = File.ReadAllBytes(pngPath);
            var metadata = JsonSerializer.Deserialize<CacheMetadata>(File.ReadAllBytes(metadataPath), JsonOptions);

            if (metadata is null
                || metadata.Key != key
                || metadata.PngSha256Hex != Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant()
                || metadata.Stats is null
                || metadata.Stats.KernelCounts is null
                || metadata.Stats.KernelCounts.Length != Enum.GetValues<SampleKernel>().Length)
            {
                MissCount++;
                return false;
            }

            chunk = new ImageryChunk(cx, cy, checked(ChunkLayout.IntervalsPerChunk * PixelsPerSample), png);
            stats = metadata.Stats;
            HitCount++;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or OverflowException)
        {
            MissCount++;
            return false;
        }
    }

    public void Store(ImageryChunk chunk, SamplingStatsSnapshot stats)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(stats);
        var key = ComputeKey(Grid, Raster, Policy, PixelsPerSample, _rasterSha256, chunk.ChunkX, chunk.ChunkY);
        var pngPath = Path.Combine(_directory, key + ".png");
        var metadataPath = Path.Combine(_directory, key + ".json");
        var metadata = new CacheMetadata(key, chunk.PngSha256Hex, stats);
        WriteAtomically(pngPath, chunk.Png.ToArray());
        WriteAtomically(metadataPath, JsonSerializer.SerializeToUtf8Bytes(metadata, JsonOptions));
    }

    internal static string ComputeKey(
        LocalMapGrid grid,
        GeospatialRaster<double> raster,
        SamplingOptions policy,
        int pixelsPerSample,
        int cx,
        int cy)
    {
        var rasterSha = HashSamples(raster.Samples.Span);
        return ComputeKey(grid, raster, policy, pixelsPerSample, rasterSha, cx, cy);
    }

    internal static string HashSamples(ReadOnlySpan<double> samples)
    {
        return HashSamples(samples, HashBlockSamples);
    }

    internal static string HashSamples(ReadOnlySpan<double> samples, int blockSamples)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(blockSamples);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var remaining = samples;

        while (!remaining.IsEmpty)
        {
            var count = Math.Min(remaining.Length, blockSamples);
            hash.AppendData(MemoryMarshal.AsBytes(remaining[..count]));
            remaining = remaining[count..];
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string ComputeKey(
        LocalMapGrid grid,
        GeospatialRaster<double> raster,
        SamplingOptions policy,
        int pixelsPerSample,
        string rasterSha,
        int cx,
        int cy)
    {
        var transform = raster.Transform;
        var mapTransform = grid.Transform;
        var origin = mapTransform.OriginEastingNorthing;
        var policyKey = string.Join("|",
            policy.NoData,
            Number(policy.NoDataSearchRadiusMeters),
            Number(policy.NoDataConstantMeters),
            policy.Edge,
            Number(policy.EdgeConstantMeters),
            Number(policy.EdgeSearchRadiusMeters),
            policy.MaxFootprintCells);
        var content = string.Join("\n",
            FormatVersion,
            rasterSha,
            raster.Width.ToString(CultureInfo.InvariantCulture),
            raster.Height.ToString(CultureInfo.InvariantCulture),
            raster.BandCount.ToString(CultureInfo.InvariantCulture),
            raster.SampleFormat,
            raster.CoordinateSystem.ToString(),
            Number(transform.OriginX),
            Number(transform.ScaleX),
            Number(transform.RowOffsetX),
            Number(transform.OriginY),
            Number(transform.ColumnOffsetY),
            Number(transform.ScaleY),
            raster.HasNoData,
            Number(raster.NoData),
            mapTransform.ProjectedCoordinateSystem.ToString(),
            string.Join(";", mapTransform.SourceCoordinateSystems),
            mapTransform.VerticalDatum,
            Number(origin.X),
            Number(origin.Y),
            Number(mapTransform.MetersPerGameUnit),
            Number(mapTransform.VerticalOriginMeters),
            Number(mapTransform.VerticalExaggeration),
            grid.ChunksX.ToString(CultureInfo.InvariantCulture),
            grid.ChunksY.ToString(CultureInfo.InvariantCulture),
            pixelsPerSample.ToString(CultureInfo.InvariantCulture),
            policyKey,
            cx.ToString(CultureInfo.InvariantCulture),
            cy.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
    }

    private static string Number(double? value)
    {
        return value?.ToString("R", CultureInfo.InvariantCulture) ?? "null";
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private sealed record CacheMetadata(string Key, string PngSha256Hex, SamplingStatsSnapshot Stats);
}
