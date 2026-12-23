#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Projection;
using Panopticon.Geospatial.Sampling;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Geospatial.Tests.Payload;

/// <summary>
/// Actual lattice dimensions on the geospatial grid: LocalMapGrid defaults and the
/// Extend offsets, plus a staged payload whose grid declares explicit lattice
/// dimensions, proving the reader's height and imagery samplers use the actual
/// dimensions instead of the chunk-padded ones.
/// </summary>
public class GridLatticeDimensionTests
{
    private const int MeterPrecision = 6;

    private const double OriginEasting = 100000d;

    private const double OriginNorthing = 6000000d;

    private const int ChunksX = 2;

    private const int ChunksY = 1;

    private const int LatticeWidth = 130;

    private const int LatticeHeight = 129;

    private const int PixelsPerSample = 1;

    private static readonly WgsTransverseMercatorTransformer Transformer = new();

    private static readonly CoordinateSystemId Tm4 = CoordinateSystemId.TransverseMercator(4d, 1d, 0d, 0d);

    [Fact]
    public void ExtendWestOnly_ShiftsTheOriginAndWidthWhileTheActualEastEdgeStaysFixed()
    {
        var grid = CreateGrid(chunks: 1, metersPerGameUnit: 2d);
        var diagnostics = new GeoDiagnosticBag();

        var extended = grid.Extend(5, 0, 0, 0, diagnostics);

        Assert.NotNull(extended);
        Assert.Empty(diagnostics.Items);
        Assert.Equal(2, extended!.ChunksX);
        Assert.Equal(1, extended.ChunksY);
        Assert.Equal(134, extended.LatticeWidth);
        Assert.Equal(129, extended.LatticeHeight);
        Assert.Equal(1330d, extended.MapWidthGameUnits);
        Assert.Equal(1280d, extended.MapHeightGameUnits);
        Assert.Equal(20d, extended.SampleSpacingMeters);

        // The origin moved west by 5 * 20 m while the actual east edge stays at the
        // original chunk edge: the far sample is exactly the old east corner.
        var origin = extended.Transform.OriginEastingNorthing;
        Assert.Equal(99900d, origin.X, MeterPrecision);
        Assert.Equal(OriginNorthing, origin.Y, MeterPrecision);
        Assert.Equal(OriginEasting + 2560d, extended.SampleToProjected(133, 0).X, MeterPrecision);
        Assert.Equal(99900d, extended.SampleToProjected(0, 0).X, MeterPrecision);

        // The transform values carry over unchanged.
        Assert.Equal(grid.ProjectedCoordinateSystem, extended.ProjectedCoordinateSystem);
        Assert.Equal(grid.Transform.SourceCoordinateSystems, extended.Transform.SourceCoordinateSystems);
        Assert.Equal(2d, extended.Transform.MetersPerGameUnit);
        Assert.Equal(grid.Transform.VerticalDatum, extended.Transform.VerticalDatum);
        Assert.Equal(grid.Transform.VerticalOriginMeters, extended.Transform.VerticalOriginMeters);
        Assert.Equal(grid.Transform.VerticalExaggeration, extended.Transform.VerticalExaggeration);
    }

    [Fact]
    public void ExtendIndependentEdges_MoveOnlyTheirOwnEdgesAndExtendThePlayableBounds()
    {
        var hole = Ring((100100d, 6000100d), (100300d, 6000100d), (100300d, 6000300d), (100100d, 6000300d), (100100d, 6000100d));
        var grid = CreateGrid(chunks: 2, holes: [hole]);

        var extended = grid.Extend(3, 4, 2, 7, new GeoDiagnosticBag());

        Assert.NotNull(extended);
        Assert.Equal(3, extended!.ChunksX);
        Assert.Equal(3, extended.ChunksY);
        Assert.Equal(264, extended.LatticeWidth);
        Assert.Equal(266, extended.LatticeHeight);

        // Each edge moved only by its own offset; the opposite edges stay fixed.
        Assert.Equal(OriginEasting - 30d, extended.SampleToProjected(0, 0).X, MeterPrecision);
        Assert.Equal(OriginEasting + 2560d + 40d, extended.SampleToProjected(263, 0).X, MeterPrecision);
        Assert.Equal(OriginNorthing - 20d, extended.SampleToProjected(0, 0).Y, MeterPrecision);
        Assert.Equal(OriginNorthing + 2560d + 70d, extended.SampleToProjected(0, 265).Y, MeterPrecision);

        // The playable outer rectangle is the original bounding box shifted by the same
        // offsets, with the projected holes preserved.
        var outer = extended.PlayableArea.OuterRing.Positions;
        Assert.Equal(5, outer.Count);
        Assert.Equal(OriginEasting - 30d, outer[0].Coordinate.X, MeterPrecision);
        Assert.Equal(OriginNorthing - 20d, outer[0].Coordinate.Y, MeterPrecision);
        Assert.Equal(OriginEasting + 2560d + 40d, outer[1].Coordinate.X, MeterPrecision);
        Assert.Equal(OriginNorthing + 2560d + 70d, outer[2].Coordinate.Y, MeterPrecision);
        var retained = Assert.Single(extended.PlayableArea.InnerRings);
        AssertRingsEqual(hole, retained);
    }

