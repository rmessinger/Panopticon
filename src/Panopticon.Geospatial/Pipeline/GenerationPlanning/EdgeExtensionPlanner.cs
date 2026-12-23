using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Valid;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Projection;

namespace Panopticon.Geospatial.Pipeline.GenerationPlanning;

/// <summary>
/// Searches an outward offset for each map edge of the original grid so that no very-large
/// building is cut by the final rectangle. Each edge is searched independently over lattice
/// steps of <see cref="ChunkLayout.SampleSpacingGameUnits"/> game units. A candidate line is
/// rejected when any polygon of a very-large building strictly straddles the infinite line.
/// Pure and deterministic: no I/O and no shared state.
/// </summary>
internal static class EdgeExtensionPlanner
{
    private const string CleabsAttribute = "cleabs";

    // Absorbs floating-point round-off when the cap is a whole number of steps.
    private const double StepRatioTolerance = 1e-9;

    /// <summary>
    /// Plans edge extensions for the building features against <paramref name="originalGrid"/>.
    /// Returns null after adding error diagnostics when any candidate building cannot be
    /// projected, so no very-large building is dropped silently.
    /// </summary>
    public static EdgeExtensionPlan? Plan(
        IReadOnlyList<GeospatialFeature> features,
        LocalMapGrid originalGrid,
        ICoordinateTransformer transformer,
        EdgeExtensionOptions options,
        GeoDiagnosticBag diagnostics,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(originalGrid);
        ArgumentNullException.ThrowIfNull(transformer);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(diagnostics);

        cancellationToken.ThrowIfCancellationRequested();

        var metersPerGameUnit = originalGrid.Transform.MetersPerGameUnit;
        var stepMeters = ChunkLayout.SampleSpacingGameUnits * metersPerGameUnit;
        if (!double.IsFinite(stepMeters) || stepMeters <= 0d)
        {
            throw new ArgumentOutOfRangeException(
                nameof(originalGrid),
                metersPerGameUnit,
                "The grid's metersPerGameUnit must yield a positive finite lattice step.");
        }

        var maxSteps = MaxStepsWithinCap(options.MaxExtensionMeters, stepMeters);
        var original = OriginalRectangle(originalGrid);

        var buildings = CollectVeryLargeBuildings(
            features,
            originalGrid.ProjectedCoordinateSystem,
            transformer,
            options.VeryLargeAreaSquareMeters,
            diagnostics,
            cancellationToken,
            out var projectionFailed);

        if (projectionFailed)
        {
            return null;
        }

        var encountered = new bool[buildings.Count];
        var west = SearchEdge(EdgeExtensionEdge.West, original.MinX, -1d, vertical: true, stepMeters, maxSteps, buildings, encountered, cancellationToken);
        var east = SearchEdge(EdgeExtensionEdge.East, original.MaxX, 1d, vertical: true, stepMeters, maxSteps, buildings, encountered, cancellationToken);
        var south = SearchEdge(EdgeExtensionEdge.South, original.MinY, -1d, vertical: false, stepMeters, maxSteps, buildings, encountered, cancellationToken);
        var north = SearchEdge(EdgeExtensionEdge.North, original.MaxY, 1d, vertical: false, stepMeters, maxSteps, buildings, encountered, cancellationToken);

        var final = new Bounds(
            original.MinX - west.ExtensionMeters,
            original.MinY - south.ExtensionMeters,
            original.MaxX + east.ExtensionMeters,
            original.MaxY + north.ExtensionMeters);

        var originalGeometry = RectangleGeometry(original);
        var finalGeometry = RectangleGeometry(final);
        var buildingDecisions = new List<EdgeExtensionBuildingDecision>();
        var finalCutKeys = new List<string>();
        for (var i = 0; i < buildings.Count; i++)
        {
            var building = buildings[i];
            if (!TryIsCut(building, original, originalGeometry, diagnostics, out var originallyCut)
                || !TryIsCut(building, final, finalGeometry, diagnostics, out var finallyCut))
            {
                return null;
            }

            if (!encountered[i] && !originallyCut && !finallyCut)
            {
                continue;
            }

            var disposition = finallyCut
                ? EdgeExtensionBuildingDisposition.Clipped
                : EdgeExtensionBuildingDisposition.Captured;
            buildingDecisions.Add(new EdgeExtensionBuildingDecision(
                building.SourceId,
                building.FeatureId,
                building.AreaSquareMeters,
                originallyCut,
                finallyCut,
                disposition));

            if (finallyCut)
            {
                finalCutKeys.Add(KeyOf(building));
            }
        }

        return new EdgeExtensionPlan(
            [west, east, south, north],
            buildingDecisions,
            finalCutKeys.ToFrozenSet(StringComparer.Ordinal));
    }

