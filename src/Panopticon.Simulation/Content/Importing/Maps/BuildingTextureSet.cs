#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>Texture files and material bindings for a building layer.</summary>
public sealed record BuildingTextureSet
{
    public BuildingTextureSet(IReadOnlyList<BuildingTextureFile> files, IReadOnlyList<BuildingTextureBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(bindings);
        Files = files.ToArray();
        Bindings = bindings.ToArray();
    }

    public IReadOnlyList<BuildingTextureFile> Files { get; }

    public IReadOnlyList<BuildingTextureBinding> Bindings { get; }
}
