using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Interchange;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Road geometry of the installed proof. Road polylines are rebuilt from the package manifests
/// and checked against the clipping receipt; the planar helpers are pure and unit tested.
/// </summary>
internal static partial class SedanPavedAreasProofFlow
{
    private const string RoadPrefix = "Road_";
    private const double RoadInsideMinimumMeters = 0.5;
    private const double RoadInsideRelativeTolerance = 0.10;
    private const double RoadInsideAbsoluteToleranceMeters = 1.0;
    private const double RoadEndpointToleranceGameUnits = 1e-3;

    private static readonly Regex RoadObjectIdPattern = new(
        @"^Road_([^/]+)/([^/]+)/([^#/]+)#([0-9]+)_([0-9]+)_(Start|End)$",
        RegexOptions.CultureInvariant);

    internal sealed record RoadObjectId(string FeatureId, string SourceId, string PartId, int Index, bool IsStart);

    internal sealed record PlanarPolygon(IReadOnlyList<Vector2d> Outer, IReadOnlyList<IReadOnlyList<Vector2d>> Holes);

    /// <summary>One road feature: polylines per part, the template name, and every manifest object text.</summary>
    internal sealed record RoadFeature(
        string FeatureId,
        string Template,
        IReadOnlyList<IReadOnlyList<Vector2d>> Parts,
        IReadOnlyList<KeyValuePair<string, string>> Objects);

    internal sealed record RoadDecision(string Id, string Decision, IReadOnlyList<string> OutputIds, double InsideMeters);

    internal sealed record RoadKeep(string Id, string Decision, double InsideMeters, double ReceiptInsideMeters);

    internal sealed record RoadGateResult(
        IReadOnlyList<RoadKeep> Kept,
        double InsideAfterMeters,
        int CheckedRoadFeatures,
        int DecisionCount);

