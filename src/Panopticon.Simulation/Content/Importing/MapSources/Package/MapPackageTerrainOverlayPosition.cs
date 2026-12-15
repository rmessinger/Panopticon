#nullable enable

using System;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>Terrain overlay ring vertex in the package manifest, in map-local game units.</summary>
public sealed record MapPackageTerrainOverlayPosition(double X, double Y)
{
    public static MapPackageTerrainOverlayPosition FromModel(TerrainOverlayPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        return new MapPackageTerrainOverlayPosition(position.X, position.Y);
    }

    public TerrainOverlayPosition ToModel() => new(X, Y);
}
