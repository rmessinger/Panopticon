#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Units;

namespace Panopticon.Data;

/// <summary>
/// Immutable content choice. The map provider, the model providers and the rules host are independent:
/// replacing one keeps the others.
/// </summary>
public sealed class ContentSelection
{
    public static ContentSelection Empty { get; } = new();

    public ContentSource? MapProvider { get; }
    public IReadOnlyList<ContentSource> ModelProviders { get; }

    // Explicit only. ResolveRulesHost supplies the fallback.
    public ContentSource? RulesHost { get; }

    // Keys are provider source ids, matched case-insensitively.
    public IReadOnlyDictionary<string, string> ExplicitPaths { get; }

    public ContentSelection(
        ContentSource? mapProvider = null,
        IEnumerable<ContentSource>? modelProviders = null,
        ContentSource? rulesHost = null,
        IReadOnlyDictionary<string, string>? explicitPaths = null)
    {
        MapProvider = mapProvider;
        ModelProviders = CopyModelProviders(modelProviders);
        RulesHost = rulesHost;
        ExplicitPaths = CopyExplicitPaths(explicitPaths);
    }

    public ContentSelection WithMapProvider(ContentSource? mapProvider)
    {
        return new ContentSelection(mapProvider, ModelProviders, RulesHost, ExplicitPaths);
    }

    public ContentSelection WithModelProviders(IEnumerable<ContentSource> modelProviders)
    {
        ArgumentNullException.ThrowIfNull(modelProviders);

        return new ContentSelection(MapProvider, modelProviders, RulesHost, ExplicitPaths);
    }

    public ContentSelection WithRulesHost(ContentSource? rulesHost)
    {
        return new ContentSelection(MapProvider, ModelProviders, rulesHost, ExplicitPaths);
    }

    public ContentSelection WithExplicitPath(ContentSource provider, string path)
    {
        ArgumentNullException.ThrowIfNull(provider);
        Ensure.NotNullOrWhiteSpace(path, "Explicit path must not be empty.");

        var paths = new Dictionary<string, string>(ExplicitPaths, StringComparer.OrdinalIgnoreCase);
        paths[provider.Id] = path;
        return new ContentSelection(MapProvider, ModelProviders, RulesHost, paths);
    }

    // The explicit rules host wins. Otherwise the map provider hosts the rules when it advertises them, and
    // the engine-owned content hosts them when it does not.
    public ContentSource ResolveRulesHost(IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        if (RulesHost != null)
        {
            return RulesHost;
        }

        var map = MapProvider;
        if (map != null && catalog.Any(provider => string.Equals(provider.Source.Id, map.Id, StringComparison.OrdinalIgnoreCase) && provider.Capabilities.HasFlag(ContentProviderCapabilities.Rules)))
        {
            return map;
        }

        return ContentSource.Panopticon;
    }

    private static IReadOnlyList<ContentSource> CopyModelProviders(IEnumerable<ContentSource>? modelProviders)
    {
        var models = modelProviders?.ToArray() ?? [];
        Ensure.NoNullElements(models, "Model provider");

        return models.Distinct().ToArray();
    }

    private static IReadOnlyDictionary<string, string> CopyExplicitPaths(IReadOnlyDictionary<string, string>? explicitPaths)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (explicitPaths == null)
        {
            return result;
        }

        foreach (var (sourceId, path) in explicitPaths)
        {
            Ensure.NotNullOrWhiteSpace(sourceId, "Explicit path provider id must not be empty.");
            Ensure.NotNullOrWhiteSpace(path, "Explicit path must not be empty.");

            if (result.TryGetValue(sourceId, out var existing) && !string.Equals(existing, path, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Explicit path for '{sourceId}' is given more than once with different values.", nameof(explicitPaths));
            }

            result[sourceId] = path;
        }

        return result;
    }
}
