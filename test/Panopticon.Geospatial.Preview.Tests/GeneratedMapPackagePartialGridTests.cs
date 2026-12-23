#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>
/// Partial east/north grids: a payload whose grid declares lattice dimensions smaller than
/// the chunk rectangle converts through the real converter into partial edge chunk layers,
/// passes the interchange validation, writes a package, and reloads through PackageReader
/// with the expected sizes; the whole-map preview stitches the partial final chunk without
/// the chunk-padded tail.
/// </summary>
public sealed class GeneratedMapPackagePartialGridTests
{
    private const string MapName = "partial-grid-map";

    private const int ChunksX = 2;

    private const int ChunksY = 1;

    private const int LatticeWidth = 130;

    private const int LatticeHeight = 129;

    [Fact]
    public void PartialGridConversion_WritesPartialEdgeLayersAndPackageReaderReloadsIt()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        StagePartialPayload(
            scratch.Root,
            [PreviewPayloadFixture.Waypoint("wp-alpha", 640d, 640d, 1100d, "alpha")]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var layout = result.Model!.Layout;
        Assert.Equal(LatticeWidth, layout.LatticeWidth);
        Assert.Equal(LatticeHeight, layout.LatticeHeight);
        Assert.Equal(ChunksX, layout.ChunksX);
        Assert.Equal(ChunksY, layout.ChunksY);
        Assert.Equal((uint)(LatticeWidth * LatticeHeight), layout.MapArea);
        var border = Assert.Single(layout.TerrainBorders);
        Assert.Equal((uint)(LatticeWidth - 1), border.X);
        Assert.Equal((uint)(LatticeHeight - 1), border.Y);

        // The east edge chunk is partial: 2 core columns wide. Its stored heights keep the
        // two aprons, and the seam and apron values still come from the shared lattice.
        var fullChunk = Assert.Single(layout.Chunks, chunk => chunk.Key.Cx == 0);
        Assert.Equal(131 * 131, fullChunk.Heights.Samples.Count);
        Assert.Equal(129 * 129, fullChunk.Materials!.Indices.Count);
        var edgeChunk = Assert.Single(layout.Chunks, chunk => chunk.Key.Cx == 1);
        Assert.Equal(4 * 131, edgeChunk.Heights.Samples.Count);
        Assert.Equal(2 * 129, edgeChunk.Materials!.Indices.Count);
        Assert.Equal(2 * 129, edgeChunk.Masks!.Flags.Count);
        Assert.Equal(2 * 129, edgeChunk.BaselineMasks!.Flags.Count);

        var blend = result.Model.BlendTileData!;
        Assert.Equal((uint)(LatticeWidth * LatticeHeight), blend.NumTiles);

        var reloaded = new PackageReader(target).Read();

        Assert.Equal(LatticeWidth, reloaded.Layout.LatticeWidth);
        Assert.Equal(LatticeHeight, reloaded.Layout.LatticeHeight);
        Assert.Equal((uint)(LatticeWidth * LatticeHeight), reloaded.Layout.MapArea);
        Assert.Equal(ChunksX, reloaded.Layout.ChunksX);
        Assert.Equal(ChunksY, reloaded.Layout.ChunksY);
        var reloadedFull = Assert.Single(reloaded.Layout.Chunks, chunk => chunk.Key.Cx == 0);
        Assert.Equal(131 * 131, reloadedFull.Heights.Samples.Count);
        var reloadedEdge = Assert.Single(reloaded.Layout.Chunks, chunk => chunk.Key.Cx == 1);
        Assert.Equal(4 * 131, reloadedEdge.Heights.Samples.Count);
        Assert.Equal(2 * 129, reloadedEdge.Materials!.Indices.Count);
        Assert.Equal(2 * 129, reloadedEdge.Masks!.Flags.Count);

        // Stored (1, 1) is core column 0, core row 0 of the edge chunk: lattice point
        // (128, 0); the quantized fixture value proves the trim copied the right cells.
        Assert.Equal(
            PreviewPayloadFixture.ResidentGridHeight(PreviewPayloadFixture.GlobalHeight(128, 0)),
            reloadedEdge.Heights.Samples[(1 * 4) + 1]);
    }

    [Fact]
    public void ValidatorRejectsPartialLayoutsThatKeepFullSizeEdgeLayers()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        StagePartialPayload(scratch.Root, []);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        // Restoring the payload's full-size arrays on the partial edge chunk must fail
        // validation: the layout declares a 130 x 129 lattice, so the east chunk is partial.
        var fullChunk = Assert.Single(result.Model!.Layout.Chunks, chunk => chunk.Key.Cx == 0);

