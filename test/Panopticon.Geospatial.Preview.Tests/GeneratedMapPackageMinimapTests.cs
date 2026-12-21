#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data.Tga;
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
/// Every successful package conversion writes a sibling minimap TGA at
/// <c>&lt;targetPackageRoot&gt;.tga</c>, sized from the final interchange lattice. The runtime
/// minimap lookup (RadarDrawUtil) probes that path after the package name. Imagery packages
/// carry the payload imagery; packages without imagery carry a deterministic height/material
/// fallback.
/// </summary>
public sealed class GeneratedMapPackageMinimapTests
{
    private const string MapName = "minimap-map";

    private const int FullChunksX = 2;

    private const int FullChunksY = 2;

    private const int FullLatticeSide = (FullChunksX * ChunkLayout.IntervalsPerChunk) + 1;

    private const int PartialChunksX = 2;

    private const int PartialChunksY = 1;

    private const int PartialLatticeWidth = 130;

    private const int PartialLatticeHeight = 129;

    [Fact]
    public void ImageryPackage_WritesSiblingMinimapAtFinalLatticeSizeWithNorthRowFirst()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(
            scratch.Root,
            FullChunksX,
            FullChunksY,
            PreviewPayloadFixture.DefaultFeatures(),
            imageryPixelsPerSample: 1);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var minimap = ReadMinimap(target);
        Assert.Equal(FullLatticeSide, minimap.Header.Width);
        Assert.Equal(FullLatticeSide, minimap.Header.Height);
        Assert.Equal(24, minimap.Header.ImagePixelSize);

        var rgba = TgaFile.ConvertPixelsToRgba8(minimap);
        var width = minimap.Header.Width;
        var height = minimap.Header.Height;

        // Top row is north (highest lattice y). Lattice (0, 256) is chunk (0, 1) local (0, 128),
        // which maps to imagery row 0 (north) column 0.
        AssertPixel(rgba, width, 0, 0, PreviewPayloadFixture.ImageryPixel(0, 1, 0, 0));

        // Lattice (0, 0) is chunk (0, 0) local (0, 0): south row, clamped to imagery row 127.
        AssertPixel(rgba, width, 0, height - 1, PreviewPayloadFixture.ImageryPixel(0, 0, 0, 127));

        // Lattice (256, 256) is chunk (1, 1) local (128, 128): column clamped to 127, north row.
        AssertPixel(rgba, width, width - 1, 0, PreviewPayloadFixture.ImageryPixel(1, 1, 127, 0));

