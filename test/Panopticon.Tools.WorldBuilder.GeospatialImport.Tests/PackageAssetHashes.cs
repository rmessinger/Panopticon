using System.Security.Cryptography;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// SHA-256 content hashes of every file in a package directory, keyed by slash-separated
/// relative path; plus the path prefixes of the package members generated packages carry.
/// </summary>
internal static class PackageAssetHashes
{
    /// <summary>Chunk materials, masks, and imagery plus vectors and buildings: written only by retained-content saves.</summary>
    public static readonly string[] GeneratedOnlyPrefixes =
    [
        "layers/materials_",
        "layers/masks_",
        "layers/imagery_",
        "vectors/",
        "buildings/",
    ];

    public const string LegacyRetainedPrefix = "retained/";

    /// <summary>Re-emitted by every package save even when the source package carried none; see AssertRetainedMembers.</summary>
    public const string SidesListRetainedKey = "retained/SidesList.bin";

    public static IReadOnlyDictionary<string, string> Compute(string root)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var key = Path.GetRelativePath(root, file).Replace('\\', '/');
            hashes[key] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        }

        return hashes;
    }

    public static List<string> KeysWithPrefix(IReadOnlyDictionary<string, string> hashes, params string[] prefixes) =>
        hashes.Keys
            .Where(key => prefixes.Any(key.StartsWith))
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
}
