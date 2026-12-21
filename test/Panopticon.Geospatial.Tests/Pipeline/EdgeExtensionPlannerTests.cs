#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Pipeline.GenerationPlanning;
using Panopticon.Geospatial.Projection;
using Xunit;
using static Panopticon.Geospatial.Tests.Pipeline.PlanTestSupport;

namespace Panopticon.Geospatial.Tests.Pipeline;

/// <summary>
/// Fixtures use a single-chunk original grid at origin (1000, 2000) in the extent CRS, which
/// is also the target CRS, so projection is the identity. With metersPerGameUnit 1 the map
/// rectangle is W 1000, E 2280, S 2000, N 3280 and the lattice step is 10 m.
/// </summary>
public class EdgeExtensionPlannerTests
{
    private const double OriginEasting = 1000d;
    private const double OriginNorthing = 2000d;
    private const double ChunkSpanGameUnits = 1280d;

    // 1. Nearest lattice step and boundary touch.
    [Fact]
    public void NearestStep_ChoosesOneStepWhenOneStepClearsTheCut()
    {
        var grid = Grid();
        var plan = Plan(grid, Building("src", "A", Rect(999d, 2100d, 1100d, 2900d)));

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
        var west = plan.Edge(EdgeExtensionEdge.West);
        Assert.Equal(10d, west.ExtensionMeters);
        Assert.False(west.Capped);

        var decision = Assert.Single(plan.BuildingDecisions);
        Assert.True(decision.OriginallyCut);
        Assert.False(decision.FinallyCut);
        Assert.Equal(EdgeExtensionBuildingDisposition.Captured, decision.Disposition);
        Assert.Empty(plan.FinalCutBuildingKeys);
    }

    [Fact]
    public void BoundaryTouch_CandidateLineTouchingBuildingIsNotACut()
    {
        // Straddles the original line (1000) and touches the one-step line (990) exactly.
        var grid = Grid();
        var plan = Plan(grid, Building("src", "A", Rect(990d, 2100d, 1100d, 2900d)));

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
        Assert.Equal(EdgeExtensionBuildingDisposition.Captured, Assert.Single(plan.BuildingDecisions).Disposition);
    }

    // 2. Each of W, E, S, N moves independently.
    [Fact]
    public void WestEdge_MovesIndependently()
    {
        var plan = Plan(Grid(), Building("src", "A", Rect(999d, 2100d, 1100d, 2900d)));

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
    }

    [Fact]
    public void EastEdge_MovesIndependently()
    {
        // Straddles the east line (2280); the one-step line (2290) is clear.
        var plan = Plan(Grid(), Building("src", "A", Rect(2200d, 2100d, 2281d, 2900d)));

        AssertSteps(plan, west: 0, east: 1, south: 0, north: 0);
        Assert.Equal(10d, plan.Edge(EdgeExtensionEdge.East).ExtensionMeters);
    }

    [Fact]
    public void SouthEdge_MovesIndependently()
    {
        // Straddles the south line (2000); the one-step line (1990) is clear.
        var plan = Plan(Grid(), Building("src", "A", Rect(1100d, 1999d, 1200d, 2100d)));

        AssertSteps(plan, west: 0, east: 0, south: 1, north: 0);
        Assert.Equal(10d, plan.Edge(EdgeExtensionEdge.South).ExtensionMeters);
    }

