#nullable enable

using Panopticon.Data;

namespace Panopticon.Content.Providers;

/// <summary>
/// Opens the content of one model-provider source for a running game. Loaders are looked up by
/// source id through <see cref="ModelProviderLoaderRegistry"/>.
/// </summary>
public interface IModelProviderLoader
{
    /// <summary>Source id served by this loader, matched case-insensitively.</summary>
    string SourceId { get; }

    /// <summary>
    /// Opens the provider. Throws when its content cannot be mounted, leaving nothing it opened
    /// still open.
    /// </summary>
    LoadedModelProvider Load(ContentProviderDiscovery discovery, Game game);
}
