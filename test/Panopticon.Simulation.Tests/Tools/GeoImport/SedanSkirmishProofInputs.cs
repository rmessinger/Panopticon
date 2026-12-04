using System.Collections.Generic;
using Panopticon.Geospatial.Preview;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>One declared skirmish slot: its faction template, map-local start in game units, and whether a human plays it.</summary>
internal sealed record SedanSkirmishSlotInput(int Slot, string FactionTemplateName, double GameX, double GameY, bool IsHuman);

/// <summary>The player move order issued to a live unit of the slot, toward a map-local target in game units.</summary>
internal sealed record SedanSkirmishMoveOrder(int Slot, double TargetGameX, double TargetGameY);

/// <summary>A site with optional frozen LiDAR truth in metres; the game position is map-local.</summary>
internal sealed record SedanSkirmishSiteInput(string Id, double? TruthMeters, double GameX, double GameY);

/// <summary>An imagery control as the prepared manifest declares it: WGS 84 longitude and latitude, expected colour, and per-channel tolerance in bytes. The flow resolves the map-local position.</summary>
internal sealed record SedanSkirmishImageryInput(string Name, double? Longitude, double? Latitude, int R, int G, int B, int ToleranceBytes);

/// <summary>Inputs of one skirmish proof run. Defaults follow the frozen Sedan proof protocol.</summary>
internal sealed class SedanSkirmishProofInputs
{
    public required string Scope { get; init; }

    public required string ManifestPath { get; init; }

    public required PreviewTextureMap TextureMap { get; init; }

    public required string MapName { get; init; }

    public required IReadOnlyList<SedanSkirmishSlotInput> Slots { get; init; }

    public required SedanSkirmishMoveOrder MoveOrder { get; init; }

    public IReadOnlyList<SedanSkirmishSiteInput> Sites { get; init; } = [];

    public IReadOnlyList<SedanSkirmishImageryInput> ImageryControls { get; init; } = [];

    public double SiteBudgetALimitMeters { get; init; } = SedanProofBudgets.EngineeringLimitMeters;

    public int LogicFrames { get; init; } = 300;

    public int CaptureStride { get; init; } = 10;

    public float CameraHeight { get; init; } = 300f;
}