    private static EdgeExtensionEdgeDecision SearchEdge(
        EdgeExtensionEdge edge,
        double originalLine,
        double direction,
        bool vertical,
        double stepMeters,
        int maxSteps,
        IReadOnlyList<CandidateBuilding> buildings,
        bool[] encountered,
        CancellationToken cancellationToken)
    {
        for (var steps = 0; steps <= maxSteps; steps++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var extensionMeters = steps * stepMeters;
            var line = originalLine + (direction * extensionMeters);

            var clear = true;
            for (var i = 0; i < buildings.Count; i++)
            {
                if (Straddles(buildings[i], line, vertical))
                {
                    encountered[i] = true;
                    clear = false;
                }
            }

            if (clear)
            {
                return new EdgeExtensionEdgeDecision(edge, steps, extensionMeters, Capped: false);
            }
        }

        // No candidate through the cap is clear: the edge stays at its original position.
        return new EdgeExtensionEdgeDecision(edge, 0, 0d, Capped: true);
    }

    private static bool Straddles(CandidateBuilding building, double line, bool vertical)
    {
        foreach (var bounds in building.PolygonBounds)
        {
            var min = vertical ? bounds.MinX : bounds.MinY;
            var max = vertical ? bounds.MaxX : bounds.MaxY;

            // Strict on both sides: touching the line is not a cut.
            if (min < line && line < max)
            {
                return true;
            }
        }

        return false;
    }

    // A polygon is cut when its source has a vertex outside the rectangle (bounding box extends
    // beyond it) and its area has positive-area intersection with the rectangle. Bounding-box
    // overlap alone is not enough: a polygon that only touches the rectangle at a corner or edge
    // has no surviving part and is not cut.
    private static bool TryIsCut(
        CandidateBuilding building,
        Bounds rectangle,
        Geometry rectangleGeometry,
        GeoDiagnosticBag diagnostics,
        out bool cut)
    {
        cut = false;
        foreach (var polygon in building.Polygons)
        {
            var bounds = polygon.Bounds;
            var overlaps = bounds.MaxX > rectangle.MinX
                && bounds.MinX < rectangle.MaxX
                && bounds.MaxY > rectangle.MinY
                && bounds.MinY < rectangle.MaxY;
            var extendsOutside = bounds.MinX < rectangle.MinX
                || bounds.MaxX > rectangle.MaxX
                || bounds.MinY < rectangle.MinY
                || bounds.MaxY > rectangle.MaxY;

            if (!overlaps || !extendsOutside)
            {
                continue;
            }

            Geometry intersection;
            try
            {
                intersection = polygon.Geometry.Intersection(rectangleGeometry);
            }
            catch (Exception ex) when (ex is TopologyException or ArgumentException)
            {
                diagnostics.Add(new GeoDiagnostic(
                    FeatureDiagnosticCodes.FeatureOverlayFailed,
                    GeoStage.Generate,
                    GeoSeverity.Error,
                    $"Edge extension overlay failed for building '{building.SourceId}/{building.FeatureId}': {ex.Message}",
                    detail: ex));
                return false;
            }

            if (intersection.Area > 0d)
            {
                cut = true;

                return true;
            }
        }

        return true;
    }

