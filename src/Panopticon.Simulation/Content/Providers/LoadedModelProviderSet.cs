#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Data;

namespace Panopticon.Content.Providers;

/// <summary>
/// The providers a game has opened, keyed by source id. Owned by <see cref="Game"/>, which disposes it.
/// </summary>
internal sealed class LoadedModelProviderSet : IDisposable
{
    private readonly Dictionary<string, LoadedModelProvider> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    /// <summary>
    /// Opens the non-rules-host providers in order. All-or-nothing: every provider is checked for a
    /// loader before anything opens, and a failing load disposes what this call opened.
    /// </summary>
    public IReadOnlyList<LoadedModelProvider> Load(
        Game game,
        IReadOnlyList<ContentProviderDiscovery> providers,
        ModelProviderLoaderRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(registry);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var pending = new List<(ContentProviderDiscovery Discovery, IModelProviderLoader Loader)>();
        var problems = new List<string>();
        foreach (var discovery in providers)
        {
            ArgumentNullException.ThrowIfNull(discovery);

            if (IsRulesHostContent(game.Definition, discovery.Provider.Definition))
            {
                continue;
            }

            var descriptor = discovery.Provider;
            var loader = registry.Find(descriptor.Source.Id);
            if (loader is null)
            {
                var supported = string.Join(", ", registry.SourceIds);
                problems.Add(
                    $"Model provider '{descriptor.DisplayName}' ({descriptor.Source.Id}) has no loader. " +
                    $"Supported loader ids: {supported}, plus the rules host's own content.");
                continue;
            }

            pending.Add((discovery, loader));
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }

        var result = new List<LoadedModelProvider>(pending.Count);
        var openedNow = new List<LoadedModelProvider>();
        try
        {
            foreach (var (discovery, loader) in pending)
            {
                var id = discovery.Provider.Source.Id;
                if (_loaded.TryGetValue(id, out var existing))
                {
                    result.Add(existing);
                    continue;
                }

                var opened = loader.Load(discovery, game);
                _loaded.Add(id, opened);
                openedNow.Add(opened);
                result.Add(opened);
            }
        }
        catch
        {
            foreach (var opened in openedNow)
            {
                _loaded.Remove(opened.Source.Id);
                opened.Dispose();
            }

            throw;
        }

        return result;
    }

    /// <summary>
    /// True when the provider's definition is the host's own definition or one of its base games. Such
    /// content is loaded by the rules host and never opened again.
    /// </summary>
    internal static bool IsRulesHostContent(IGameDefinition host, IGameDefinition? providerDefinition)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (providerDefinition is null)
        {
            return false;
        }

        for (IGameDefinition? definition = host; definition is not null; definition = definition.BaseGame)
        {
            if (ReferenceEquals(definition, providerDefinition) ||
                string.Equals(definition.Identifier, providerDefinition.Identifier, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var opened = _loaded.Values.ToArray();
        _loaded.Clear();
        foreach (var provider in opened)
        {
            provider.Dispose();
        }
    }
}
