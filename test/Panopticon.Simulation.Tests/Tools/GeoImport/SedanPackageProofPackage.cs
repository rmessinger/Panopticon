using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial.Grid;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Member inventory of a saved map package: a fact about the stored files and the interchange read back from them.</summary>
public sealed record MemberChanges(
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Changed,
    IReadOnlyList<string> ChangedGeneratedOnly,
    IReadOnlyList<string> ChangedRetained,
    IReadOnlyList<string> ChangedHeights,
    IReadOnlyList<string> ChangedOther);

/// <summary>One object placed on the map, read from the package's placed-object set.</summary>
public sealed record ObjectFact(string StableId, string TypeName, double X, double Y);

/// <summary>
/// One imagery sample compared with an expected colour. Channel deltas are sampled minus expected (signed).
/// Measures the bilinear sample of the stored pixels only, not the source orthophoto.
/// </summary>
public sealed record ImagerySample(string Name, int GlobalColumn, int GlobalRowFromSouth, int ChunkX, int ChunkY, int R, int G, int B, int ExpectedR, int ExpectedG, int ExpectedB, int DeltaR, int DeltaG, int DeltaB, bool Passed);

/// <summary>Returns the imagery layer of a chunk, or null when the package carries none for it.</summary>
public delegate ImageryLayer? SedanPackageProofImageryChunkLookup(int chunkX, int chunkY);

/// <summary>
/// Fingerprint of the generated fields of a package. Digests cover the stored bytes (materials, masks, imagery) or
/// the JSON text of the named fields; an absent layer digests as the empty string. Fields outside this list are not compared.
/// </summary>
public sealed record GeneratedFieldsFingerprint(
    int ChunkCount,
    int ChunksWithMaterials,
    int ChunksWithMasks,
    int ChunksWithImagery,
    int ImageryWidth,
    int ImageryHeight,
    long ImageryPixels,
    string MaterialsDigest,
    string MasksDigest,
    string ImageryDigest,
    string GeospatialTransformDigest,
    string LayoutScalars,
    string PaletteDigest,
    int PaletteCount,
    int? VectorFeatureCount,
    int? BuildingCount,
    int? BuildingMeshChunkCount,
    int? WaypointCount,
    string WaypointsDigest,
    string IdentityDigest,
    string ProvenanceDigest);

/// <summary>
/// Member inventory, imagery sampling, and generated-field fingerprints of a saved Sedan map package. Member
/// hashes cover every file under the package root; the fingerprint covers only the fields it names.
/// </summary>
public static class SedanPackageProofPackage
{
    /// <summary>Chunk materials, masks, imagery, vectors, and buildings: written only by retained-content saves.</summary>
    public static readonly string[] GeneratedOnlyPrefixes = ["layers/materials_", "layers/masks_", "layers/imagery_", "vectors/", "buildings/"];

    /// <summary>Prefix of per-chunk height members.</summary>
    public const string HeightsPrefix = "layers/heights_";

    /// <summary>Prefix of retained legacy sections.</summary>
    public const string RetainedPrefix = "retained/";

    /// <summary>Package manifest member name.</summary>
    public const string ManifestMember = MapPackageFormat.ManifestFileName;

    private const string HeightsSuffix = ".bin";

    /// <summary>SHA-256 (lowercase hex) of every file under <paramref name="packageRoot"/>, keyed by slash-separated relative path.</summary>
    public static IReadOnlyDictionary<string, string> HashMembers(string packageRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageRoot);