    private static Geometry RectangleGeometry(Bounds rectangle)
    {
        return GeometryFactory.Default.CreatePolygon(
        [
            new Coordinate(rectangle.MinX, rectangle.MinY),
            new Coordinate(rectangle.MaxX, rectangle.MinY),
            new Coordinate(rectangle.MaxX, rectangle.MaxY),
            new Coordinate(rectangle.MinX, rectangle.MaxY),
            new Coordinate(rectangle.MinX, rectangle.MinY),
        ]);
    }

    // Builds the validated NTS polygon used for the cut overlay. Invalid topology is reported,
    // never repaired, so a false receipt cannot be produced from it.
    private static bool TryBuildNtsPolygon(
        Vector2d[] outer,
        IReadOnlyList<Vector2d[]> holes,
        GeospatialFeature feature,
        GeoDiagnosticBag diagnostics,
        out Polygon polygon)
    {
        polygon = null!;
        var shell = ClosedCoordinates(outer);
        if (shell is null)
        {
            AddTopologyError(feature, "a polygon outer ring has fewer than three distinct positions", diagnostics);
            return false;
        }

        var holeCoordinates = new LinearRing[holes.Count];
        for (var i = 0; i < holes.Count; i++)
        {
            var hole = ClosedCoordinates(holes[i]);
            if (hole is null)
            {
                AddTopologyError(feature, "a polygon hole ring has fewer than three distinct positions", diagnostics);
                return false;
            }

            holeCoordinates[i] = GeometryFactory.Default.CreateLinearRing(hole);
        }

        try
        {
            var candidate = GeometryFactory.Default.CreatePolygon(GeometryFactory.Default.CreateLinearRing(shell), holeCoordinates);
            var validator = new IsValidOp(candidate);
            if (validator.ValidationError is { } error)
            {
                AddTopologyError(feature, $"topology is invalid ({error.Message})", diagnostics);
                return false;
            }

            polygon = candidate;

            return true;
        }
        catch (Exception ex) when (ex is TopologyException or ArgumentException)
        {
            diagnostics.Add(new GeoDiagnostic(
                FeatureDiagnosticCodes.FeatureInvalidTopology,
                GeoStage.Generate,
                GeoSeverity.Error,
                $"Edge extension could not build polygon for building '{feature.SourceId}/{feature.FeatureId}': {ex.Message}",
                detail: ex));

            return false;
        }
    }

    private static Coordinate[]? ClosedCoordinates(Vector2d[] ring)
    {
        var distinct = new List<Coordinate>(ring.Length + 1);
        foreach (var point in ring)
        {
            var coordinate = new Coordinate(point.X, point.Y);
            if (distinct.Count > 0 && distinct[^1].Equals2D(coordinate))
            {
                continue;
            }

            distinct.Add(coordinate);
        }

        if (distinct.Count > 1 && distinct[0].Equals2D(distinct[^1]))
        {
            distinct.RemoveAt(distinct.Count - 1);
        }

        if (distinct.Count < 3)
        {
            return null;
        }

        distinct.Add(new Coordinate(distinct[0]));

        return distinct.ToArray();
    }

    private static void AddTopologyError(GeospatialFeature feature, string reason, GeoDiagnosticBag diagnostics)
    {
        diagnostics.Add(new GeoDiagnostic(
            FeatureDiagnosticCodes.FeatureInvalidTopology,
            GeoStage.Generate,
            GeoSeverity.Error,
            $"Edge extension rejects building '{feature.SourceId}/{feature.FeatureId}': {reason}; rework the source geometry."));
    }

    private static List<CandidateBuilding> CollectVeryLargeBuildings(
        IReadOnlyList<GeospatialFeature> features,
        CoordinateSystemId target,
        ICoordinateTransformer transformer,
        double thresholdSquareMeters,
        GeoDiagnosticBag diagnostics,
        CancellationToken cancellationToken,
        out bool projectionFailed)
    {
        projectionFailed = false;
        var groups = new Dictionary<(string SourceId, string FeatureId), CandidateBuilding>();

        foreach (var feature in features)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!IsBuildingCandidate(feature))
            {
                continue;
            }

