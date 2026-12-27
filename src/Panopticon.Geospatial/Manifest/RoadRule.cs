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
/// be one of <see cref="VerifiedGeneralsTemplateNames"/>.
/// </param>
/// <param name="TemplateAttribute">
/// Optional feature attribute whose value, when present, names the road template for that
/// feature instead of <paramref name="RoadTemplate"/>; the value must also be one of
/// <see cref="VerifiedGeneralsTemplateNames"/>.
/// </param>
/// <param name="WidthScaleAttribute">
/// Optional feature attribute whose value, when present, scales the template's road width for
/// that feature (a finite number from <see cref="MinimumWidthScale"/> to <see cref="MaximumWidthScale"/>).
/// The scale travels on both road-end objects as the runtime <c>roadWidthScale</c> property.
/// </param>
public sealed record RoadRule(
    string SourceId,
    string RoadTemplate = "TwoLane",
    string? TemplateAttribute = null,
    string? WidthScaleAttribute = null)
{
    /// <summary>
    /// Generals road template used when a road rule omits its template. The name is one of
    /// <see cref="VerifiedGeneralsTemplateNames"/>, which are read from the installed Generals Roads.ini.
    /// </summary>
    public const string DefaultGeneralsRoadTemplate = "TwoLane";

    public const double MinimumWidthScale = 0.1;

    public const double MaximumWidthScale = 4.0;

    /// <summary>
    /// Generals road template names read from the installed Generals INI.big Data/INI/Roads.ini;
    /// every other name is rejected.
    /// </summary>
    public static readonly IReadOnlyList<string> VerifiedGeneralsTemplateNames =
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
