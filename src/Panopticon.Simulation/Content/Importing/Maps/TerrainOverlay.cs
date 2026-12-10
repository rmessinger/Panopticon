#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>
/// One polygon terrain overlay: rings in map-local game units plus the palette material name drawn
/// over the terrain. Rings are copied at construction.
/// </summary>
public sealed record TerrainOverlay
{
    public TerrainOverlay(
        string id,
        string sourceId,
        string material,
        IReadOnlyList<TerrainOverlayPosition> outerRing,
        IReadOnlyList<IReadOnlyList<TerrainOverlayPosition>>? innerRings = null)
    {
        ArgumentNullException.ThrowIfNull(outerRing);
        Id = id;
        SourceId = sourceId;
        Material = material;
        OuterRing = outerRing.ToArray();
        InnerRings = innerRings?.Select(ring => (IReadOnlyList<TerrainOverlayPosition>)ring.ToArray()).ToArray();
    }

    public string Id { get; }

    public string SourceId { get; }

    /// <summary>Name of a <see cref="MaterialPaletteEntry"/> in the interchange blend palette.</summary>
    public string Material { get; }

    /// <summary>Defensive copy; the source list is not retained.</summary>
    public IReadOnlyList<TerrainOverlayPosition> OuterRing { get; }

    /// <summary>Defensive copy of the hole rings, or null when the overlay has no holes.</summary>
    public IReadOnlyList<IReadOnlyList<TerrainOverlayPosition>>? InnerRings { get; }
}
