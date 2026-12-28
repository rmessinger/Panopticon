namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Card WI-M3-01: the authored reference-roster conversion constants, mirrored in
/// <c>ee2-reference-validation.json</c> and <c>capture-ee2-reference-roster.json</c>;
/// <c>Ee2ModelScaleTests</c> asserts the two stay identical. Derivation: the tile footprints and
/// mesh measurements (epoch-15 infantry standing mesh 20.08 units, light-tank hull 100.94;
/// infantry SizeX 0.125 tile = 6.25 units against a 5.50 mesh width; tank SizeX 0.7 tile = 35
/// against 39.30; artillery SizeX 1 tile = 50 against 37.57) are pre-cutover importer units,
/// which were feet (the importer converted meters to feet by 3.28084). Generals scale is 3.6501
/// game units per meter (G10 Crusader hull anchor). The constants are calibration numbers, not
/// measured physical sizes. Current importer output is in meters, and one tile is 15.24 of them.
/// </summary>
public static class Ee2ReferenceScale
{
    /// <summary>
    /// Legacy game units per EE2 tile: 50 pre-cutover units x 0.36501 = 18.2505, a calibration
    /// number. Converted to meters once: 18.2505 x 0.3048 = 5.5627524 m per tile.
    /// </summary>
    public const double GameUnitsPerSourceDistance = 18.2505;

    /// <summary>
    /// Plain ratio applied once to current importer output (meters). 0.36501 = 0.1 x 3.6501 is a
    /// calibration number, not a measured size. One tile is 15.24 importer meters, so
    /// 15.24 x 0.36501 = 5.5627524 m.
    /// </summary>
    public const double GameUnitsPerSourceModelUnit = 0.36501;

    /// <summary>Pre-cutover importer units (feet) per tile; 15.24 current importer meters.</summary>
    public const double SourceModelUnitsPerSourceDistance = 50;
}
