using System;
using System.Collections.Generic;

namespace Panopticon.Geospatial.Pipeline.GenerationPlanning;

/// <summary>Map edges. Numeric values index <see cref="EdgeExtensionPlan.EdgeDecisions"/>.</summary>
internal enum EdgeExtensionEdge
{
    West = 0,
    East = 1,
    South = 2,
    North = 3,
}

/// <summary>Packaging disposition of an edge-affected very-large building.</summary>
internal enum EdgeExtensionBuildingDisposition
{
    /// <summary>Not cut by the final map rectangle; packaging keeps it whole.</summary>
    Captured,

    /// <summary>Cut by the final map rectangle; packaging retains it clipped.</summary>
    Clipped,
}

/// <summary>
/// Final offset of one edge. <see cref="Steps"/> counts lattice steps outward; <see cref="ExtensionMeters"/>
/// equals Steps times the step length. <see cref="Capped"/> marks an edge with no valid offset
/// through the cap; its offset is then zero.
/// </summary>
internal sealed record EdgeExtensionEdgeDecision(EdgeExtensionEdge Edge, int Steps, double ExtensionMeters, bool Capped);

/// <summary>
/// Decision for one very-large building (keyed by SourceId and FeatureId) that is cut by the
/// original or final rectangle, or that straddles a rejected candidate line.
/// </summary>
internal sealed record EdgeExtensionBuildingDecision(
    string SourceId,
    string FeatureId,
    double UnclippedAreaSquareMeters,
    bool OriginallyCut,
    bool FinallyCut,
    EdgeExtensionBuildingDisposition Disposition);

/// <summary>
/// Result of <see cref="EdgeExtensionPlanner"/>. Edge decisions are ordered West, East, South,
/// North. Building decisions are ordered ordinally by SourceId, then FeatureId.
/// <see cref="FinalCutBuildingKeys"/> holds the "SourceId/FeatureId" keys of final-cut buildings
/// that packaging must retain clipped.
/// </summary>
internal sealed record EdgeExtensionPlan
{
    public EdgeExtensionPlan(
        IReadOnlyList<EdgeExtensionEdgeDecision> edgeDecisions,
        IReadOnlyList<EdgeExtensionBuildingDecision> buildingDecisions,
        IReadOnlySet<string> finalCutBuildingKeys)
    {
        ArgumentNullException.ThrowIfNull(edgeDecisions);
        ArgumentNullException.ThrowIfNull(buildingDecisions);
        ArgumentNullException.ThrowIfNull(finalCutBuildingKeys);

        if (edgeDecisions.Count != 4)
        {
            throw new ArgumentException("Exactly four edge decisions are required.", nameof(edgeDecisions));
        }

        for (var i = 0; i < edgeDecisions.Count; i++)
        {
            if (edgeDecisions[i].Edge != (EdgeExtensionEdge)i)
            {
                throw new ArgumentException("Edge decisions must be ordered West, East, South, North.", nameof(edgeDecisions));
            }
        }

        EdgeDecisions = edgeDecisions;
        BuildingDecisions = buildingDecisions;
        FinalCutBuildingKeys = finalCutBuildingKeys;
    }

    public IReadOnlyList<EdgeExtensionEdgeDecision> EdgeDecisions { get; }

    public IReadOnlyList<EdgeExtensionBuildingDecision> BuildingDecisions { get; }

    public IReadOnlySet<string> FinalCutBuildingKeys { get; }

    public EdgeExtensionEdgeDecision Edge(EdgeExtensionEdge edge) => EdgeDecisions[(int)edge];
}
