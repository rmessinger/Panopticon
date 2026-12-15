#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>Polygon terrain overlay layer of a map interchange. Overlays are copied at construction.</summary>
public sealed record TerrainOverlayLayerSet
{
    public TerrainOverlayLayerSet(IReadOnlyList<TerrainOverlay> overlays)
    {
        ArgumentNullException.ThrowIfNull(overlays);
        Overlays = overlays.ToArray();
    }

    /// <summary>Defensive copy; the source list is not retained.</summary>
    public IReadOnlyList<TerrainOverlay> Overlays { get; }
}
