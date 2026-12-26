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

    // The explicit rules host wins. Otherwise the map provider hosts the rules when it advertises them,
    // then the one remaining title does when every self-hosting model provider reduces to it, and the
    // engine-owned content hosts them when no single title remains.
    public ContentSource ResolveRulesHost(IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        if (RulesHost != null)
        {
            return RulesHost;
        }

        var map = MapProvider;
        if (map != null && catalog.Any(provider => SameId(provider, map) && provider.Capabilities.HasFlag(ContentProviderCapabilities.Rules)))
        {
            return map;
        }

        return SelfHostingModelHost(catalog) ?? ContentSource.Panopticon;
    }

    // A self-hosting model provider's title can host the session when no other selected title depends
    // on it: a title that is the declared base of another selected title is hosted by that title.
    private ContentSource? SelfHostingModelHost(IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        var titles = ModelProviders
            .Select(model => DescriptorFor(catalog, model))
            .OfType<ContentProviderDescriptor>()
            .Where(provider => provider.ModelsRequireOwnRulesHost)
            .Distinct()
            .ToList();

        if (titles.Count == 0)
        {
            return null;
        }

        var hosts = titles
            .Where(title => titles.All(other => ReferenceEquals(other, title) || !other.BaseChainContains(catalog, title.Source.Id)))
            .ToList();

        return hosts.Count == 1 ? hosts[0].Source : null;
    }

    private static ContentProviderDescriptor? DescriptorFor(IReadOnlyList<ContentProviderDescriptor> catalog, ContentSource source)
    {
        return catalog.FirstOrDefault(provider => SameId(provider, source));
    }

    private static bool SameId(ContentProviderDescriptor provider, ContentSource source)
    {
        return string.Equals(provider.Source.Id, source.Id, StringComparison.OrdinalIgnoreCase);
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
