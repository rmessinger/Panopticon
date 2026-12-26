#nullable enable

using System;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;

namespace Panopticon.Content.Providers;

/// <summary>Opens the EE2 archives under the discovered installation path.</summary>
public sealed class Ee2ModelProviderLoader : IModelProviderLoader
{
    public string SourceId => ContentSource.Ee2.Id;

    public LoadedModelProvider Load(ContentProviderDiscovery discovery, Game game)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(game);

        var root = discovery.Path
            ?? throw new InvalidOperationException(
                $"Model provider '{discovery.Provider.DisplayName}' ({SourceId}) has no installation path.");

        return Ee2ModelProvider.Open(game, root, discovery.Provider.DisplayName);
    }
}
