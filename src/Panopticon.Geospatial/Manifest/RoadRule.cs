using System.Collections.Generic;

namespace Panopticon.Geospatial.Manifest;

/// <summary>
/// One opt-in native road rule: every line feature of one source becomes engine road
/// segments, one adjacent RoadStart/RoadEnd placed-object pair per line segment. Segments
/// that share an endpoint join, so the engine meshes bends, junctions and ends. Placement
/// is visual only.
/// </summary>
/// <param name="SourceId">Exact source id whose line features become roads.</param>
/// <param name="RoadTemplate">
/// Engine road template name (a <c>Road</c> block of the installed game's Roads.ini); must
/// be one of <see cref="VerifiedTemplateNames"/>.
/// </param>
/// <param name="TemplateAttribute">
/// Optional feature attribute whose value, when present, names the road template for that
/// feature instead of <paramref name="RoadTemplate"/>; the value must also be verified.
/// </param>
public sealed record RoadRule(
    string SourceId,
    string RoadTemplate = "TwoLane",
    string? TemplateAttribute = null)
{
    public const string DefaultRoadTemplate = "TwoLane";

    /// <summary>
    /// Road template names read from the installed Generals INI.big Data/INI/Roads.ini;
    /// every other name is rejected.
    /// </summary>
    public static readonly IReadOnlyList<string> VerifiedTemplateNames =
    [
        "Cobblestone",
        "DirtPath1",
        "DirtPath2",
        "DirtPath2Leaves",
        "DirtRoad",
        "DirtRoad2",
        "DirtRoad3",
        "DirtRoad4",
        "DirtRoad5",
        "DirtRoadSnow",
        "DirtRoadTracks",
        "DirtRoadTracks2",
        "DirtRoadTracks3",
        "FourLane",
        "FourLaneDark",
        "GrassStrip",
        "GrassStripSnow",
        "GravelRoad",
        "GravelRoadSnow",
        "ParkingLines",
        "SandRoad1",
        "Sidewalk",
        "Sidewalk2",
        "Sidewalk3",
        "Sidewalk4",
        "TrainTrack",
        "TrainTrack2",
        "TrainTrack3",
        "TwoLane",
        "TwoLaneDark",
        "TwoLaneDarkDotted",
        "TwoLaneOld",
        "TwoLaneOld2",
        "TwoLaneOld2Snow",
        "TwoLaneOld3",
        "TwoLaneOld3Snow",
    ];
}