    [Fact]
    public void NorthEdge_MovesIndependently_AndRechecksEveryCandidate()
    {
        // Straddles the north line (3280) and the one-step line (3290); the two-step line
        // (3300) only touches the building, so the north edge settles at two steps.
        var plan = Plan(Grid(), Building("src", "A", Rect(1100d, 3200d, 1200d, 3300d)));

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 2);
        Assert.Equal(20d, plan.Edge(EdgeExtensionEdge.North).ExtensionMeters);
    }

    // 3. Cap fallback keeps the zero offset and marks the final-cut building for retention.
    [Fact]
    public void CapFallback_KeepsZeroOffsetAndRetainsFinalCutBuilding()
    {
        // Straddles every west candidate from 1000 down to 850 (the 150 m cap).
        var plan = Plan(Grid(), Building("src", "A", Rect(840d, 2100d, 1100d, 2900d)));

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 0);
        var west = plan.Edge(EdgeExtensionEdge.West);
        Assert.True(west.Capped);
        Assert.Equal(0d, west.ExtensionMeters);
        Assert.False(plan.Edge(EdgeExtensionEdge.East).Capped);

        var decision = Assert.Single(plan.BuildingDecisions);
        Assert.True(decision.OriginallyCut);
        Assert.True(decision.FinallyCut);
        Assert.Equal(EdgeExtensionBuildingDisposition.Clipped, decision.Disposition);
        Assert.Contains("src/A", plan.FinalCutBuildingKeys);
    }

    // Regression: the triangle's bounding box overlaps the map and extends outside it, but the
    // triangle's area lies entirely in x + y <= 3000 while the map lies in x + y >= 3000, so the
    // only shared point is the south-west corner (1000, 2000). It is not cut by either map.
    [Fact]
    public void CornerTouchTriangle_WithOverlappingBoundingBox_IsNotReportedCut()
    {
        // Cap 5 m admits no step, so both edges stay at the original rectangle: the final
        // rectangle equals the original one and the classification is isolated from the search.
        var triangle = new GeoPolygon(new GeoRing(
        [
            new GeoPosition(new Vector2d(1100d, 1900d)),
            new GeoPosition(new Vector2d(900d, 2100d)),
            new GeoPosition(new Vector2d(900d, 1900d)),
            new GeoPosition(new Vector2d(1100d, 1900d)),
        ]));
        var plan = Plan(
            Grid(),
            new EdgeExtensionOptions(maxExtensionMeters: 5d),
            Building("src", "T", triangle));

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 0);
        var decision = Assert.Single(plan.BuildingDecisions);
        Assert.False(decision.OriginallyCut);
        Assert.False(decision.FinallyCut);
        Assert.Equal(EdgeExtensionBuildingDisposition.Captured, decision.Disposition);
        Assert.Empty(plan.FinalCutBuildingKeys);
    }

    [Fact]
    public void SelfIntersectingBuilding_ReturnsNullWithTopologyDiagnostic()
    {
        // A bowtie: the two diagonals cross, so the polygon has no defined cut status.
        var bowtie = new GeoPolygon(new GeoRing(
        [
            new GeoPosition(new Vector2d(900d, 1900d)),
            new GeoPosition(new Vector2d(1100d, 2100d)),
            new GeoPosition(new Vector2d(1100d, 1900d)),
            new GeoPosition(new Vector2d(900d, 2100d)),
            new GeoPosition(new Vector2d(900d, 1900d)),
        ]));
        var diagnostics = new GeoDiagnosticBag();

        var plan = EdgeExtensionPlanner.Plan(
            [Building("src", "X", bowtie)],
            Grid(),
            new WgsTransverseMercatorTransformer(),
            new EdgeExtensionOptions(),
            diagnostics);

        Assert.Null(plan);
        Assert.Contains(diagnostics.Items, diagnostic => diagnostic.Code == FeatureDiagnosticCodes.FeatureInvalidTopology);
    }

    [Fact]
    public void CapBoundary_CapEqualToOneStepAllowsOneStep()
    {
        var plan = Plan(
            Grid(),
            new EdgeExtensionOptions(maxExtensionMeters: 10d),
            Building("src", "A", Rect(999d, 2100d, 1100d, 2900d)));

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
        Assert.False(plan.Edge(EdgeExtensionEdge.West).Capped);
    }

    [Fact]
    public void CapBelowOneStep_IsCappedImmediately()
    {
        var plan = Plan(
            Grid(),
            new EdgeExtensionOptions(maxExtensionMeters: 5d),
            Building("src", "A", Rect(999d, 2100d, 1100d, 2900d)));

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 0);
        Assert.True(plan.Edge(EdgeExtensionEdge.West).Capped);
    }

    // 4. A candidate that newly cuts a second building keeps searching; both are reported.
    [Fact]
    public void NewlyCutSecondBuilding_KeepsSearchingAndReportsBothBuildings()
    {
        // A straddles the original line only. B straddles the one-step line (990) only.
        var plan = Plan(
            Grid(),
            Building("src", "A", Rect(999d, 2100d, 1100d, 2900d)),
            Building("src", "B", Rect(985d, 2100d, 995d, 2900d)));

        AssertSteps(plan, west: 2, east: 0, south: 0, north: 0);
        var west = plan.Edge(EdgeExtensionEdge.West);
        Assert.Equal(20d, west.ExtensionMeters);
        Assert.False(west.Capped);

        Assert.Equal(2, plan.BuildingDecisions.Count);
        var first = plan.BuildingDecisions[0];
        var second = plan.BuildingDecisions[1];

        Assert.Equal("A", first.FeatureId);
        Assert.True(first.OriginallyCut);
        Assert.False(first.FinallyCut);
        Assert.Equal(EdgeExtensionBuildingDisposition.Captured, first.Disposition);

        Assert.Equal("B", second.FeatureId);
        Assert.False(second.OriginallyCut);
        Assert.False(second.FinallyCut);
        Assert.Equal(EdgeExtensionBuildingDisposition.Captured, second.Disposition);
        Assert.Equal(8000d, second.UnclippedAreaSquareMeters);
        Assert.Empty(plan.FinalCutBuildingKeys);
    }

    // 5. Threshold and cleabs candidate semantics.
    [Fact]
    public void ExactlyThreshold_IsVeryLarge()
    {
        // Unclipped area 2 * 500 = 1000 exactly; only the part east of 1000 lies in the map.
        var plan = Plan(Grid(), Building("src", "A", Rect(999d, 2000d, 1001d, 2500d)));

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
        var decision = Assert.Single(plan.BuildingDecisions);
        Assert.Equal(1000d, decision.UnclippedAreaSquareMeters);
    }

    [Fact]
    public void BelowThreshold_IsIgnored()
    {
        // Area 2 * 499.5 = 999 straddles the original line but is not very large.
        var plan = Plan(Grid(), Building("src", "A", Rect(999d, 2000d, 1001d, 2499.5d)));

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 0);
        Assert.Empty(plan.BuildingDecisions);
    }

    [Fact]
    public void BuildingWithoutCleabs_IsNotACandidate()
    {
        var feature = new GeospatialFeature(
            "src",
            "A",
            Rect(999d, 2100d, 1100d, 2900d),
            ExtentCrs,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["cleabs"] = string.Empty });
        var plan = Plan(Grid(), feature);

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 0);
        Assert.Empty(plan.BuildingDecisions);
    }

    // 6. Multi-part area grouping and no artificial straddle across disconnected parts.
    [Fact]
    public void DisconnectedParts_AreNotStraddledAsOneUnion()
    {
        // The union bounding box [900, 1100] straddles 1000, but each part lies on one side.
        var multi = new GeoMultiGeometry([Rect(900d, 2100d, 990d, 2900d), Rect(1010d, 2100d, 1100d, 2900d)]);
        var plan = Plan(Grid(), Building("src", "M", multi));

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 0);
        Assert.False(plan.Edge(EdgeExtensionEdge.West).Capped);
        Assert.Empty(plan.BuildingDecisions);
    }

    [Fact]
    public void MultiPartArea_IsSummedAcrossPolygonsOfOneFeature()
    {
        // Each part is 500 m2; the building total of 1000 m2 is very large.
        var multi = new GeoMultiGeometry([Rect(999d, 2000d, 1001d, 2250d), Rect(999d, 2250d, 1001d, 2500d)]);
        var plan = Plan(Grid(), Building("src", "M", multi));

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
        var decision = Assert.Single(plan.BuildingDecisions);
        Assert.Equal(1000d, decision.UnclippedAreaSquareMeters);
        Assert.True(decision.OriginallyCut);
    }

    [Fact]
    public void MultiPartArea_IsSummedAcrossFeaturesWithOneFeatureId()
    {
        var first = Building("src", "M", Rect(999d, 2000d, 1001d, 2250d));
        var second = Building("src", "M", Rect(999d, 2250d, 1001d, 2500d));
        var plan = Plan(Grid(), first, second);

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
        Assert.Equal(1000d, Assert.Single(plan.BuildingDecisions).UnclippedAreaSquareMeters);
    }

    [Fact]
    public void Holes_AreSubtractedFromArea()
    {
        // Outer 2 * 525 = 1050 minus a 1 * 100 hole leaves 950: not very large.
        var polygon = new GeoPolygon(
            RectRing(999d, 2000d, 1001d, 2525d),
            [RectRing(999.5d, 2100d, 1000.5d, 2200d)]);
        var plan = Plan(Grid(), Building("src", "H", polygon));

        AssertSteps(plan, west: 0, east: 0, south: 0, north: 0);
        Assert.Empty(plan.BuildingDecisions);
    }

    [Fact]
    public void CustomMetersPerGameUnit_ChangesTheLatticeStep()
    {
        // With 3.048 m per game unit the step is 30.48 m. The candidate at 969.52 m does not
        // cut the building starting at 975 m, so one step suffices (1 m per unit would need 3).
        const double metersPerGameUnit = 3.048d;
        var grid = Grid(metersPerGameUnit);
        var plan = Plan(grid, Building("src", "A", Rect(975d, 2100d, 1100d, 2900d)));

        AssertSteps(plan, west: 1, east: 0, south: 0, north: 0);
        Assert.Equal(10d * metersPerGameUnit, plan.Edge(EdgeExtensionEdge.West).ExtensionMeters, 9);
    }

    // 7. Invalid options and cancellation.
    [Fact]
    public void InvalidOptions_AreRejected()
    {
        foreach (var value in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new EdgeExtensionOptions(value, 150d));
            Assert.Throws<ArgumentOutOfRangeException>(() => new EdgeExtensionOptions(1000d, value));
        }
    }

    [Fact]
    public void DefaultOptions_MatchNamedDefaults()
    {
        var options = new EdgeExtensionOptions();

        Assert.Equal(1000d, options.VeryLargeAreaSquareMeters);
        Assert.Equal(150d, options.MaxExtensionMeters);
    }

    [Fact]
    public void Cancellation_ThrowsOperationCanceled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => EdgeExtensionPlanner.Plan(
            [Building("src", "A", Rect(999d, 2100d, 1100d, 2900d))],
            Grid(),
            new WgsTransverseMercatorTransformer(),
            new EdgeExtensionOptions(),
            new GeoDiagnosticBag(),
            cancellation.Token));
    }

    [Fact]
    public void ProjectionFailure_ReportsDiagnosticAndReturnsNull()
    {
        // The building is in a CRS the transformer rejects; it must not be silently dropped.
        var feature = new GeospatialFeature(
            "src",
            "A",
            Rect(999d, 2100d, 1100d, 2900d),
            CoordinateSystemId.FromEpsg(2154),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["cleabs"] = "BATI" });
        var diagnostics = new GeoDiagnosticBag();

        var plan = EdgeExtensionPlanner.Plan(
            [feature],
            Grid(),
            new RejectingTransformer(),
            new EdgeExtensionOptions(),
            diagnostics);

        Assert.Null(plan);
        Assert.True(diagnostics.HasErrors);
        Assert.Contains(diagnostics.Items, diagnostic => diagnostic.Code == GeoDiagnosticCodes.CoordinatesFailure);
    }

    private static LocalMapGrid Grid(double metersPerGameUnit = 1d)
    {
        var span = ChunkSpanGameUnits * metersPerGameUnit;
        var extent = Rect(OriginEasting, OriginNorthing, OriginEasting + span, OriginNorthing + span);
        var diagnostics = new GeoDiagnosticBag();
        var grid = LocalMapGrid.Create(
            extent,
            ExtentCrs,
            ImportManifest(metersPerGameUnit: metersPerGameUnit),
            new WgsTransverseMercatorTransformer(),
            diagnostics);

        Assert.False(diagnostics.HasErrors);
        Assert.NotNull(grid);

        return grid!;
    }

    private static EdgeExtensionPlan Plan(LocalMapGrid grid, params GeospatialFeature[] features)
    {
        return Plan(grid, new EdgeExtensionOptions(), features);
    }

    private static EdgeExtensionPlan Plan(LocalMapGrid grid, EdgeExtensionOptions options, params GeospatialFeature[] features)
    {
        var diagnostics = new GeoDiagnosticBag();
        var plan = EdgeExtensionPlanner.Plan(features, grid, new WgsTransverseMercatorTransformer(), options, diagnostics);

        Assert.False(diagnostics.HasErrors);
        Assert.NotNull(plan);

        return plan!;
    }

    private static void AssertSteps(EdgeExtensionPlan plan, int west, int east, int south, int north)
    {
        Assert.Equal(west, plan.Edge(EdgeExtensionEdge.West).Steps);
        Assert.Equal(east, plan.Edge(EdgeExtensionEdge.East).Steps);
        Assert.Equal(south, plan.Edge(EdgeExtensionEdge.South).Steps);
        Assert.Equal(north, plan.Edge(EdgeExtensionEdge.North).Steps);
    }

    private static GeospatialFeature Building(string sourceId, string featureId, GeoGeometry geometry)
    {
        return new GeospatialFeature(
            sourceId,
            featureId,
            geometry,
            ExtentCrs,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["cleabs"] = "BATI" + featureId });
    }

    private static GeoPolygon Rect(double minX, double minY, double maxX, double maxY)
    {
        return new GeoPolygon(RectRing(minX, minY, maxX, maxY));
    }

    private static GeoRing RectRing(double minX, double minY, double maxX, double maxY)
    {
        return new GeoRing(
        [
            new GeoPosition(new Vector2d(minX, minY)),
            new GeoPosition(new Vector2d(maxX, minY)),
            new GeoPosition(new Vector2d(maxX, maxY)),
            new GeoPosition(new Vector2d(minX, maxY)),
            new GeoPosition(new Vector2d(minX, minY)),
        ]);
    }

    private sealed class RejectingTransformer : ICoordinateTransformer
    {
        public Vector2d Transform(Vector2d point, CoordinateSystemId source, CoordinateSystemId target)
        {
            throw new NotSupportedException("The fixture transformer rejects every projection.");
        }
    }
}
