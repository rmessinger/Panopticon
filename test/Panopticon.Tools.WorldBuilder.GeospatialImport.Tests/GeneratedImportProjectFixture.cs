using System;
using System.Globalization;
using System.IO;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Projection;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Synthetic 2x2-chunk generated-map import project derived from the Simulation.Tests
/// CycleMapFixture: the same closed-form plane DEM, KML extent, waypoints, plaza, and two
/// authored building footprints carrying cleabs/hauteur, plus a uint8 RGB ortho GeoTIFF over
/// the DEM grid so the generated payload carries imagery. One manifest; the cleabs-stripped
/// variant is dropped so buildings are always generated.
/// </summary>
public sealed class GeneratedImportProjectFixture : IDisposable
{
    public const double ExtentMeters = (2 * ChunkLayout.ChunkSpanGameUnits) - 1d;

    public const double SampleSpacingGameUnits = ChunkLayout.SampleSpacingGameUnits;

    public const double Easting0 = 500000d;

    public const double Northing0 = 6000000d;

    public const double Building1MinX = 100d;

    public const double Building1MinY = 100d;

    public const double Building1MaxX = 220d;

    public const double Building1MaxY = 160d;

    public const double Building2MinX = 1400d;

    public const double Building2MinY = 1400d;

    public const double Building2MaxX = 1500d;

    public const double Building2MaxY = 1480d;

    public const double PlazaMinX = 1595d;

    public const double PlazaMinY = 395d;

    public const double PlazaMaxX = 2005d;

    public const double PlazaMaxY = 805d;

    private const int DemCells = (2 * ChunkLayout.IntervalsPerChunk) + (2 * ChunkLayout.ApronSamplesPerSide) + 3;

    private const double DemCellSizeMeters = SampleSpacingGameUnits;

    private static readonly WgsTransverseMercatorTransformer Transformer = new();

    private GeneratedImportProjectFixture(string root)
    {
        Root = root;
    }

    public string Root { get; }

    public string ManifestPath => Path.Combine(Root, "manifest.json");

    /// <summary>
    /// The overlapping-mappings variant: identical to <see cref="ManifestPath"/> with the
    /// plaza passability rule listed twice. The converter's documented overlapping-mappings
    /// case drops the repeated emissions of one source part and reports them as
    /// GEO-PKG-008, the synthetic project's real stable-ID diagnostic source.
    /// </summary>
    public string OverlappingMappingManifestPath => Path.Combine(Root, "manifest-overlap.json");

    public static GeneratedImportProjectFixture Create()
    {
        var fixture = new GeneratedImportProjectFixture(
            Path.Combine(Path.GetTempPath(), "wb-geospatial-import-tests", Guid.NewGuid().ToString("N")));

        Directory.CreateDirectory(fixture.Root);
        fixture.WriteExtentKml();
        fixture.WriteDem();
        fixture.WriteImagery();
        fixture.WriteVectorKml();
        fixture.WriteManifest();

        return fixture;
    }

    public void Dispose()
    {
        Directory.Delete(Root, recursive: true);
    }

    private static double SurfaceHeight(double relativeX, double relativeY) =>
        10d + (0.005d * relativeX) + (0.003d * relativeY);

    /// <summary>Folds a coordinate-derived channel value into 0..255 deterministically.</summary>
    private static byte Channel(int raw) => (byte)(((raw % 251) + 251) % 251);

    private void WriteExtentKml()
    {
        var ring = string.Join(
            " ",
            new[]
            {
                LonLat(0d, 0d),
                LonLat(ExtentMeters, 0d),
                LonLat(ExtentMeters, ExtentMeters),
                LonLat(0d, ExtentMeters),
                LonLat(0d, 0d),
            });

        File.WriteAllText(
            Path.Combine(Root, "area.kml"),
            Kml("<Placemark id=\"playable\"><name>area</name><Polygon><outerBoundaryIs><LinearRing><coordinates>"
                + ring
                + "</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>"));
    }

    private void WriteDem()
    {
        var directory = Path.Combine(Root, "dem");
        Directory.CreateDirectory(directory);

        var samples = new float[DemCells * DemCells];

        for (var row = 0; row < DemCells; row++)
        {
            for (var column = 0; column < DemCells; column++)
            {
                var relativeX = -20d + (column * DemCellSizeMeters);
                var relativeY = 2580d - (row * DemCellSizeMeters);
                samples[(row * DemCells) + column] = (float)SurfaceHeight(relativeX, relativeY);
            }
        }

        BclFloat32GeoTiff.Write(
            Path.Combine(directory, "dem.tif"),
            DemCells,
            DemCells,
            samples,
            originEastingWestCorner: Easting0 - 25d,
            originNorthingNorthCorner: Northing0 + 2585d,
            pixelSizeMeters: DemCellSizeMeters,
            projectedEpsg: 32631,
            verticalEpsg: 5773);
    }

    private void WriteImagery()
    {
        var directory = Path.Combine(Root, "ortho");
        Directory.CreateDirectory(directory);

        var rgb = new byte[DemCells * DemCells * 3];

        for (var row = 0; row < DemCells; row++)
        {
            for (var column = 0; column < DemCells; column++)
            {
                var x = -20d + (column * DemCellSizeMeters);
                var y = 2580d - (row * DemCellSizeMeters);
                var offset = ((row * DemCells) + column) * 3;
                rgb[offset] = Channel((int)(x / 10d));
                rgb[offset + 1] = Channel((int)(y / 10d));
                rgb[offset + 2] = 60;
            }
        }

        BclRgbGeoTiff.Write(
            Path.Combine(directory, "ortho.tif"),
            DemCells,
            DemCells,
            rgb,
            originEastingWestCorner: Easting0 - 25d,
            originNorthingNorthCorner: Northing0 + 2585d,
            pixelSizeMeters: DemCellSizeMeters,
            projectedEpsg: 32631);
    }

