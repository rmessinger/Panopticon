#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Providers;

/// <summary>Loaders keyed by source id, case-insensitively. <see cref="Default"/> serves only <c>ee2</c>.</summary>
public sealed class ModelProviderLoaderRegistry
{
    private readonly Dictionary<string, IModelProviderLoader> _loaders = new(StringComparer.OrdinalIgnoreCase);

    public ModelProviderLoaderRegistry(IEnumerable<IModelProviderLoader> loaders)
    {
        ArgumentNullException.ThrowIfNull(loaders);

        foreach (var loader in loaders)
        {
            ArgumentNullException.ThrowIfNull(loader);
            _loaders.Add(loader.SourceId, loader);
        }
    }

    public static ModelProviderLoaderRegistry Default { get; } = new([new Ee2ModelProviderLoader()]);

    /// <summary>Supported source ids in ordinal order.</summary>
    public IReadOnlyList<string> SourceIds => _loaders.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    public IModelProviderLoader? Find(string sourceId)
    {
        ArgumentNullException.ThrowIfNull(sourceId);

        return _loaders.TryGetValue(sourceId, out var loader) ? loader : null;
    }
}
