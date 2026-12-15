using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Valid;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Payload.Models;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview;

/// <summary>
/// Plans the polygon terrain overlays of the package opt-in. Each selected polygon is validated,
/// clipped to the playable area the way the water builder clips, and normalised into rings.
/// </summary>
public static class GeneratedTerrainOverlayBuilder
{
    private static readonly GeometryFactory Factory = new();

    /// <summary>
    /// Appends the overlays of every selected polygon to <paramref name="overlays"/>, sorted by source
    /// then overlay ID. Each overlay carries the canonical terrain texture that <paramref name="textureMap"/>
    /// resolves for its material. Returns false with a fatal notice when any selected feature is invalid,
    /// or its material has no resolvable texture; the caller writes no package then. Non-polygon and fully
    /// clipped-away features add an informational notice.
    /// </summary>
    public static bool TryPlan(
        IReadOnlyList<GeneratedFeature> features,
        PayloadGridDefinition grid,
        IReadOnlyList<string> paletteNames,
        PreviewTextureMap? textureMap,
        IReadOnlyList<TerrainOverlayRule> rules,
        List<TerrainOverlay> overlays,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        var materials = new HashSet<string>(paletteNames, StringComparer.Ordinal);
        var playable = PlayableArea(grid);
        var seen = new HashSet<(string SourceId, string StableId)>();
        var overlayIds = new HashSet<string>(StringComparer.Ordinal);
        var planned = new List<TerrainOverlay>();
        var skipped = new List<string>();

        foreach (var feature in features)
        {
            var rule = rules.FirstOrDefault(candidate => string.Equals(candidate.SourceId, feature.SourceId, StringComparison.Ordinal));
            var stableId = GeneratedMapPackageConverter.StableIdOf(feature);

            if (rule is null || !seen.Add((feature.SourceId, stableId)))
            {
                continue;
            }

            if (feature.Geometry is not GeoPolygon polygon)
            {
                skipped.Add($"{stableId} ({feature.Geometry.GetType().Name} geometry)");
                continue;
            }

            if (!feature.Attributes.TryGetValue(rule.MaterialAttribute, out var material))
            {
                diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' has no attribute '{rule.MaterialAttribute}'; no package was written."));
                return false;
            }

            if (!materials.Contains(material))
            {
                diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' names material '{material}', which is not in the blend palette; no package was written."));
                return false;
            }

            string? texture = null;
            var resolution = textureMap is null
                ? PreviewTextureResolution.MissingBinding
                : textureMap.TryResolve(material, out texture);

            if (resolution != PreviewTextureResolution.Resolved)
            {
                diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' names material '{material}', which has no resolvable terrain texture binding ({resolution}); no package was written."));
                return false;
            }

            if (!IsFinite(polygon))
            {
                diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' has a non-finite coordinate; no package was written."));
                return false;
            }

            Geometry clipped;

            try
            {
                var source = ToPolygon(polygon);
                var validity = new IsValidOp(source);

                if (!validity.IsValid)
                {
                    diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' has invalid geometry: {validity.ValidationError!.Message}; no package was written."));
                    return false;
                }

                clipped = source.Intersection(playable);
            }
            catch (Exception exception) when (exception is ArgumentException or TopologyException)
            {
                diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' clipping failed: {exception.Message}; no package was written."));
                return false;
            }

            var pieces = Polygons(clipped)
                .Where(piece => !piece.IsEmpty)
                .Select(piece =>
                {
                    piece.Normalize();
                    return piece;
                })
                .OrderBy(CanonicalKey, StringComparer.Ordinal)
                .ToArray();

            if (pieces.Length == 0)
            {
                skipped.Add($"{stableId} (outside the playable area)");
                continue;
            }

            for (var index = 0; index < pieces.Length; index++)
            {
                var id = index == 0 ? feature.FeatureId : $"{feature.FeatureId}_{(index + 1).ToString(CultureInfo.InvariantCulture)}";

                if (!overlayIds.Add(id))
                {
                    diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' yields the duplicate overlay ID '{id}'; no package was written."));
                    return false;
                }

                var outer = NormalizeRing(pieces[index].ExteriorRing.Coordinates, counterClockwise: true);
                var holes = Enumerable.Range(0, pieces[index].NumInteriorRings)
                    .Select(hole => (IReadOnlyList<TerrainOverlayPosition>)NormalizeRing(pieces[index].GetInteriorRingN(hole).Coordinates, counterClockwise: false))
                    .ToArray();

                if (outer.Count < 3 || holes.Any(hole => hole.Count < 3))
                {
                    diagnostics.Add(Failure(stableId, $"Terrain overlay feature '{stableId}' collapsed during clipping; no package was written."));
                    return false;
                }

                planned.Add(new TerrainOverlay(id, feature.SourceId, material, outer, holes.Length == 0 ? null : holes, texture));
            }
        }

        overlays.AddRange(planned
            .OrderBy(overlay => overlay.SourceId, StringComparer.Ordinal)
            .ThenBy(overlay => overlay.Id, StringComparer.Ordinal));

        if (skipped.Count > 0)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.TerrainOverlayFeaturesSkipped,
                $"Skipped {skipped.Count.ToString(CultureInfo.InvariantCulture)} terrain overlay feature(s): {string.Join(", ", skipped)}."));
        }

        if (overlays.Count > 0)
        {
            var counts = overlays
                .GroupBy(overlay => overlay.Material, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key} {group.Count().ToString(CultureInfo.InvariantCulture)}");
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.TerrainOverlaysEmitted,
                $"Emitted {overlays.Count.ToString(CultureInfo.InvariantCulture)} terrain overlay(s) ({string.Join(", ", counts)})."));
        }

        return true;
    }

    // Same playable-area derivation as GeneratedWaterAreaBuilder: meters to game units by the grid transform.
    private static Polygon PlayableArea(PayloadGridDefinition grid)
    {
        var transform = grid.Transform;

        return ToPolygon(grid.PlayableArea, position => new Coordinate(
            (position.Coordinate.X - transform.OriginEastingNorthing.X) / transform.MetersPerGameUnit,
            (position.Coordinate.Y - transform.OriginEastingNorthing.Y) / transform.MetersPerGameUnit));
    }

    private static Polygon ToPolygon(GeoPolygon polygon) =>
        ToPolygon(polygon, position => new Coordinate(position.Coordinate.X, position.Coordinate.Y));

    private static Polygon ToPolygon(GeoPolygon polygon, Func<GeoPosition, Coordinate> convert)
    {
        var shell = Factory.CreateLinearRing(polygon.OuterRing.Positions.Select(convert).ToArray());
        var holes = polygon.InnerRings.Select(ring => Factory.CreateLinearRing(ring.Positions.Select(convert).ToArray())).ToArray();
        return Factory.CreatePolygon(shell, holes);
    }

    private static bool IsFinite(GeoPolygon polygon) =>
        polygon.OuterRing.Positions.Concat(polygon.InnerRings.SelectMany(ring => ring.Positions))
            .All(position => double.IsFinite(position.Coordinate.X) && double.IsFinite(position.Coordinate.Y));

    private static IEnumerable<Polygon> Polygons(Geometry geometry)
    {
        if (geometry is Polygon polygon)
        {
            yield return polygon;
        }
        else if (geometry is GeometryCollection collection)
        {
            for (var index = 0; index < collection.NumGeometries; index++)
            {
                foreach (var part in Polygons(collection.GetGeometryN(index)))
                {
                    yield return part;
                }
            }
        }
    }

    // Drops the closing point and repeated consecutive points, then winds the ring so the outer
    // ring is counter-clockwise and each hole clockwise.
    private static List<TerrainOverlayPosition> NormalizeRing(Coordinate[] coordinates, bool counterClockwise)
    {
        var points = new List<TerrainOverlayPosition>(coordinates.Length);

        for (var index = 0; index < coordinates.Length - 1; index++)
        {
            var point = new TerrainOverlayPosition(coordinates[index].X, coordinates[index].Y);

            if (points.Count == 0 || points[^1] != point)
            {
                points.Add(point);
            }
        }

        if (points.Count > 1 && points[^1] == points[0])
        {
            points.RemoveAt(points.Count - 1);
        }

        if ((SignedArea(points) > 0) != counterClockwise)
        {
            points.Reverse();
        }

        return points;
    }

    private static double SignedArea(IReadOnlyList<TerrainOverlayPosition> ring)
    {
        var area = 0d;

        for (var index = 0; index < ring.Count; index++)
        {
            var current = ring[index];
            var next = ring[(index + 1) % ring.Count];
            area += (current.X * next.Y) - (next.X * current.Y);
        }

        return area / 2d;
    }

    private static string CanonicalKey(Polygon polygon) =>
        string.Join(";", polygon.ExteriorRing.Coordinates.Select(point =>
            point.X.ToString("R", CultureInfo.InvariantCulture) + "," + point.Y.ToString("R", CultureInfo.InvariantCulture)));

    private static GeneratedMapPackageNotice Failure(string stableId, string message) =>
        new(GeneratedMapPackageDiagnosticCodes.TerrainOverlayInvalid, message, [stableId]);
}