    private void WriteVectorKml()
    {
        var placemarks = string.Concat(
            PointPlacemark("wp1", "Player_1_Start", LonLat(1500d, 300d)),
            PointPlacemark("wp2", "Player_2_Start", LonLat(2300d, 900d)),
            PolygonPlacemark(
                "plaza",
                "plaza",
                "<ExtendedData><Data name=\"zone\"><value>plaza</value></Data></ExtendedData>",
                SquareRing(PlazaMinX, PlazaMinY, PlazaMaxX, PlazaMaxY)),
            BuildingPlacemark("BATTEST0000000001", 18d, SquareRing(Building1MinX, Building1MinY, Building1MaxX, Building1MaxY)),
            BuildingPlacemark("BATTEST0000000002", 24d, SquareRing(Building2MinX, Building2MinY, Building2MaxX, Building2MaxY)));

        File.WriteAllText(Path.Combine(Root, "features.kml"), Kml(placemarks));
    }

    private static string BuildingPlacemark(string cleabs, double heightMeters, string ring)
    {
        var extendedData = "<ExtendedData>"
            + $"<Data name=\"cleabs\"><value>{cleabs}</value></Data>"
            + $"<Data name=\"hauteur\"><value>{heightMeters.ToString(CultureInfo.InvariantCulture)}</value></Data>"
            + "</ExtendedData>";

        return $"<Placemark id=\"{cleabs}\"><name>{cleabs}</name>{extendedData}"
            + $"<Polygon><outerBoundaryIs><LinearRing><coordinates>{ring}</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>";
    }

    private static string SquareRing(double minX, double minY, double maxX, double maxY) =>
        string.Join(
            " ",
            new[]
            {
                LonLat(minX, minY),
                LonLat(maxX, minY),
                LonLat(maxX, maxY),
                LonLat(minX, maxY),
                LonLat(minX, minY),
            });

    private static string PointPlacemark(string id, string name, string coordinate) =>
        $"<Placemark id=\"{id}\"><name>{name}</name><Point><coordinates>{coordinate}</coordinates></Point></Placemark>";

    private static string PolygonPlacemark(string id, string name, string extendedData, string ring) =>
        $"<Placemark id=\"{id}\"><name>{name}</name>{extendedData}"
        + $"<Polygon><outerBoundaryIs><LinearRing><coordinates>{ring}</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark>";

    private void WriteManifest()
    {
        var manifest = $$"""
            {
              "sources": [
                { "id": "extent", "kind": "kml", "path": "area.kml", "role": "extent" },
                { "id": "dem", "kind": "geotiff", "path": "dem/dem.tif", "role": "elevation", "verticalDatum": "EGM96", "verticalAccuracyMeters": 1.5, "horizontalAccuracyMeters": 0.6 },
                { "id": "ortho", "kind": "geotiff", "path": "ortho/ortho.tif", "role": "imagery" },
                { "id": "vectors", "kind": "kml", "path": "features.kml", "role": "vector" }
              ],
              "targetCoordinateSystem": { "type": "utm", "zone": 31, "hemisphere": "north" },
              "metersPerGameUnit": 1,
              "defaultMaterial": "grass",
              "extentFeatureId": "playable",
              "verticalPolicy": { "originMeters": 0, "exaggeration": 1 },
              "rasterPolicy": { "imageryPixelsPerSample": 1 },
              "featureMappings": [
                { "sourceId": "vectors", "geometry": "point", "attribute": "name", "value": "Player_1_Start", "target": "waypoint" },
                { "sourceId": "vectors", "geometry": "point", "attribute": "name", "value": "Player_2_Start", "target": "waypoint" },
                { "sourceId": "vectors", "geometry": "polygon", "attribute": "zone", "value": "plaza", "target": "material", "material": "paved" },
                { "sourceId": "vectors", "geometry": "polygon", "attribute": "zone", "value": "plaza", "target": "passability", "passable": false }
              ]
            }
            """;
        File.WriteAllText(ManifestPath, manifest);

        // The overlap variant appends a second copy of the plaza passability rule; the
        // base manifest text is written unchanged.
        var rule = "    { \"sourceId\": \"vectors\", \"geometry\": \"polygon\", \"attribute\": \"zone\", "
            + "\"value\": \"plaza\", \"target\": \"passability\", \"passable\": false }";
        var ruleEnd = manifest.LastIndexOf(rule, StringComparison.Ordinal);
        if (ruleEnd < 0)
        {
            throw new InvalidOperationException("The plaza passability rule line was not found in the manifest text.");
        }

        File.WriteAllText(OverlappingMappingManifestPath, manifest.Insert(ruleEnd + rule.Length, ",\n" + rule));
    }

    private static string LonLat(double relativeX, double relativeY)
    {
        var world = Transformer.Transform(
            new Vector2d(Easting0 + relativeX, Northing0 + relativeY),
            CoordinateSystemId.Utm(31, northernHemisphere: true),
            CoordinateSystemId.Wgs84);

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{world.X.ToString("0.###############", CultureInfo.InvariantCulture)},{world.Y.ToString("0.###############", CultureInfo.InvariantCulture)}");
    }

    private static string Kml(string placemarks) =>
        $"<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Document>{placemarks}</Document></kml>";
}
