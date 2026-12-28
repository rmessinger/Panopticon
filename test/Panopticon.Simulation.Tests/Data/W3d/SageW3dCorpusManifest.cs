using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Panopticon.Tests.Data.W3d;

/// <summary>One golden manifest entry: an install-relative path and the reason it is expected to fail.</summary>
internal sealed record SageW3dCorpusEntry(string Path, string Reason);

/// <summary>Expected outcomes for one game. Entries are sorted by path for stable diffs.</summary>
internal sealed record SageW3dCorpusGame(
    IReadOnlyList<SageW3dCorpusEntry> ParseFailures,
    IReadOnlyList<SageW3dCorpusEntry> ConversionFailures,
    IReadOnlyList<SageW3dCorpusEntry> RoundtripExclusions);

/// <summary>
/// Golden manifest for the SAGE-family W3D installed corpus (OP #564), loaded from
/// <c>Data/W3d/SageW3dCorpus.json</c>. Keys are <see cref="Panopticon.SageGame"/> names. Paths are
/// normalised to lower-case forward slashes before comparison. The loader rejects any reason that is not
/// in <see cref="AllowedReasons"/>, so a new failure cannot be recorded under a catch-all label.
/// </summary>
internal sealed class SageW3dCorpusManifest
{
    public const string FileName = "SageW3dCorpus.json";

    public static readonly IReadOnlySet<string> AllowedReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        "corrupt-animation",
        "corrupt-chunk-size",
        "unknown-mapping-type",
        "decode-error",
        "not-w3d",
        "shdmesh-render-object",
        "shader-family",
        "multi-shader-material",
        "ws-classic-env",
        "roundtrip-only",
        "missing-render-object",
        "missing-hierarchy",
        "bone-index-out-of-range",
        "skin-bone-out-of-range",
        "unsupported-detail-blend",
        "unsupported-multi-frame-texture",
        "unordered-keyframes",
    };

    private readonly Dictionary<string, SageW3dCorpusGame> _games;

    private SageW3dCorpusManifest(Dictionary<string, SageW3dCorpusGame> games)
    {
        _games = games;
    }

    public static string NormalizePath(string path)
    {
        return path.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
    }

    public static SageW3dCorpusManifest Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "W3d", FileName);
        using var stream = File.OpenRead(path);
        var document = JsonSerializer.Deserialize<Dictionary<string, GameDocument>>(
            stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException($"{FileName} is empty.");

        var games = new Dictionary<string, SageW3dCorpusGame>(StringComparer.Ordinal);
        foreach (var (key, section) in document)
        {
            var game = new SageW3dCorpusGame(
                Validate(key, "parseFailures", section.ParseFailures),
                Validate(key, "conversionFailures", section.ConversionFailures),
                Validate(key, "roundtripExclusions", section.RoundtripExclusions));
            games.Add(key, game);
        }

        return new SageW3dCorpusManifest(games);
    }

    public SageW3dCorpusGame GetGame(string gameKey)
    {
        return _games.TryGetValue(gameKey, out var game)
            ? game
            : throw new InvalidDataException($"{FileName} has no entry for '{gameKey}'.");
    }

    private static IReadOnlyList<SageW3dCorpusEntry> Validate(string gameKey, string section, List<EntryDocument>? entries)
    {
        var result = new List<SageW3dCorpusEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry.Path))
            {
                throw new InvalidDataException($"{FileName}: {gameKey}.{section} has an entry with an empty path.");
            }

            if (entry.Reason is null || !AllowedReasons.Contains(entry.Reason))
            {
                throw new InvalidDataException(
                    $"{FileName}: {gameKey}.{section} entry '{entry.Path}' has reason '{entry.Reason}', which is not an allowed reason.");
            }

            var normalized = NormalizePath(entry.Path);
            if (!seen.Add(normalized))
            {
                throw new InvalidDataException($"{FileName}: {gameKey}.{section} lists '{normalized}' more than once.");
            }

            result.Add(new SageW3dCorpusEntry(normalized, entry.Reason));
        }

        result.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return result;
    }

    private sealed class GameDocument
    {
        public List<EntryDocument>? ParseFailures { get; set; }

        public List<EntryDocument>? ConversionFailures { get; set; }

        public List<EntryDocument>? RoundtripExclusions { get; set; }
    }

    private sealed class EntryDocument
    {
        public string Path { get; set; } = string.Empty;

        public string? Reason { get; set; }
    }
}