            var polygons = new List<GeoPolygon>();
            CollectPolygons(feature.Geometry, polygons);

            foreach (var polygon in polygons)
            {
                if (!TryProjectPolygon(polygon, feature, target, transformer, diagnostics, out var projected))
                {
                    projectionFailed = true;
                    continue;
                }

                var key = (feature.SourceId, feature.FeatureId);
                if (!groups.TryGetValue(key, out var building))
                {
                    building = new CandidateBuilding(feature.SourceId, feature.FeatureId);
                    groups.Add(key, building);
                }

                building.AddPolygon(projected.Bounds, projected.AreaSquareMeters, projected.Geometry);
            }
        }

        if (projectionFailed)
        {
            return [];
        }

        return groups.Values
            .Where(building => building.AreaSquareMeters >= thresholdSquareMeters)
            .OrderBy(building => building.SourceId, StringComparer.Ordinal)
            .ThenBy(building => building.FeatureId, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsBuildingCandidate(GeospatialFeature feature) =>
        feature.Geometry is GeoPolygon or GeoMultiGeometry
        && feature.Attributes.TryGetValue(CleabsAttribute, out var cleabs)
        && !string.IsNullOrEmpty(cleabs);

    private static void CollectPolygons(GeoGeometry geometry, List<GeoPolygon> polygons)
    {
        switch (geometry)
        {
            case GeoPolygon polygon:
                polygons.Add(polygon);
                break;
            case GeoMultiGeometry multi:
                foreach (var child in multi.Geometries)
                {
                    CollectPolygons(child, polygons);
                }

                break;
        }
    }

    private static bool TryProjectPolygon(
        GeoPolygon polygon,
        GeospatialFeature feature,
        CoordinateSystemId target,
        ICoordinateTransformer transformer,
        GeoDiagnosticBag diagnostics,
        out ProjectedPolygon projected)
    {
        projected = default;

        if (!TryProjectRing(polygon.OuterRing, feature, target, transformer, diagnostics, out var outer))
        {
            return false;
        }

        var area = Math.Abs(SignedTwiceArea(outer)) / 2d;
        var holes = new List<Vector2d[]>(polygon.InnerRings.Count);
        foreach (var hole in polygon.InnerRings)
        {
            if (!TryProjectRing(hole, feature, target, transformer, diagnostics, out var projectedHole))
            {
                return false;
            }

            holes.Add(projectedHole);
            area -= Math.Abs(SignedTwiceArea(projectedHole)) / 2d;
        }

        if (!TryBuildNtsPolygon(outer, holes, feature, diagnostics, out var geometry))
        {
            return false;
        }

        projected = new ProjectedPolygon(BoundsOf(outer), area, geometry);

        return true;
    }

    private static bool TryProjectRing(
        GeoRing ring,
        GeospatialFeature feature,
        CoordinateSystemId target,
        ICoordinateTransformer transformer,
        GeoDiagnosticBag diagnostics,
        out Vector2d[] projected)
    {
        projected = new Vector2d[ring.Positions.Count];

        for (var i = 0; i < projected.Length; i++)
        {
            if (!TryProjectPosition(ring.Positions[i].Coordinate, feature, target, transformer, diagnostics, out var point))
            {
                return false;
            }

            projected[i] = point;
        }

        return true;
    }

    private static bool TryProjectPosition(
        Vector2d point,
        GeospatialFeature feature,
        CoordinateSystemId target,
        ICoordinateTransformer transformer,
        GeoDiagnosticBag diagnostics,
        out Vector2d projected)
    {
        var source = feature.CoordinateSystem;

        if (source == target)
        {
            projected = point;

            return true;
        }

        var failure = string.Empty;
        Exception? detail = null;

        if (transformer is WgsTransverseMercatorTransformer concrete)
        {
            if (!concrete.TryTransform(point, source, target, out projected, out var diagnostic))
            {
                diagnostics.Add(diagnostic);
                return false;
            }
        }
        else
        {
            try
            {
                projected = transformer.Transform(point, source, target);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                failure = ex.Message;
                detail = ex;
                projected = default;
            }
        }

        if (failure.Length == 0 && (!double.IsFinite(projected.X) || !double.IsFinite(projected.Y)))
        {
            failure = "the projected coordinate is not finite";
        }

        if (failure.Length == 0)
        {
            return true;
        }

        diagnostics.Add(new GeoDiagnostic(
            GeoDiagnosticCodes.CoordinatesFailure,
            GeoStage.Coordinates,
            GeoSeverity.Error,
            $"Edge extension could not project building '{feature.SourceId}/{feature.FeatureId}' from {source} to {target}: {failure}",
            detail: detail));

        return false;
    }

    // Translating to the first vertex avoids cancellation at large projected origins.
    private static double SignedTwiceArea(Vector2d[] ring)
    {
        if (ring.Length < 3)
        {
            return 0d;
        }

        var origin = ring[0];
        var twiceArea = 0d;
        for (var i = 1; i < ring.Length - 1; i++)
        {
            var ax = ring[i].X - origin.X;
            var ay = ring[i].Y - origin.Y;
            var bx = ring[i + 1].X - origin.X;
            var by = ring[i + 1].Y - origin.Y;
            twiceArea += (ax * by) - (bx * ay);
        }

        return twiceArea;
    }

    private static Bounds BoundsOf(Vector2d[] ring)
    {
        var minX = ring[0].X;
        var minY = ring[0].Y;
        var maxX = minX;
        var maxY = minY;
        foreach (var point in ring)
        {
            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }

        return new Bounds(minX, minY, maxX, maxY);
    }

    private static Bounds OriginalRectangle(LocalMapGrid grid)
    {
        var origin = grid.Transform.OriginEastingNorthing;
        var spanMeters = ChunkLayout.ChunkSpanGameUnits * grid.Transform.MetersPerGameUnit;

        return new Bounds(
            origin.X,
            origin.Y,
            origin.X + (grid.ChunksX * spanMeters),
            origin.Y + (grid.ChunksY * spanMeters));
    }

    private static int MaxStepsWithinCap(double maxExtensionMeters, double stepMeters)
    {
        var ratio = maxExtensionMeters / stepMeters;
        var rounded = Math.Round(ratio);
        var steps = Math.Abs(ratio - rounded) <= StepRatioTolerance * Math.Max(1d, ratio)
            ? rounded
            : Math.Floor(ratio);

        return (int)Math.Min(steps, int.MaxValue);
    }

    private static string KeyOf(CandidateBuilding building) => $"{building.SourceId}/{building.FeatureId}";

    private readonly record struct Bounds(double MinX, double MinY, double MaxX, double MaxY);

    private readonly record struct ProjectedPolygon(Bounds Bounds, double AreaSquareMeters, Polygon Geometry);

    private readonly record struct CandidatePolygon(Bounds Bounds, Polygon Geometry);

    private sealed class CandidateBuilding
    {
        private readonly List<CandidatePolygon> _polygons = [];

        public CandidateBuilding(string sourceId, string featureId)
        {
            SourceId = sourceId;
            FeatureId = featureId;
        }

        public string SourceId { get; }

        public string FeatureId { get; }

        public double AreaSquareMeters { get; private set; }

        public IReadOnlyList<CandidatePolygon> Polygons => _polygons;

        public IEnumerable<Bounds> PolygonBounds => _polygons.Select(polygon => polygon.Bounds);

        public void AddPolygon(Bounds bounds, double areaSquareMeters, Polygon geometry)
        {
            _polygons.Add(new CandidatePolygon(bounds, geometry));
            AreaSquareMeters += areaSquareMeters;
        }
    }
}