        // Lattice (256, 0) is chunk (1, 0) local (128, 0): column clamped to 127, south row.
        AssertPixel(rgba, width, width - 1, height - 1, PreviewPayloadFixture.ImageryPixel(1, 0, 127, 127));
    }

    [Fact]
    public void PartialEdgeGrid_WritesMinimapAtActualExtentWithoutChunkPadding()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        StagePartialPayload(scratch.Root, imageryPixelsPerSample: 1);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var minimap = ReadMinimap(target);
        Assert.Equal(PartialLatticeWidth, minimap.Header.Width);
        Assert.Equal(PartialLatticeHeight, minimap.Header.Height);

        var rgba = TgaFile.ConvertPixelsToRgba8(minimap);
        var width = minimap.Header.Width;
        var height = minimap.Header.Height;

        // Lattice (129, 0) is the partial east chunk (1, 0) local (1, 0): column 1, south row
        // clamped to imagery row 127.
        AssertPixel(rgba, width, width - 1, height - 1, PreviewPayloadFixture.ImageryPixel(1, 0, 1, 127));

        // Lattice (129, 128) is chunk (1, 0) local (1, 128): column 1, north row.
        AssertPixel(rgba, width, width - 1, 0, PreviewPayloadFixture.ImageryPixel(1, 0, 1, 0));
    }

    [Fact]
    public void FullGridWithoutImagery_WritesNonblankFallbackMinimap()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, FullChunksX, FullChunksY);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var minimap = ReadMinimap(target);
        Assert.Equal(FullLatticeSide, minimap.Header.Width);
        Assert.Equal(FullLatticeSide, minimap.Header.Height);

        var rgba = TgaFile.ConvertPixelsToRgba8(minimap);
        var distinct = Enumerable.Range(0, rgba.Length / 4)
            .Select(index => (rgba[index * 4], rgba[(index * 4) + 1], rgba[(index * 4) + 2]))
            .Distinct()
            .Count();

        Assert.True(rgba.Any(value => value != 0), "The fallback minimap must not be blank.");
        Assert.True(distinct > 1, "The fallback minimap must vary with the terrain data.");
    }

    [Fact]
    public void PartialEdgeGridWithoutImagery_WritesFallbackAtActualExtent()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        StagePartialPayload(scratch.Root, imageryPixelsPerSample: null);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));

        var minimap = ReadMinimap(target);
        Assert.Equal(PartialLatticeWidth, minimap.Header.Width);
        Assert.Equal(PartialLatticeHeight, minimap.Header.Height);
        Assert.True(TgaFile.ConvertPixelsToRgba8(minimap).Any(value => value != 0), "The fallback minimap must not be blank.");
    }

    [Fact]
    public void Conversion_WritesByteIdenticalMinimapOnRepeatRuns()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(
            scratch.Root,
            FullChunksX,
            FullChunksY,
            PreviewPayloadFixture.DefaultFeatures(),
            imageryPixelsPerSample: 1);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var first = Path.Combine(scratch.Root, "first");
        var second = Path.Combine(scratch.Root, "second");

        var firstResult = GeneratedMapPackageConverter.Convert(reader, MapName, first, PreviewPayloadFixture.DefaultTextureMap());
        var secondResult = GeneratedMapPackageConverter.Convert(reader, MapName, second, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(firstResult.Success, string.Join("; ", firstResult.Diagnostics));
        Assert.True(secondResult.Success, string.Join("; ", secondResult.Diagnostics));
        Assert.Equal(File.ReadAllBytes(first + ".tga"), File.ReadAllBytes(second + ".tga"));
    }

    private static TgaFile ReadMinimap(string targetPackageRoot)
    {
        var path = targetPackageRoot + ".tga";
        Assert.True(File.Exists(path), $"Expected the sibling minimap at '{path}'.");

        using var stream = File.OpenRead(path);
        return TgaFile.FromStream(stream);
    }

    private static void AssertPixel(byte[] rgba, int width, int x, int y, byte[] expectedImageryPixel)
    {
        var offset = ((y * width) + x) * 4;

        Assert.Equal(expectedImageryPixel[0], rgba[offset]);
        Assert.Equal(expectedImageryPixel[1], rgba[offset + 1]);
        Assert.Equal(expectedImageryPixel[2], rgba[offset + 2]);
    }

    /// <summary>
    /// Stages the partial 130 x 129 lattice over a 2 x 1 chunk grid. Imagery is optional; when
    /// present each chunk carries the fixture imagery at the requested samples per interval.
    /// </summary>
    private static void StagePartialPayload(string outputDirectory, int? imageryPixelsPerSample)
    {
        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(outputDirectory, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);

        using (writer)
        {
            var palette = new MaterialPalette(PreviewPayloadFixture.PaletteNames);
            var pixelsPerAxis = imageryPixelsPerSample is { } samples ? ChunkLayout.IntervalsPerChunk * samples : 0;
            var descriptors = new List<PayloadChunkDescriptor>();

            for (var chunkY = 0; chunkY < PartialChunksY; chunkY++)
            {
                for (var chunkX = 0; chunkX < PartialChunksX; chunkX++)
                {
                    var terrain = writer.WriteTerrain(new TerrainChunk(chunkX, chunkY, PreviewPayloadFixture.TerrainFromLattice(chunkX, chunkY)));
                    var materials = writer.WriteMaterial(new MaterialChunk(chunkX, chunkY, palette, PreviewPayloadFixture.MaterialFromLattice(chunkX, chunkY)));
                    var masks = writer.WriteMask(new TerrainMaskChunk(chunkX, chunkY, PreviewPayloadFixture.MaskFromLattice(chunkX, chunkY)));
                    var imagery = imageryPixelsPerSample is null
                        ? null
                        : writer.WriteImagery(new ImageryChunk(chunkX, chunkY, pixelsPerAxis, PreviewPayloadFixture.ImageryPng(chunkX, chunkY, pixelsPerAxis)));

                    Assert.NotNull(terrain);
                    Assert.NotNull(materials);
                    Assert.NotNull(masks);

                    descriptors.Add(new PayloadChunkDescriptor(chunkX, chunkY, terrain!, materials!, masks!, imagery));
                }
            }

            var metadata = new GeneratedMapPayloadMetadata(
                new PayloadGridDefinition(
                    PartialChunksX,
                    PartialChunksY,
                    PreviewPayloadFixture.Transform(),
                    PartialPlayableArea(),
                    imageryPixelsPerSample,
                    new SlopeThresholds(45d, 15d),
                    PartialLatticeWidth,
                    PartialLatticeHeight),
                palette,
                new List<GeneratedFeature>(),
                PreviewPayloadFixture.ManifestSha256Hex,
                PreviewPayloadFixture.Provenance(),
                descriptors);

            var payloadSha256Hex = writer.WriteMetadata(metadata);
            Assert.NotNull(payloadSha256Hex);
            Assert.True(writer.WriteReport(PreviewPayloadFixture.CleanReport(metadata, payloadSha256Hex!)));
            Assert.True(writer.TryCommit());
        }
    }

    private static GeoPolygon PartialPlayableArea()
    {
        var width = (PartialLatticeWidth - 1) * (double)ChunkLayout.SampleSpacingGameUnits;
        var height = (PartialLatticeHeight - 1) * (double)ChunkLayout.SampleSpacingGameUnits;
        var positions = new List<GeoPosition>
        {
            new(new Vector2d(500000d, 6000000d)),
            new(new Vector2d(500000d + width, 6000000d)),
            new(new Vector2d(500000d + width, 6000000d + height)),
            new(new Vector2d(500000d, 6000000d + height)),
            new(new Vector2d(500000d, 6000000d)),
        };

        return new GeoPolygon(new GeoRing(positions));
    }
}
