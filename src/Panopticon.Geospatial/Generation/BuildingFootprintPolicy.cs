#nullable enable

using System;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;

namespace Panopticon.Geospatial.Generation;

/// <summary>
/// Recognises the mask features that building footprints emit. A footprint is a passability or buildability polygon
/// that carries a non-empty "cleabs" attribute, the building identity the building builder groups parts by. The mask
/// stage runs once with every feature and once without footprints; the second run is the non-building baseline.
/// </summary>
public static class BuildingFootprintPolicy
{
    public const string CleabsAttribute = "cleabs";

    public static bool IsFootprint(GeneratedFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);

        return feature.Kind is GeneratedFeatureKind.Passability or GeneratedFeatureKind.Buildability
            && feature.Geometry is GeoPolygon
            && feature.Attributes is { } attributes
            && attributes.TryGetValue(CleabsAttribute, out var cleabs)
            && !string.IsNullOrEmpty(cleabs);
    }
}