        if (!Directory.Exists(packageRoot))
        {
            throw new DirectoryNotFoundException($"The package root '{packageRoot}' does not exist.");
        }

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories))
        {
            var key = Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
            hashes[key] = SedanProofHashing.Sha256FileHex(file);
        }

        return hashes;
    }

    /// <summary>Keys starting with any of <paramref name="prefixes"/>, in ordinal ascending order.</summary>
    public static IReadOnlyList<string> KeysWithPrefix(IReadOnlyDictionary<string, string> hashes, params string[] prefixes)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        ArgumentNullException.ThrowIfNull(prefixes);

        return hashes.Keys
            .Where(key => prefixes.Any(prefix => HasPrefix(key, prefix)))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Compares two member inventories. Only keys present in both with different hashes count as changed.</summary>
    public static MemberChanges Classify(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var added = after.Keys
            .Where(key => !before.ContainsKey(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        var removed = before.Keys
            .Where(key => !after.ContainsKey(key))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
        var changed = before.Keys
            .Where(key => after.TryGetValue(key, out var afterHash) && !string.Equals(before[key], afterHash, StringComparison.Ordinal))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();

        var changedGeneratedOnly = changed.Where(IsGeneratedOnly).ToList();
        var changedRetained = changed.Where(key => HasPrefix(key, RetainedPrefix)).ToList();
        var changedHeights = changed.Where(key => HasPrefix(key, HeightsPrefix)).ToList();
        var changedOther = changed
            .Where(key => !IsGeneratedOnly(key) && !HasPrefix(key, RetainedPrefix) && !HasPrefix(key, HeightsPrefix))
            .ToList();

        return new MemberChanges(added, removed, changed, changedGeneratedOnly, changedRetained, changedHeights, changedOther);
    }

    /// <summary>The chunk containing a game position and every chunk within <paramref name="neighbourhoodChunks"/> of it in both directions.</summary>
    public static IReadOnlyList<(int Cx, int Cy)> ChunksNear(double gameX, double gameY, int neighbourhoodChunks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(neighbourhoodChunks);

        var centreX = (int)Math.Floor(gameX / ChunkLayout.ChunkSpanGameUnits);
        var centreY = (int)Math.Floor(gameY / ChunkLayout.ChunkSpanGameUnits);
        var chunks = new List<(int Cx, int Cy)>();

        for (var cy = centreY - neighbourhoodChunks; cy <= centreY + neighbourhoodChunks; cy++)
        {
            for (var cx = centreX - neighbourhoodChunks; cx <= centreX + neighbourhoodChunks; cx++)
            {
                chunks.Add((cx, cy));
            }
        }

        return chunks;
    }

    /// <summary>True when every changed height member parses as <c>layers/heights_{cx}_{cy}.bin</c> and names an allowed chunk; an unparseable key fails the check.</summary>
    public static bool HeightsChangesWithin(IReadOnlyList<string> changedHeights, IReadOnlyList<(int Cx, int Cy)> allowedChunks)
    {
        ArgumentNullException.ThrowIfNull(changedHeights);
        ArgumentNullException.ThrowIfNull(allowedChunks);

        foreach (var key in changedHeights)
        {
            if (!TryParseHeightsKey(key, out var chunk) || !allowedChunks.Contains(chunk))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Samples the imagery layer at a game position with bilinear interpolation over the four surrounding pixels.
    /// Pixel centres sit at half-pixel offsets; the stored image has north in row 0, so the layer row of a
    /// chunk-local south-counted row r is Height - 1 - r. Only the lower outer boundary (global index 0) clamps: the
    /// map extent is not part of this signature, so a neighbour past the last chunk throws as a missing chunk layer.
    /// </summary>
    public static ImagerySample SampleImagery(SedanPackageProofImageryChunkLookup lookup, string name, double gameX, double gameY, int imageryPixelsPerSample, int expectedR, int expectedG, int expectedB, int toleranceBytes)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageryPixelsPerSample);
        ArgumentOutOfRangeException.ThrowIfNegative(toleranceBytes);

        var pixelSpacing = ChunkLayout.SampleSpacingGameUnits / (double)imageryPixelsPerSample;
        var pixelsPerChunkAxis = ChunkLayout.IntervalsPerChunk * imageryPixelsPerSample;
        var column = Math.Max((gameX / pixelSpacing) - 0.5d, 0d);
        var row = Math.Max((gameY / pixelSpacing) - 0.5d, 0d);
        var column0 = (int)Math.Floor(column);
        var row0 = (int)Math.Floor(row);
        var column1 = column0 + 1;
        var row1 = row0 + 1;
        var weightColumn = column - column0;
        var weightRow = row - row0;

        var southWest = ReadPixel(lookup, column0, row0, pixelsPerChunkAxis);
        var southEast = ReadPixel(lookup, column1, row0, pixelsPerChunkAxis);
        var northWest = ReadPixel(lookup, column0, row1, pixelsPerChunkAxis);
        var northEast = ReadPixel(lookup, column1, row1, pixelsPerChunkAxis);

        var r = Combine(southWest.R, southEast.R, northWest.R, northEast.R, weightColumn, weightRow);
        var g = Combine(southWest.G, southEast.G, northWest.G, northEast.G, weightColumn, weightRow);
        var b = Combine(southWest.B, southEast.B, northWest.B, northEast.B, weightColumn, weightRow);

        var deltaR = r - expectedR;
        var deltaG = g - expectedG;
        var deltaB = b - expectedB;
        var passed = Math.Abs(deltaR) <= toleranceBytes && Math.Abs(deltaG) <= toleranceBytes && Math.Abs(deltaB) <= toleranceBytes;

        return new ImagerySample(
            name,
            column0,
            row0,
            column0 / pixelsPerChunkAxis,
            row0 / pixelsPerChunkAxis,
            r,
            g,
            b,
            expectedR,
            expectedG,
            expectedB,
            deltaR,
            deltaG,
            deltaB,
            passed);
    }

    /// <summary>
    /// Pixel extent of the imagery layers: width sums the widest layer of each distinct chunk column, height sums
    /// the tallest layer of each distinct chunk row, and pixels sums every layer's area. (0, 0, 0) when no chunk carries imagery.
    /// </summary>
    public static (int Width, int Height, int Pixels) ImageryExtent(IReadOnlyList<Chunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        var columnWidths = new Dictionary<int, int>();
        var rowHeights = new Dictionary<int, int>();
        var pixels = 0;

        foreach (var chunk in chunks)
        {
            if (chunk.Imagery is null)
            {
                continue;
            }

            var layer = chunk.Imagery;
            columnWidths[chunk.Key.Cx] = Math.Max(columnWidths.GetValueOrDefault(chunk.Key.Cx), layer.Width);
            rowHeights[chunk.Key.Cy] = Math.Max(rowHeights.GetValueOrDefault(chunk.Key.Cy), layer.Height);
            pixels += layer.Width * layer.Height;
        }

        return (columnWidths.Values.Sum(), rowHeights.Values.Sum(), pixels);
    }

    /// <summary>
    /// Fingerprints the generated fields of a package. Chunk layers are hashed in <see cref="ChunkKey"/> order (Cx, then Cy).
    /// Provenance is serialized to JSON; if that fails, its text is built from the source and feature facts instead.
    /// </summary>
    public static GeneratedFieldsFingerprint Fingerprint(MapInterchange package)
    {
        ArgumentNullException.ThrowIfNull(package);

        var layout = package.Layout;
        var chunks = layout.Chunks
            .OrderBy(chunk => chunk.Key.Cx)
            .ThenBy(chunk => chunk.Key.Cy)
            .ToList();
        var imagery = ImageryExtent(chunks);
        var waypoints = package.Waypoints?.Waypoints;

        return new GeneratedFieldsFingerprint(
            chunks.Count,
            chunks.Count(chunk => chunk.Materials is not null),
            chunks.Count(chunk => chunk.Masks is not null),
            chunks.Count(chunk => chunk.Imagery is not null),
            imagery.Width,
            imagery.Height,
            imagery.Pixels,
            BytesDigest(chunks.Select(chunk => chunk.Materials?.Indices).OfType<IReadOnlyList<byte>>()),
            BytesDigest(chunks.Select(chunk => chunk.Masks?.Flags).OfType<IReadOnlyList<byte>>()),
            BytesDigest(chunks.Select(chunk => chunk.Imagery?.Rgba).OfType<IReadOnlyList<byte>>()),
            Sha256Text(string.Join("\n", JsonSerializer.Serialize(layout.GeospatialTransform), JsonSerializer.Serialize(layout.NodataPolicy), JsonSerializer.Serialize(layout.SampleSpacing))),
            LayoutScalarsText(layout),
            Sha256Text(string.Join("\n", package.Blend.Palette.Select(entry => JsonSerializer.Serialize(entry)))),
            package.Blend.Palette.Count,
            package.VectorLayers?.Features.Count,
            package.Buildings?.Buildings.Count,
            package.Buildings?.MeshChunks.Count,
            waypoints?.Count,
            Sha256Text(string.Join("\n", (waypoints ?? Array.Empty<Waypoint>())
                .OrderBy(waypoint => waypoint.StableId, StringComparer.Ordinal)
                .Select(waypoint => $"{waypoint.StableId}|{waypoint.Name}|{Invariant(waypoint.X.Value)}|{Invariant(waypoint.Y.Value)}"))),
            Sha256Text(JsonSerializer.Serialize(package.Identity)),
            Sha256Text(ProvenanceText(package.Provenance)));
    }

    /// <summary>Placed objects of the package, ordered by stable ID; empty when the package carries no object set.</summary>
    public static IReadOnlyList<ObjectFact> ObjectFacts(MapInterchange package)
    {
        ArgumentNullException.ThrowIfNull(package);

        var objects = package.Objects;

        if (objects is null)
        {
            return [];
        }

        return objects.Objects
            .Select(placed => new ObjectFact(placed.StableId, placed.Type.Name, placed.X.Value, placed.Y.Value))
            .OrderBy(fact => fact.StableId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The facts whose type name matches <paramref name="typeName"/> exactly.</summary>
    public static IReadOnlyList<ObjectFact> ObjectsOfType(IReadOnlyList<ObjectFact> facts, string typeName)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(typeName);

        return facts.Where(fact => string.Equals(fact.TypeName, typeName, StringComparison.Ordinal)).ToList();
    }

    private static bool IsGeneratedOnly(string key)
    {
        return GeneratedOnlyPrefixes.Any(prefix => HasPrefix(key, prefix));
    }

    private static bool HasPrefix(string key, string prefix)
    {
        return key.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static bool TryParseHeightsKey(string key, out (int Cx, int Cy) chunk)
    {
        chunk = default;

        if (!HasPrefix(key, HeightsPrefix)
            || !key.EndsWith(HeightsSuffix, StringComparison.Ordinal)
            || key.Length < HeightsPrefix.Length + HeightsSuffix.Length)
        {
            return false;
        }

        var body = key.Substring(HeightsPrefix.Length, key.Length - HeightsPrefix.Length - HeightsSuffix.Length);
        var parts = body.Split('_');

        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cx)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cy))
        {
            return false;
        }

        chunk = (cx, cy);
        return true;
    }

    private static (int R, int G, int B) ReadPixel(SedanPackageProofImageryChunkLookup lookup, int globalColumn, int globalRowFromSouth, int pixelsPerChunkAxis)
    {
        var chunkX = globalColumn / pixelsPerChunkAxis;
        var chunkY = globalRowFromSouth / pixelsPerChunkAxis;
        var layer = lookup(chunkX, chunkY);

        if (layer is null)
        {
            throw new InvalidOperationException($"The imagery layer of chunk ({chunkX}, {chunkY}) is missing from the package.");
        }

        var localColumn = globalColumn % pixelsPerChunkAxis;
        var localRowFromSouth = globalRowFromSouth % pixelsPerChunkAxis;
        var storedRow = layer.Height - 1 - localRowFromSouth;
        var offset = ((storedRow * layer.Width) + localColumn) * 4;

        return (layer.Rgba[offset], layer.Rgba[offset + 1], layer.Rgba[offset + 2]);
    }

    private static int Combine(int southWest, int southEast, int northWest, int northEast, double weightColumn, double weightRow)
    {
        var value = (southWest * (1d - weightColumn) * (1d - weightRow))
            + (southEast * weightColumn * (1d - weightRow))
            + (northWest * (1d - weightColumn) * weightRow)
            + (northEast * weightColumn * weightRow);

        return Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
    }

    private static string BytesDigest(IEnumerable<IReadOnlyList<byte>> parts)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        foreach (var part in parts)
        {
            hash.AppendData(part.ToArray());
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static string Sha256Text(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    private static string LayoutScalarsText(TerrainLayout layout)
    {
        var spacing = Invariant(layout.SampleSpacing.Value);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"lattice={layout.LatticeWidth}x{layout.LatticeHeight};chunks={layout.ChunksX}x{layout.ChunksY};spacing={spacing}");
    }

    private static string ProvenanceText(Provenance provenance)
    {
        try
        {
            return JsonSerializer.Serialize(provenance);
        }
        catch (Exception exception) when (exception is NotSupportedException or JsonException)
        {
            return FallbackProvenanceText(provenance);
        }
    }

    private static string FallbackProvenanceText(Provenance provenance)
    {
        var lines = new List<string> { $"schema|{provenance.SourceSchemaVersion}" };

        foreach (var source in provenance.Sources)
        {
            lines.Add($"source|{source.Kind}|{string.Join(",", source.Sha256Digests)}|{OriginText(source.OriginX)}|{OriginText(source.OriginY)}");
        }

        foreach (var feature in provenance.GeneratedFeatures)
        {
            var attributes = feature.Attributes
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}");
            lines.Add($"feature|{feature.StableId}|{feature.Kind}|{string.Join(";", attributes)}");
        }

        return string.Join("\n", lines);
    }

    private static string OriginText(MapQuantity? origin)
    {
        return origin is null
            ? string.Empty
            : $"{Invariant(origin.Value.Value)}/{origin.Value.Unit}/{origin.Value.Frame}";
    }

    private static string Invariant(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }
}
