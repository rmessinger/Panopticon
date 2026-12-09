using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Valid;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Utilities;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview;

internal static class GeneratedWaterAreaBuilder
{
    private const int ExactIntegerFloatLimit = 1 << 24;

    // The water shader stops growing alpha at this depth; shallower channels need a justification.
    private const double MinimumChannelDepthGameUnits = 6d;

    private const double DefaultChannelDepthMeters = 2d;

    private const string DefaultChannelDepthSource = "nominal";

    private static readonly GeometryFactory Factory = new();

    /// <summary>
    /// One validated water trigger before the vertical reference is chosen. The outline is integral
    /// game XY with holes cut; the piece is the clipped polygon in game units before quantization,
    /// holes kept. <see cref="PayloadZ"/> is the stored integer z against the payload's own origin.
    /// </summary>
    internal sealed record WaterPlan(
        string PartId,
        string TriggerIdentity,
        string TriggerName,
        uint TriggerId,
        Vector2[] Outline,
        Polygon Piece,
        int PayloadZ,
        double LevelMeters,
        double DepthMeters,
        double DepthGameUnits,
        string DepthSource,
        string Method,
        string Evidence,
        string Uncertainty);

    /// <summary>Validates and clips every selected water feature into trigger plans. No vertical reference is applied here.</summary>
    public static bool TryPlan(
        IReadOnlyList<GeneratedFeature> features,
        PayloadGridDefinition grid,
        IReadOnlyList<string> sourceIds,
        List<WaterPlan> plans,
        List<GeneratedMapPackageNotice> notices)
    {
        var selected = new HashSet<string>(sourceIds, StringComparer.Ordinal);
        var matches = features.Where(feature => selected.Contains(feature.SourceId) && feature.Kind == GeneratedFeatureKind.Water)
            .OrderBy(feature => feature.SourceId, StringComparer.Ordinal)
            .ThenBy(feature => feature.PartId, StringComparer.Ordinal)
            .ToArray();
        foreach (var sourceId in selected.OrderBy(value => value, StringComparer.Ordinal))
        {
            if (!matches.Any(feature => feature.SourceId == sourceId))
            {
                notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterSourceMissing, $"Selected water source '{sourceId}' has no water features."));
                return false;
            }
        }

        var transform = grid.Transform;
        var playable = ToPolygon(grid.PlayableArea, position => new Coordinate(
            (position.Coordinate.X - transform.OriginEastingNorthing.X) / transform.MetersPerGameUnit,
            (position.Coordinate.Y - transform.OriginEastingNorthing.Y) / transform.MetersPerGameUnit));
        var partIndex = 0;
        var partSignatures = new Dictionary<string, string>(StringComparer.Ordinal);
        var triggerIds = new Dictionary<uint, string>();
        foreach (var feature in matches)
        {
            if (!TryMetadata(feature, transform.VerticalDatum, out var level, out var detail)
                || feature.Geometry is not GeoPolygon polygon)
            {
                notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid,
                    $"Water feature '{feature.PartId}' is invalid: {detail ?? "unsupported polygon geometry"}."));
                return false;
            }

            if (!TryDepth(feature, out var depthMeters, out var depthSource, out var justification, out var depthError))
            {
                notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' is invalid: {depthError}."));
                return false;
            }

            var depthGameUnits = depthMeters * transform.VerticalExaggeration / transform.MetersPerGameUnit;
            if (!double.IsFinite(depthGameUnits))
            {
                notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' channel depth is not finite in game units."));
                return false;
            }

            if (depthGameUnits < MinimumChannelDepthGameUnits && string.IsNullOrWhiteSpace(justification))
            {
                notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterDepthTooShallow,
                    $"Water feature '{feature.PartId}' has channel depth {depthMeters.ToString("R", CultureInfo.InvariantCulture)} m ({depthGameUnits.ToString("R", CultureInfo.InvariantCulture)} game units), below the {MinimumChannelDepthGameUnits.ToString("R", CultureInfo.InvariantCulture)} game unit shader minimum; set waterDepthJustification to accept the shallow channel."));
                return false;
            }

            try
            {
                var source = ToPolygon(polygon, position => new Coordinate(position.Coordinate.X, position.Coordinate.Y));
                var validity = new IsValidOp(source);
                if (!validity.IsValid)
                {
                    notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' has invalid topology: {validity.ValidationError!.Message}."));
                    return false;
                }

                source.Normalize();
                var signature = source.AsText()
                    + "|" + level.ToString("R", CultureInfo.InvariantCulture)
                    + "|" + depthMeters.ToString("R", CultureInfo.InvariantCulture)
                    + "|" + depthSource
                    + "|" + justification;
                if (partSignatures.TryGetValue(feature.PartId, out var existingSignature))
                {
                    if (!string.Equals(signature, existingSignature, StringComparison.Ordinal))
                    {
                        notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water part '{feature.PartId}' has conflicting duplicate geometry, water level, or channel depth."));
                        return false;
                    }

                    continue;
                }

                partSignatures.Add(feature.PartId, signature);
                var clipped = source.Intersection(playable);
                var pieces = Polygons(clipped).ToArray();
                if (pieces.Length == 0)
                {
                    notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water part '{feature.PartId}' has an empty playable-area intersection."));
                    return false;
                }

                foreach (var piece in pieces.Select(piece =>
                    {
                        piece.Normalize();
                        return piece;
                    }).OrderBy(CanonicalKey, StringComparer.Ordinal))
                {
                    var outer = piece.ExteriorRing.Coordinates;
                    if (outer.Length < 4)
                    {
                        notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' collapsed during clipping."));
                        return false;
                    }

                    if (!TryStoredZ(level, transform, out var payloadZ))
                    {
                        notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' level exceeds the exactly representable native signed integer range."));
                        return false;
                    }

                    var outline = outer.Take(outer.Length - 1)
                        .Select(coordinate => new Vector2(QuantizeXY(coordinate.X), QuantizeXY(coordinate.Y)))
                        .ToArray();
                    var expectedArea = Math.Abs(SignedArea2D(outline));
                    foreach (var hole in Enumerable.Range(0, piece.NumInteriorRings)
                        .Select(index => piece.GetInteriorRingN(index).Coordinates)
                        .OrderBy(coordinates => string.Join(";", coordinates.Select(point => point.X.ToString("R", CultureInfo.InvariantCulture) + "," + point.Y.ToString("R", CultureInfo.InvariantCulture))), StringComparer.Ordinal))
                    {
                        var holePoints = hole.Take(hole.Length - 1).Select(coordinate => new Vector2(QuantizeXY(coordinate.X), QuantizeXY(coordinate.Y))).ToArray();
                        if (outline.Length + holePoints.Length + 2 > ushort.MaxValue)
                        {
                            notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' exceeds the native triangulator vertex-index limit."));
                            return false;
                        }

                        expectedArea -= Math.Abs(SignedArea2D(holePoints));
                        outline = Triangulator.CutHoleInShape(outline, holePoints);
                    }

                    var outlineArea = SignedArea2D(outline);
                    if (outline.Length < 3 || outline.Distinct().Count() < 3 || !double.IsFinite(outlineArea) || outlineArea == 0)
                    {
                        notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' collapsed during integer conversion."));
                        return false;
                    }

                    Triangulator.Triangulate(outline, WindingOrder.CounterClockwise, out var triangleVertices, out var triangleIndices);
                    var triangleArea = 0d;
                    for (var index = 0; index + 2 < triangleIndices.Length; index += 3)
                    {
                        var a = triangleVertices[triangleIndices[index]];
                        var b = triangleVertices[triangleIndices[index + 1]];
                        var c = triangleVertices[triangleIndices[index + 2]];
                        triangleArea += Math.Abs(((double)(b.X - a.X) * (c.Y - a.Y)) - ((double)(b.Y - a.Y) * (c.X - a.X))) / 2d;
                    }

                    if (triangleIndices.Length == 0 || triangleArea != expectedArea)
                    {
                        notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid,
                            $"Water feature '{feature.PartId}' failed native triangulation validation: expected area {expectedArea.ToString("R", CultureInfo.InvariantCulture)}, triangulated area {triangleArea.ToString("R", CultureInfo.InvariantCulture)}."));
                        return false;
                    }

                    if (partIndex == int.MaxValue)
                    {
                        notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, "Water trigger index overflow."));
                        return false;
                    }

                    var triggerIdentity = feature.PartId + "/" + partIndex.ToString(CultureInfo.InvariantCulture);
                    var triggerId = StableId(triggerIdentity);
                    if (triggerIds.TryGetValue(triggerId, out var existingIdentity))
                    {
                        if (!string.Equals(existingIdentity, triggerIdentity, StringComparison.Ordinal))
                        {
                            notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Stable water trigger ID collision between '{existingIdentity}' and '{triggerIdentity}'."));
                            return false;
                        }

                        notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Duplicate water trigger identity '{triggerIdentity}'."));
                        return false;
                    }

                    triggerIds.Add(triggerId, triggerIdentity);
                    plans.Add(new WaterPlan(
                        feature.PartId,
                        triggerIdentity,
                        "GeneratedWater_" + Sanitize(feature.PartId) + "_" + partIndex.ToString(CultureInfo.InvariantCulture),
                        triggerId,
                        outline,
                        piece,
                        payloadZ,
                        level,
                        depthMeters,
                        depthGameUnits,
                        depthSource,
                        feature.Attributes["waterLevelMethod"],
                        feature.Attributes["waterLevelEvidence"],
                        feature.Attributes["waterLevelUncertaintyMeters"]));
                    partIndex++;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or TopologyException)
            {
                notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{feature.PartId}' clipping failed: {exception.Message}"));
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Builds the native triggers and the generated-water notices. The stored z is defined once against the
    /// payload origin: round-half-to-even of (level - payloadOrigin) * exaggeration / metersPerGameUnit, plus
    /// <paramref name="shiftUnits"/>. The stored plane in metres is the shifted origin plus z in game units.
    /// </summary>
    public static bool Emit(
        IReadOnlyList<WaterPlan> plans,
        GeospatialMapTransform payloadTransform,
        int shiftUnits,
        List<MapPolygonTriggerRecord> triggers,
        List<int> zs,
        List<GeneratedMapPackageNotice> notices)
    {
        var shiftedOriginMeters = payloadTransform.VerticalOriginMeters - (shiftUnits * payloadTransform.MetersPerGameUnit / payloadTransform.VerticalExaggeration);

        foreach (var plan in plans)
        {
            if (!TryStoredZ(plan.LevelMeters, payloadTransform, out var payloadZ)
                || Math.Abs((long)payloadZ + shiftUnits) > ExactIntegerFloatLimit)
            {
                notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureInvalid, $"Water feature '{plan.PartId}' level exceeds the exactly representable native signed integer range."));
                return false;
            }

            var z = payloadZ + shiftUnits;
            zs.Add(z);
            var points = plan.Outline.Select(point => new Vector3(point.X, point.Y, z)).ToArray();
            triggers.Add(new MapPolygonTriggerRecord(
                plan.TriggerName, "GeneratedWater", plan.TriggerId, true, false, 0, points, false, Vector2.Zero,
                null, null, null, null, null, null, 0, 0, 0, 0, 0));

            var storedMeters = shiftedOriginMeters + z * payloadTransform.MetersPerGameUnit / payloadTransform.VerticalExaggeration;
            notices.Add(Notice(GeneratedMapPackageDiagnosticCodes.WaterFeatureGenerated,
                $"Generated water '{plan.PartId}': requested {plan.LevelMeters.ToString("R", CultureInfo.InvariantCulture)} m {payloadTransform.VerticalDatum}, stored {z} game units ({storedMeters.ToString("R", CultureInfo.InvariantCulture)} m), quantization error {(storedMeters - plan.LevelMeters).ToString("R", CultureInfo.InvariantCulture)} m; method={plan.Method}; evidence={plan.Evidence}; uncertainty={plan.Uncertainty} m; channel depth {plan.DepthMeters.ToString("R", CultureInfo.InvariantCulture)} m ({plan.DepthSource})."));
        }

        return true;
    }

    private static bool TryStoredZ(double level, GeospatialMapTransform transform, out int z)
    {
        z = 0;
        var nativeZ = (level - transform.VerticalOriginMeters) * transform.VerticalExaggeration / transform.MetersPerGameUnit;
        if (!double.IsFinite(nativeZ) || nativeZ < -ExactIntegerFloatLimit || nativeZ > ExactIntegerFloatLimit)
        {
            return false;
        }

        z = (int)Math.Round(nativeZ, MidpointRounding.ToEven);
        return true;
    }

    // Optional channel-depth attributes: the depth is in meters before the vertical exaggeration
    // and game-unit conversion, and the source and justification default to nominal and blank.
    private static bool TryDepth(
        GeneratedFeature feature,
        out double depthMeters,
        out string depthSource,
        out string justification,
        out string? error)
    {
        depthMeters = DefaultChannelDepthMeters;
        depthSource = DefaultChannelDepthSource;
        justification = string.Empty;
        error = null;
        var attributes = feature.Attributes;

        if (attributes.TryGetValue("waterDepthMeters", out var depthText)
            && (!double.TryParse(depthText, NumberStyles.Float, CultureInfo.InvariantCulture, out depthMeters)
                || !double.IsFinite(depthMeters)
                || depthMeters <= 0))
        {
            error = "waterDepthMeters must be finite and greater than zero";
            return false;
        }

        if (attributes.TryGetValue("waterDepthSource", out var sourceText))
        {
            if (string.IsNullOrWhiteSpace(sourceText))
            {
                error = "waterDepthSource must be nonempty when present";
                return false;
            }

            depthSource = sourceText;
        }

        if (attributes.TryGetValue("waterDepthJustification", out var justificationText))
        {
            justification = justificationText;
        }

        return true;
    }

    private static float QuantizeXY(double coordinate)
    {
        if (!double.IsFinite(coordinate) || coordinate < -ExactIntegerFloatLimit || coordinate > ExactIntegerFloatLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(coordinate), coordinate, "Water outline coordinate exceeds the exactly representable native integer range.");
        }

        // Native signed XY and Z values use round-half-to-even; stored vectors are integral
        // before the PolygonTriggers writer sees them, so serialization cannot truncate them.
        return checked((int)Math.Round(coordinate, MidpointRounding.ToEven));
    }

    private static double SignedArea2D(IReadOnlyList<Vector2> points)
    {
        var area = 0d;
        for (var index = 0; index < points.Count; index++)
        {
            var current = points[index];
            var next = points[(index + 1) % points.Count];
            area += ((double)current.X * next.Y) - ((double)next.X * current.Y);
        }

        return area / 2d;
    }

    private static bool TryMetadata(GeneratedFeature feature, string datum, out double level, out string? error)
    {
        level = 0;
        error = null;
        var attributes = feature.Attributes;
        if (!attributes.TryGetValue("waterLevelMeters", out var levelText)
            || !double.TryParse(levelText, NumberStyles.Float, CultureInfo.InvariantCulture, out level)
            || !double.IsFinite(level))
        {
            error = "waterLevelMeters must be finite";
            return false;
        }

        if (!attributes.TryGetValue("waterLevelDatum", out var sourceDatum) || !string.Equals(sourceDatum, datum, StringComparison.Ordinal))
        {
            error = $"waterLevelDatum must exactly match {datum}";
            return false;
        }

        if (!attributes.TryGetValue("waterLevelUncertaintyMeters", out var uncertainty)
            || !double.TryParse(uncertainty, NumberStyles.Float, CultureInfo.InvariantCulture, out var uncertaintyValue)
            || !double.IsFinite(uncertaintyValue) || uncertaintyValue < 0)
        {
            error = "waterLevelUncertaintyMeters must be finite and nonnegative";
            return false;
        }

        foreach (var key in new[] { "waterLevelMethod", "waterLevelEvidence" })
        {
            if (!attributes.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            {
                error = $"{key} must be nonempty";
                return false;
            }
        }

        return true;
    }

    private static Polygon ToPolygon(GeoPolygon polygon, Func<GeoPosition, Coordinate> convert)
    {
        var shell = Factory.CreateLinearRing(polygon.OuterRing.Positions.Select(convert).ToArray());
        var holes = polygon.InnerRings.Select(ring => Factory.CreateLinearRing(ring.Positions.Select(convert).ToArray())).ToArray();
        return Factory.CreatePolygon(shell, holes);
    }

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

    private static string CanonicalKey(Polygon polygon) =>
        string.Join(";", polygon.ExteriorRing.Coordinates.Select(point =>
            point.X.ToString("R", CultureInfo.InvariantCulture) + "," + point.Y.ToString("R", CultureInfo.InvariantCulture)));

    private static uint StableId(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return BitConverter.ToUInt32(hash, 0);
    }

    private static string Sanitize(string value) => string.Concat(value.Select(character => char.IsLetterOrDigit(character) ? character : '_'));

    private static GeneratedMapPackageNotice Notice(string code, string message) => new(code, message);
}