    [Fact]
    public void ExtendBeyondThePerAxisSampleMaximum_IsRejectedWithAnOverflowDiagnostic()
    {
        var grid = CreateGrid();
        var diagnostics = new GeoDiagnosticBag();
        var westSteps = (PayloadGridDefinition.MaxChunksPerAxis * ChunkLayout.IntervalsPerChunk) - ChunkLayout.IntervalsPerChunk + 1;

        var extended = grid.Extend(westSteps, 0, 0, 0, diagnostics);

        Assert.Null(extended);
        var diagnostic = Assert.Single(diagnostics.Items);
        Assert.Equal(GeoDiagnosticCodes.CoordinatesExtentOverflow, diagnostic.Code);
        Assert.Equal(GeoStage.Coordinates, diagnostic.Stage);
        Assert.Contains("supported maximum", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtendAboveMaxChunkCount_IsRejectedWithAGenerateDiagnostic()
    {
        var grid = CreateGrid();
        var diagnostics = new GeoDiagnosticBag();

        var extended = grid.Extend(128, 0, 0, 0, diagnostics, new GeospatialImportLimits(MaxChunkCount: 1));

        Assert.Null(extended);
        var diagnostic = Assert.Single(diagnostics.Items);
        Assert.Equal(GeoDiagnosticCodes.GenerateFailure, diagnostic.Code);
        Assert.Equal(GeoStage.Generate, diagnostic.Stage);
        Assert.Contains("2 x 1 = 2", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("maxChunkCount", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtendNegativeOffsetsThrow()
    {
        var grid = CreateGrid();

        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Extend(-1, 0, 0, 0, new GeoDiagnosticBag()));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Extend(0, -1, 0, 0, new GeoDiagnosticBag()));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Extend(0, 0, -1, 0, new GeoDiagnosticBag()));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Extend(0, 0, 0, -1, new GeoDiagnosticBag()));
    }

    [Fact]
    public void SampleToProjected_CoversTheFullChunkRectanglePlusApron()
    {
        var extended = CreateGrid(chunks: 1).Extend(5, 0, 0, 0, new GeoDiagnosticBag());

        Assert.NotNull(extended);
        Assert.Equal(2, extended!.ChunksX);
        Assert.Equal(134, extended.LatticeWidth);

        // Generation addresses every stored sample of both covering chunks: the far apron
        // sample sits at global 2 * 128 + 1 = 257, far beyond the actual 133-interval edge.
        var origin = extended.Transform.OriginEastingNorthing;
        Assert.Equal(origin.X + (257 * 10d), extended.SampleToProjected(257, 0).X);
        Assert.Equal(origin.Y + (129 * 10d), extended.SampleToProjected(0, 129).Y);

        Assert.Throws<ArgumentOutOfRangeException>(() => extended.SampleToProjected(258, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => extended.SampleToProjected(0, 130));
    }

    [Fact]
    public void ExtendFiniteGuardCoversTheFullChunkTailNotOnlyTheActualEdge()
    {
        // The extent stays a modest 1280 m square while metersPerGameUnit 1.3e305 makes one
        // sample spacing 1.3e306 m: Create succeeds, and extending one step west grows the
        // covering grid to two chunks, whose apron sample at global 257 overflows projected
        // space while the actual 130th sample stays finite. Extend must reject before any
        // chunk generation runs.
        var extent = ProjectedSquare(OriginEasting, OriginNorthing, 1280d, 1280d);
        var grid = LocalMapGrid.Create(extent, Tm4, CreateManifest(1.3e305), Transformer, new GeoDiagnosticBag());

        Assert.NotNull(grid);
        Assert.Equal(1, grid!.ChunksX);

        var diagnostics = new GeoDiagnosticBag();

        var extended = grid.Extend(1, 0, 0, 0, diagnostics);

        Assert.Null(extended);
        var diagnostic = Assert.Single(diagnostics.Items);
        Assert.Equal(GeoDiagnosticCodes.CoordinatesExtentOverflow, diagnostic.Code);
        Assert.Equal(GeoStage.Coordinates, diagnostic.Stage);
        Assert.Contains("not finite", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PayloadReaderHeightSampling_UsesTheActualEdgeAndRejectsTheChunkPaddedTail()
    {
        using var payload = new StagedPayload(withImagery: false);
        using var reader = GeneratedMapPayloadReader.Open(payload.Root, new GeoDiagnosticBag());

        Assert.NotNull(reader);
        Assert.Equal(1290d, reader!.Metadata.Grid.MapWidthGameUnits);

        // The actual east edge at 1290 game units samples the partial final chunk.
        Assert.True(reader.TrySampleHeight(1290d, 640d, out var gameZ, new GeoDiagnosticBag()));
        Assert.Equal(1193.25d, gameZ, MeterPrecision);

        // The old seam stays samplable.
        Assert.True(reader.TrySampleHeight(1280d, 640d, out var seamZ, new GeoDiagnosticBag()));
        Assert.Equal(1192d, seamZ, MeterPrecision);

        // 1295 lies inside the chunk-padded rectangle (2560 wide) but beyond the actual
        // edge, so the sampler must reject it with a typed diagnostic.
        var diagnostics = new GeoDiagnosticBag();
        Assert.False(reader.TrySampleHeight(1295d, 640d, out _, diagnostics));
        var diagnostic = Assert.Single(diagnostics.Items);
        Assert.Contains("outside the map rectangle", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PayloadReaderImagerySampling_UsesTheActualEdgeAndRejectsTheChunkPaddedTail()
    {
        using var payload = new StagedPayload(withImagery: true);
        using var reader = GeneratedMapPayloadReader.Open(payload.Root, new GeoDiagnosticBag());

        Assert.NotNull(reader);

        // The exact pixel center (1285, 635) resolves global pixel column 128 = chunk (1, 0)
        // local column 0, png row 64.
        Assert.True(reader!.TrySampleImagery(1285d, 635d, out var value, new GeoDiagnosticBag()));
        Assert.Equal(new RgbaValue(1, 64, 0, 255), value);

        var diagnostics = new GeoDiagnosticBag();
        Assert.False(reader.TrySampleImagery(1295d, 635d, out _, diagnostics));
        var diagnostic = Assert.Single(diagnostics.Items);
        Assert.Contains("outside the map rectangle", diagnostic.Message, StringComparison.Ordinal);
    }

    private static LocalMapGrid CreateGrid(
        int chunks = 1,
        double metersPerGameUnit = 1d,
        IReadOnlyList<GeoRing>? holes = null)
    {
        var spanMeters = chunks * ChunkLayout.ChunkSpanGameUnits * metersPerGameUnit;
        var extent = ProjectedSquare(OriginEasting, OriginNorthing, spanMeters, spanMeters, holes);
        var grid = LocalMapGrid.Create(extent, Tm4, CreateManifest(metersPerGameUnit), Transformer, new GeoDiagnosticBag());

        Assert.NotNull(grid);
        Assert.Equal(chunks, grid!.ChunksX);
        Assert.Equal(chunks, grid.ChunksY);

        return grid;
    }

    private static GeospatialImportManifest CreateManifest(double metersPerGameUnit)
    {
        return new GeospatialImportManifest
        {
            Sources =
            [
                new ManifestSource("extent", ManifestSourceKind.Kml, "area.kml", ManifestSourceRole.Extent),
                new ManifestSource("dem", ManifestSourceKind.Geotiff, "dem.tif", ManifestSourceRole.Elevation, "EGM96"),
            ],
            TargetCoordinateSystem = new TargetCoordinateSystemSpec(ManifestCrsKind.TransverseMercator, CentralMeridianDegrees: 4d),
            MetersPerGameUnit = metersPerGameUnit,
            DefaultMaterial = "grass",
            MaxScaleError = 0.001d,
        };
    }

    private static GeoPolygon ProjectedSquare(double west, double south, double width, double height, IReadOnlyList<GeoRing>? holes = null)
    {
        return new GeoPolygon(
            Ring(
                (west, south),
                (west + width, south),
                (west + width, south + height),
                (west, south + height),
                (west, south)),
            holes);
    }

    private static GeoRing Ring(params (double X, double Y)[] positions)
    {
        var ring = new List<GeoPosition>(positions.Length + 1);
        foreach (var (x, y) in positions)
        {
            ring.Add(new GeoPosition(new Vector2d(x, y)));
        }

        ring.Add(ring[0]);
        return new GeoRing(ring);
    }

    private static void AssertRingsEqual(GeoRing expected, GeoRing actual)
    {
        Assert.Equal(expected.Positions.Count, actual.Positions.Count);
        for (var i = 0; i < expected.Positions.Count; i++)
        {
            Assert.Equal(expected.Positions[i].Coordinate.X, actual.Positions[i].Coordinate.X);
            Assert.Equal(expected.Positions[i].Coordinate.Y, actual.Positions[i].Coordinate.Y);
        }
    }

    /// <summary>Analytic terrain height over the global lattice, in game units.</summary>
    private static float GlobalHeight(long latticeX, long latticeY)
    {
        return (float)(1000d + (1.25d * latticeX) + (0.5d * latticeY));
    }

    private static byte[] ImageryPng(int chunkX, int chunkY, int pixelsPerAxis)
    {
        using var image = new Image<Rgba32>(pixelsPerAxis, pixelsPerAxis);

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < pixelsPerAxis; y++)
            {
                var row = accessor.GetRowSpan(y);

                for (var x = 0; x < pixelsPerAxis; x++)
                {
                    row[x] = new Rgba32((byte)((x + chunkX) % 256), (byte)((y + chunkY) % 256), (byte)((x * y) % 256), 255);
                }
            }
        });

        using var stream = new MemoryStream();
        image.SaveAsPng(stream);

        return stream.ToArray();
    }

    /// <summary>
    /// One staged payload directory on disk: the fixed <see cref="ChunksX"/> by
    /// <see cref="ChunksY"/> chunk grid with the explicit <see cref="LatticeWidth"/> by
    /// <see cref="LatticeHeight"/> lattice, removed on dispose.
    /// </summary>
    private sealed class StagedPayload : IDisposable
    {
        public StagedPayload(bool withImagery)
        {
            Root = Path.Combine(Path.GetTempPath(), "panopticon-lattice-tests-" + Guid.NewGuid().ToString("N"));
            var diagnostics = new GeoDiagnosticBag();
            var writer = GeneratedMapPayloadWriter.Create(Root, [], diagnostics);
            Assert.NotNull(writer);
            Assert.False(diagnostics.HasErrors);

            using (writer)
            {
                var palette = new MaterialPalette(["grass", "dirt", "rock"]);
                var pixelsPerAxis = ChunkLayout.IntervalsPerChunk * PixelsPerSample;
                var descriptors = new List<PayloadChunkDescriptor>();

                for (var chunkY = 0; chunkY < ChunksY; chunkY++)
                {
                    for (var chunkX = 0; chunkX < ChunksX; chunkX++)
                    {
                        var terrain = writer.WriteTerrain(new TerrainChunk(chunkX, chunkY, TerrainHeights(chunkX, chunkY)));
                        var materials = writer.WriteMaterial(new MaterialChunk(chunkX, chunkY, palette, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
                        var masks = writer.WriteMask(new TerrainMaskChunk(chunkX, chunkY, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
                        var imagery = withImagery
                            ? writer.WriteImagery(new ImageryChunk(chunkX, chunkY, pixelsPerAxis, ImageryPng(chunkX, chunkY, pixelsPerAxis)))
                            : null;

                        Assert.NotNull(terrain);
                        Assert.NotNull(materials);
                        Assert.NotNull(masks);
                        Assert.Equal(withImagery, imagery is not null);

                        descriptors.Add(new PayloadChunkDescriptor(chunkX, chunkY, terrain!, materials!, masks!, imagery));
                    }
                }

                var metadata = new GeneratedMapPayloadMetadata(
                    new PayloadGridDefinition(
                        ChunksX,
                        ChunksY,
                        Transform(),
                        PlayableArea(),
                        withImagery ? PixelsPerSample : null,
                        new SlopeThresholds(45d, 15d),
                        LatticeWidth,
                        LatticeHeight),
                    palette,
                    [],
                    new string('3', 64),
                    [],
                    descriptors);

                var payloadSha256Hex = writer.WriteMetadata(metadata);
                Assert.NotNull(payloadSha256Hex);
                Assert.True(writer.WriteReport(CleanReport(metadata, payloadSha256Hex!)));
                Assert.True(writer.TryCommit());
            }
        }

        public string Root { get; }

        public void Dispose()
        {
            Directory.Delete(Root, recursive: true);
        }

        private static GeospatialMapTransform Transform()
        {
            return new GeospatialMapTransform(
                [CoordinateSystemId.Wgs84],
                CoordinateSystemId.Utm(31, northernHemisphere: true),
                new Vector2d(500000d, 6000000d),
                metersPerGameUnit: 1d,
                verticalDatum: "EGM96",
                verticalOriginMeters: 0d,
                verticalExaggeration: 1d);
        }

        private static GeoPolygon PlayableArea()
        {
            var width = (LatticeWidth - 1) * (double)ChunkLayout.SampleSpacingGameUnits;
            var height = (LatticeHeight - 1) * (double)ChunkLayout.SampleSpacingGameUnits;

            return new GeoPolygon(
                Ring(
                    (500000d, 6000000d),
                    (500000d + width, 6000000d),
                    (500000d + width, 6000000d + height),
                    (500000d, 6000000d + height),
                    (500000d, 6000000d)));
        }

        private static float[] TerrainHeights(int chunkX, int chunkY)
        {
            var stored = ChunkLayout.StoredPointsPerChunkAxis;
            var heights = new float[stored * stored];

            for (var storedY = 0; storedY < stored; storedY++)
            {
                for (var storedX = 0; storedX < stored; storedX++)
                {
                    var latticeX = (chunkX * ChunkLayout.IntervalsPerChunk) + storedX - 1;
                    var latticeY = (chunkY * ChunkLayout.IntervalsPerChunk) + storedY - 1;
                    heights[(storedY * stored) + storedX] = GlobalHeight(latticeX, latticeY);
                }
            }

            return heights;
        }

        private static GeneratedMapPayloadReport CleanReport(GeneratedMapPayloadMetadata metadata, string payloadSha256Hex)
        {
            var counts = new Dictionary<GeneratedFeatureKind, long>();
            foreach (var kind in Enum.GetValues<GeneratedFeatureKind>())
            {
                counts[kind] = 0;
            }

            foreach (var feature in metadata.Features)
            {
                counts[feature.Kind]++;
            }

            return new GeneratedMapPayloadReport(
                [new PayloadDiagnostic("GEO-VAL-001", GeoStage.Validate, GeoSeverity.Info, "Control points matched.")],
                new PayloadTerrainGenerationSummary(
                    SamplingSummary(metadata.Grid.ChunksX * metadata.Grid.ChunksY * 64L),
                    metadata.Grid.ChunksX * (long)metadata.Grid.ChunksY,
                    GlobalHeight(-1, -1),
                    GlobalHeight(metadata.Grid.ChunksX * ChunkLayout.IntervalsPerChunk, metadata.Grid.ChunksY * ChunkLayout.IntervalsPerChunk)),
                new PayloadMaskGenerationSummary(45d, 15d, 1d, metadata.Grid.ChunksX * (long)metadata.Grid.ChunksY, 10, 20, 5, 15, 1, 2, 3, 4),
                new PayloadFeatureGenerationSummary(
                    metadata.Features.Count,
                    [.. Enum.GetValues<GeneratedFeatureKind>().Select(kind => new PayloadFeatureKindCount(kind, counts[kind]))]),
                [new PayloadValidationCheck("payload", "chunk-inventory", PayloadValidationStatus.Passed, message: "Inventory complete.")],
                payloadSha256Hex);
        }

        private static PayloadSamplingSummary SamplingSummary(long sampleCount)
        {
            var counts = new Dictionary<SampleKernel, long>();
            foreach (var kernel in Enum.GetValues<SampleKernel>())
            {
                counts[kernel] = kernel == SampleKernel.Nearest ? sampleCount : 0;
            }

            return new PayloadSamplingSummary(
                sampleCount,
                0,
                0,
                0,
                [.. Enum.GetValues<SampleKernel>().Select(kernel => new PayloadKernelSampleCount(kernel, counts[kernel]))],
                new PayloadObservedRanges(
                    gsdRatioX: new PayloadObservedRange(0.98d, 1.02d),
                    gsdRatioY: new PayloadObservedRange(0.97d, 1.03d)));
        }
    }
}