        Chunk WithFullSizeLayers(Chunk chunk)
        {
            if (chunk.Key.Cx != 1)
            {
                return chunk;
            }

            return chunk with
            {
                Heights = fullChunk.Heights,
                Materials = fullChunk.Materials,
                Masks = fullChunk.Masks,
                BaselineMasks = fullChunk.BaselineMasks,
            };
        }

        var padded = result.Model with
        {
            Layout = result.Model.Layout with
            {
                Chunks = result.Model.Layout.Chunks.Select(WithFullSizeLayers).ToArray(),
            },
        };

        var diagnostics = MapInterchangeValidator.Validate(padded);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == MapInterchangeDiagnostic.HeightLength);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == MapInterchangeDiagnostic.MaterialLength);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == MapInterchangeDiagnostic.MaskLength);
    }

    [Fact]
    public void WholeMapPreview_StitchesThePartialFinalChunk()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        StagePartialPayload(
            scratch.Root,
            [
                PreviewPayloadFixture.Waypoint("wp-inside", 640d, 640d, 1100d, "inside"),
                PreviewPayloadFixture.Waypoint("wp-tail", 1500d, 640d, 1100d, "tail"),
            ]);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPreviewBuilder.Build(reader, PreviewPayloadFixture.DefaultTextureMap());

        Assert.NotNull(result.MapFile);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == GeoSeverity.Error);
        Assert.Equal(130u, result.Report!.StoredWidth);
        Assert.Equal(129u, result.Report.StoredHeight);
        Assert.Equal(0u, result.Report.BorderWidth);
        Assert.Equal(0L, result.Report.ClampedHeightSampleCount);

        // The waypoint inside the actual extent converts; the one in the chunk-padded tail
        // beyond the actual 1290-unit east edge is excluded.
        Assert.Equal(1, result.Report.ConvertedWaypointCount);
        Assert.Equal(1, result.Report.ExcludedWaypointCount);
    }

    /// <summary>
    /// Stages one complete payload with the fixed <see cref="ChunksX"/> x <see cref="ChunksY"/>
    /// chunk grid and the explicit partial <see cref="LatticeWidth"/> x <see cref="LatticeHeight"/>
    /// lattice; chunk data comes from the shared fixture lattice functions.
    /// </summary>
    private static void StagePartialPayload(string outputDirectory, List<GeneratedFeature> features)
    {
        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(outputDirectory, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);

        using (writer)
        {
            var palette = new MaterialPalette(PreviewPayloadFixture.PaletteNames);
            var descriptors = new List<PayloadChunkDescriptor>();

            for (var chunkY = 0; chunkY < ChunksY; chunkY++)
            {
                for (var chunkX = 0; chunkX < ChunksX; chunkX++)
                {
                    var terrain = writer.WriteTerrain(new TerrainChunk(chunkX, chunkY, PreviewPayloadFixture.TerrainFromLattice(chunkX, chunkY)));
                    var materials = writer.WriteMaterial(new MaterialChunk(chunkX, chunkY, palette, PreviewPayloadFixture.MaterialFromLattice(chunkX, chunkY)));
                    var masks = writer.WriteMask(new TerrainMaskChunk(chunkX, chunkY, PreviewPayloadFixture.MaskFromLattice(chunkX, chunkY)));

                    Assert.NotNull(terrain);
                    Assert.NotNull(materials);
                    Assert.NotNull(masks);

                    descriptors.Add(new PayloadChunkDescriptor(chunkX, chunkY, terrain!, materials!, masks!, null));
                }
            }

            var metadata = new GeneratedMapPayloadMetadata(
                new PayloadGridDefinition(
                    ChunksX,
                    ChunksY,
                    PreviewPayloadFixture.Transform(),
                    PlayableArea(),
                    null,
                    new SlopeThresholds(45d, 15d),
                    LatticeWidth,
                    LatticeHeight),
                palette,
                features,
                PreviewPayloadFixture.ManifestSha256Hex,
                PreviewPayloadFixture.Provenance(),
                descriptors);

            var payloadSha256Hex = writer.WriteMetadata(metadata);
            Assert.NotNull(payloadSha256Hex);
            Assert.True(writer.WriteReport(PreviewPayloadFixture.CleanReport(metadata, payloadSha256Hex!)));
            Assert.True(writer.TryCommit());
        }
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
}