    internal static RoadObjectId ParseRoadObjectId(string stableId)
    {
        var match = RoadObjectIdPattern.Match(stableId);
        if (!match.Success)
        {
            throw new InvalidDataException($"Road object id has an unexpected shape: {stableId}");
        }

        var featureId = match.Groups[1].Value;
        if (!string.Equals(featureId, match.Groups[3].Value, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Road object id names two different features: {stableId}");
        }

        return new RoadObjectId(
            featureId,
            match.Groups[2].Value,
            match.Groups[4].Value,
            int.Parse(match.Groups[5].Value, NumberStyles.None, CultureInfo.InvariantCulture),
            match.Groups[6].Value == "Start");
    }

    /// <summary>Absolute shoelace area of an open ring (the closing edge is implicit).</summary>
    internal static double RingArea(IReadOnlyList<Vector2d> ring)
    {
        if (ring.Count < 3)
        {
            return 0;
        }

        double sum = 0;
        for (var i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return Math.Abs(sum) / 2;
    }

    internal static double PolygonArea(PlanarPolygon polygon)
    {
        var area = RingArea(polygon.Outer);
        foreach (var hole in polygon.Holes)
        {
            area -= RingArea(hole);
        }

        return area;
    }

    internal static bool PointInPolygon(PlanarPolygon polygon, Vector2d point)
    {
        if (!EvenOddContains(polygon.Outer, point))
        {
            return false;
        }

        foreach (var hole in polygon.Holes)
        {
            if (EvenOddContains(hole, point))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Length of an open polyline inside a polygon with holes. Each segment is split at every crossing
    /// with a ring edge, and each piece is tested at its midpoint.
    /// </summary>
    internal static double PolylineInsideLength(IReadOnlyList<Vector2d> polyline, PlanarPolygon polygon)
    {
        double total = 0;
        for (var i = 0; i + 1 < polyline.Count; i++)
        {
            var a = polyline[i];
            var b = polyline[i + 1];
            var direction = new Vector2d(b.X - a.X, b.Y - a.Y);
            var length = Math.Sqrt((direction.X * direction.X) + (direction.Y * direction.Y));
            if (length == 0)
            {
                continue;
            }

            var cuts = new List<double> { 0, 1 };
            foreach (var ring in RingsOf(polygon))
            {
                for (var e = 0; e < ring.Count; e++)
                {
                    var c = ring[e];
                    var d = ring[(e + 1) % ring.Count];
                    var edge = new Vector2d(d.X - c.X, d.Y - c.Y);
                    var denominator = Cross(direction, edge);
                    if (Math.Abs(denominator) < 1e-15)
                    {
                        continue;
                    }

                    var offset = new Vector2d(c.X - a.X, c.Y - a.Y);
                    var t = Cross(offset, edge) / denominator;
                    var u = Cross(offset, direction) / denominator;
                    if (t > 0 && t < 1 && u >= 0 && u <= 1)
                    {
                        cuts.Add(t);
                    }
                }
            }

            cuts.Sort();
            for (var k = 0; k + 1 < cuts.Count; k++)
            {
                var t0 = cuts[k];
                var t1 = cuts[k + 1];
                if (t1 <= t0)
                {
                    continue;
                }

                var midT = (t0 + t1) / 2;
                var mid = new Vector2d(a.X + (direction.X * midT), a.Y + (direction.Y * midT));
                if (PointInPolygon(polygon, mid))
                {
                    total += (t1 - t0) * length;
                }
            }
        }

        return total;
    }

    /// <summary>A paved road feature passing within the ribbon half width of an overlay's outer ring.</summary>
    internal sealed record NearbyStreet(string Id, string Template, string Decision, double ClosestMeters);

    /// <summary>Paved (TwoLaneDarkDotted) features whose polyline passes within 17.5 game units of the outer ring, nearest first.</summary>
    internal static IReadOnlyList<NearbyStreet> NearbyStreetsOf(
        TerrainOverlay overlay,
        IReadOnlyDictionary<string, RoadFeature> roads,
        IReadOnlyDictionary<string, string> decisions,
        double metersPerGameUnit)
    {
        var ring = overlay.OuterRing.Select(position => new Vector2d(position.X, position.Y)).ToArray();
        var found = new List<NearbyStreet>();
        foreach (var road in roads.Values.Where(road => road.Template == "TwoLaneDarkDotted"))
        {
            var closest = double.MaxValue;
            foreach (var part in road.Parts)
            {
                for (var i = 0; i + 1 < part.Count; i++)
                {
                    for (var e = 0; e < ring.Length; e++)
                    {
                        closest = Math.Min(closest, SegmentDistance(part[i], part[i + 1], ring[e], ring[(e + 1) % ring.Length]));
                    }
                }
            }

            if (closest <= StreetProximityGameUnits)
            {
                found.Add(new NearbyStreet(
                    road.FeatureId,
                    road.Template,
                    decisions.TryGetValue(road.FeatureId, out var decision) ? decision : "untouched",
                    closest * metersPerGameUnit));
            }
        }

        return found.OrderBy(street => street.ClosestMeters).ToArray();
    }

    private const double StreetProximityGameUnits = 17.5;

    /// <summary>Distance between two segments: zero when they cross, else the smallest endpoint-to-segment distance.</summary>
    internal static double SegmentDistance(Vector2d a, Vector2d b, Vector2d c, Vector2d d)
    {
        if (Orientation(a, b, c) * Orientation(a, b, d) < 0 && Orientation(c, d, a) * Orientation(c, d, b) < 0)
        {
            return 0;
        }

        return Math.Min(
            Math.Min(PointSegmentDistance(a, c, d), PointSegmentDistance(b, c, d)),
            Math.Min(PointSegmentDistance(c, a, b), PointSegmentDistance(d, a, b)));
    }

    private static double Orientation(Vector2d a, Vector2d b, Vector2d c) =>
        ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));

    internal static double PointSegmentDistance(Vector2d p, Vector2d a, Vector2d b)
    {
        var ab = new Vector2d(b.X - a.X, b.Y - a.Y);
        var lengthSquared = (ab.X * ab.X) + (ab.Y * ab.Y);
        var t = lengthSquared == 0 ? 0 : Math.Clamp((((p.X - a.X) * ab.X) + ((p.Y - a.Y) * ab.Y)) / lengthSquared, 0, 1);
        var closest = new Vector2d(a.X + (ab.X * t), a.Y + (ab.Y * t));
        return Math.Sqrt(((p.X - closest.X) * (p.X - closest.X)) + ((p.Y - closest.Y) * (p.Y - closest.Y)));
    }

    /// <summary>Reads every road object of a package manifest, rebuilds each road part as a polyline, and validates the endpoint chain.</summary>
    internal static Dictionary<string, RoadFeature> ReadRoadFeatures(string packageRoot)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(packageRoot, "manifest.json")));
        var groups = new Dictionary<string, List<(RoadObjectId Id, JsonElement Element, string StableId)>>(StringComparer.Ordinal);
        foreach (var element in document.RootElement.GetProperty("objects").EnumerateArray())
        {
            if (!element.TryGetProperty("stableId", out var stableIdElement))
            {
                continue;
            }

            var stableId = stableIdElement.GetString() ?? string.Empty;
            if (!stableId.StartsWith(RoadPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var id = ParseRoadObjectId(stableId);
            if (!groups.TryGetValue(id.FeatureId, out var list))
            {
                list = [];
                groups[id.FeatureId] = list;
            }

            list.Add((id, element, stableId));
        }

        var features = new Dictionary<string, RoadFeature>(StringComparer.Ordinal);
        foreach (var (featureId, items) in groups)
        {
            var templates = items.Select(item => item.Element.GetProperty("type").GetProperty("name").GetString() ?? string.Empty)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (templates.Length != 1)
            {
                throw new InvalidDataException($"Road {featureId} mixes templates: {string.Join(", ", templates)}");
            }

            var parts = items.GroupBy(item => item.Id.PartId, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => PartPolyline(featureId, group.Select(item => (item.Id, RoadPoint(item.Element)))))
                .ToArray();
            var objects = items
                .Select(item => new KeyValuePair<string, string>(item.StableId, item.Element.GetRawText()))
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToArray();
            features[featureId] = new RoadFeature(featureId, templates[0], parts, objects);
        }

        return features;
    }

    /// <summary>
    /// Road objects are segments: index i carries Start(i) and End(i), and End(i) equals Start(i+1).
    /// The polyline is Start(min) through Start(max) followed by End(max).
    /// </summary>
    private static IReadOnlyList<Vector2d> PartPolyline(string featureId, IEnumerable<(RoadObjectId Id, Vector2d Point)> segments)
    {
        var starts = new SortedDictionary<int, Vector2d>();
        var ends = new SortedDictionary<int, Vector2d>();
        foreach (var (id, point) in segments)
        {
            var target = id.IsStart ? starts : ends;
            if (target.ContainsKey(id.Index))
            {
                throw new InvalidDataException($"Road {featureId} part {id.PartId} repeats index {id.Index}.");
            }

            target[id.Index] = point;
        }

        if (starts.Count == 0 || starts.Count != ends.Count)
        {
            throw new InvalidDataException($"Road {featureId} part has unmatched endpoints.");
        }

        var first = starts.Keys.Min();
        var last = starts.Keys.Max();
        if (last - first + 1 != starts.Count)
        {
            throw new InvalidDataException($"Road {featureId} part indices are not contiguous.");
        }

        var polyline = new List<Vector2d>(starts.Count + 1);
        for (var index = first; index <= last; index++)
        {
            if (!starts.TryGetValue(index, out var start) || !ends.TryGetValue(index, out var end))
            {
                throw new InvalidDataException($"Road {featureId} index {index} lacks an endpoint.");
            }

            if (index < last)
            {
                if (!starts.TryGetValue(index + 1, out var nextStart)
                    || Math.Abs(end.X - nextStart.X) > RoadEndpointToleranceGameUnits
                    || Math.Abs(end.Y - nextStart.Y) > RoadEndpointToleranceGameUnits)
                {
                    throw new InvalidDataException($"Road {featureId} index {index} End does not meet index {index + 1} Start.");
                }
            }

            polyline.Add(start);
            if (index == last)
            {
                polyline.Add(end);
            }
        }

        return polyline;
    }

    private static Vector2d RoadPoint(JsonElement element) =>
        new(element.GetProperty("x").GetProperty("value").GetDouble(), element.GetProperty("y").GetProperty("value").GetDouble());

    /// <summary>
    /// Compares road features of the off and on packages against the clipping decisions: the kept set,
    /// clipped and removed ids, output pieces, and identical objects for every road without a decision.
    /// </summary>
    internal static RoadGateResult AssertRoadGate(
        IReadOnlyDictionary<string, RoadFeature> off,
        IReadOnlyDictionary<string, RoadFeature> on,
        IReadOnlyList<RoadDecision> decisions,
        IReadOnlyList<PlanarPolygon> lots,
        double metersPerGameUnit)
    {
        var insideById = on.ToDictionary(
            pair => pair.Key,
            pair => InsideMeters(pair.Value, lots, metersPerGameUnit),
            StringComparer.Ordinal);
        var kept = insideById.Where(pair => pair.Value > RoadInsideMinimumMeters)
            .Select(pair => pair.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var keptDecisions = decisions.Where(decision => decision.Decision.StartsWith("kept-", StringComparison.Ordinal))
            .Select(decision => decision.Id)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var keptDifference = keptDecisions.Except(kept, StringComparer.Ordinal).Concat(kept.Except(keptDecisions, StringComparer.Ordinal)).ToArray();
        Assert.True(keptDifference.Length == 0,
            $"Roads with more than {RoadInsideMinimumMeters} m inside a parking lot differ from the receipt kept set: {string.Join(", ", keptDifference)}.");

        var keeps = new List<RoadKeep>();
        foreach (var decision in decisions.Where(decision => decision.Decision.StartsWith("kept-", StringComparison.Ordinal)).OrderBy(decision => decision.Id, StringComparer.Ordinal))
        {
            var inside = insideById[decision.Id];
            var tolerance = Math.Max(RoadInsideRelativeTolerance * decision.InsideMeters, RoadInsideAbsoluteToleranceMeters);
            Assert.True(Math.Abs(inside - decision.InsideMeters) <= tolerance,
                $"Kept road {decision.Id} inside {inside:F3} m, receipt {decision.InsideMeters:F3} m (tolerance {tolerance:F3} m).");
            keeps.Add(new RoadKeep(decision.Id, decision.Decision, inside, decision.InsideMeters));
        }

        var pieces = new HashSet<string>(StringComparer.Ordinal);
        var removedIds = new List<string>();
        foreach (var decision in decisions.Where(decision => !decision.Decision.StartsWith("kept-", StringComparison.Ordinal)))
        {
            Assert.False(on.ContainsKey(decision.Id), $"{decision.Decision} road {decision.Id} is still present as a whole road in the on package.");
            if (decision.Decision == "removed")
            {
                Assert.Empty(decision.OutputIds);
            }

            removedIds.Add(decision.Id);
            foreach (var output in decision.OutputIds)
            {
                Assert.True(on.ContainsKey(output), $"Output piece {output} of {decision.Id} is missing from the on package.");
                pieces.Add(output);
            }
        }

        var decisionIds = new HashSet<string>(decisions.Select(decision => decision.Id), StringComparer.Ordinal);
        var addedOnly = on.Keys.Except(off.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var pieceDifference = addedOnly.Except(pieces, StringComparer.Ordinal).Concat(pieces.Except(addedOnly, StringComparer.Ordinal)).ToArray();
        Assert.True(pieceDifference.Length == 0, $"Road features only in the on package are not exactly the clipped output pieces: {string.Join(", ", pieceDifference)}.");

        var checkedCount = 0;
        foreach (var (featureId, feature) in off)
        {
            if (decisionIds.Contains(featureId))
            {
                checkedCount++;
                continue;
            }

            Assert.True(on.TryGetValue(featureId, out var onFeature), $"Road {featureId} has no decision but is missing from the on package.");
            Assert.True(feature.Objects.SequenceEqual(onFeature!.Objects),
                $"Road {featureId} has no decision but its objects differ between off and on.");
            checkedCount++;
        }

        var insideAfter = insideById.Values.Sum();
        return new RoadGateResult(keeps, insideAfter, checkedCount, decisions.Count);
    }

    private static double InsideMeters(RoadFeature feature, IReadOnlyList<PlanarPolygon> lots, double metersPerGameUnit)
    {
        double total = 0;
        foreach (var part in feature.Parts)
        {
            foreach (var lot in lots)
            {
                total += PolylineInsideLength(part, lot);
            }
        }

        return total * metersPerGameUnit;
    }

    private static IEnumerable<IReadOnlyList<Vector2d>> RingsOf(PlanarPolygon polygon)
    {
        yield return polygon.Outer;
        foreach (var hole in polygon.Holes)
        {
            yield return hole;
        }
    }

    private static bool EvenOddContains(IReadOnlyList<Vector2d> ring, Vector2d point)
    {
        var inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            var a = ring[i];
            var b = ring[j];
            if ((a.Y > point.Y) != (b.Y > point.Y)
                && point.X < ((b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static double Cross(Vector2d a, Vector2d b) => (a.X * b.Y) - (a.Y * b.X);
}
