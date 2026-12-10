#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>
/// One polygon terrain overlay in the package manifest. Holes serialize only when present.
/// <see cref="Texture"/> is the canonical terrain texture name the overlay is drawn with.
/// </summary>
public sealed record MapPackageTerrainOverlay(
    string Id,
    string SourceId,
    string Material,
    IReadOnlyList<MapPackageTerrainOverlayPosition> Outer,
    IReadOnlyList<IReadOnlyList<MapPackageTerrainOverlayPosition>>? Holes = null,
    string? Texture = null)
{
    public static MapPackageTerrainOverlay FromModel(TerrainOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);

        return new MapPackageTerrainOverlay(
            overlay.Id,
            overlay.SourceId,
            overlay.Material,
            overlay.OuterRing.Select(MapPackageTerrainOverlayPosition.FromModel).ToArray(),
            overlay.InnerRings?.Select(ring => (IReadOnlyList<MapPackageTerrainOverlayPosition>)ring.Select(MapPackageTerrainOverlayPosition.FromModel).ToArray()).ToArray(),
            overlay.Texture);
    }

    public TerrainOverlay ToModel() =>
        new(
            Id,
            SourceId,
            Material,
            Outer.Select(p => p.ToModel()).ToArray(),
            Holes?.Select(ring => (IReadOnlyList<TerrainOverlayPosition>)ring.Select(p => p.ToModel()).ToArray()).ToArray(),
            Texture);
}
