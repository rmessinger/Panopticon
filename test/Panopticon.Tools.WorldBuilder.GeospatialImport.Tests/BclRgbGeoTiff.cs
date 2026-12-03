using System;
using System.Buffers.Binary;
using System.IO;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Minimal classic little-endian RGB GeoTIFF writer for uint8 three-band north-up rasters,
/// written with BCL only (no LibTiff or imaging dependency). It is the imagery counterpart of
/// <see cref="BclFloat32GeoTiff"/>, so the WorldBuilder import test project carries no
/// cross-test-project reference. The emitted structure stays inside what
/// <c>TiffDirectoryPreflight</c> and <c>GeoTiffRasterReader</c> accept: one uncompressed strip,
/// contiguous three bands, PhotometricInterpretation RGB, TOPLEFT orientation (default),
/// ModelPixelScale plus ModelTiepoint georeferencing, and a GeoKey directory with no vertical
/// keys. Tag ScaleY is positive, per GeoTIFF 1.1 (OGC 19-008r4) section 7.3.2: model Y decreases
/// as row increases, so row 0 is the northern edge.
/// </summary>
public static class BclRgbGeoTiff
{
    private const ushort TiffVersion = 42;

    private const ushort TypeShort = 3;

    private const ushort TypeLong = 4;

    private const ushort TypeDouble = 12;

    private const ushort TagImageWidth = 256;

    private const ushort TagImageLength = 257;

    private const ushort TagBitsPerSample = 258;

    private const ushort TagCompression = 259;

    private const ushort TagPhotometric = 262;

    private const ushort TagStripOffsets = 273;

    private const ushort TagSamplesPerPixel = 277;

    private const ushort TagRowsPerStrip = 278;

    private const ushort TagStripByteCounts = 279;

    private const ushort TagPlanarConfig = 284;

    private const ushort TagSampleFormat = 339;

    private const ushort TagModelPixelScale = 33550;

    private const ushort TagModelTiepoint = 33922;

    private const ushort TagGeoKeyDirectory = 34735;

    private const ushort KeyModelType = 1024;

    private const ushort KeyRasterType = 1025;

    private const ushort KeyProjectedCSType = 3072;

    /// <summary>
    /// Writes <paramref name="rgb"/> (row-major chunky triples, row 0 northernmost) as a
    /// single-strip uncompressed uint8 RGB GeoTIFF. The tiepoint anchors raster (0, 0) at the
    /// north-west corner (<paramref name="originEastingWestCorner"/>,
    /// <paramref name="originNorthingNorthCorner"/>).
    /// </summary>
    public static void Write(
        string path,
        int width,
        int height,
        byte[] rgb,
        double originEastingWestCorner,
        double originNorthingNorthCorner,
        double pixelSizeMeters,
        int projectedEpsg)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelSizeMeters, double.Epsilon);

        if (rgb.Length != width * height * 3)
        {
            throw new ArgumentException(
                $"RGB length {rgb.Length} must equal width x height x 3 = {width * height * 3}.");
        }

        var geoKeys = BuildGeoKeyDirectory(projectedEpsg);
        const int entryCount = 14;

        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("The writer serializes little-endian TIFF fields explicitly.");
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream);

        // Header: little-endian byte order, classic version, IFD directly after.
        writer.Write((byte)0x49);
        writer.Write((byte)0x49);
        writer.Write(TiffVersion);
        writer.Write((uint)8);

        var ifdEnd = 8 + 2 + (entryCount * 12) + 4;
        var bitsPerSampleOffset = ifdEnd;
        var pixelScaleOffset = bitsPerSampleOffset + (sizeof(ushort) * 3);
        var tiepointOffset = pixelScaleOffset + (sizeof(double) * 3);
        var geoKeyOffset = tiepointOffset + (sizeof(double) * 6);
        var pixelDataOffset = geoKeyOffset + (geoKeys.Length * sizeof(ushort));
        var stripByteCount = (uint)(width * height * 3);

        writer.Write((ushort)entryCount);

        // Directory entries in ascending tag order; values of at most four bytes are inline.
        // BitsPerSample is a three-SHORT array, so it lives out of line like the doubles.
        WriteEntry(writer, TagImageWidth, TypeLong, 1, (uint)width);
        WriteEntry(writer, TagImageLength, TypeLong, 1, (uint)height);
        WriteEntry(writer, TagBitsPerSample, TypeShort, 3, (uint)bitsPerSampleOffset);
        WriteEntry(writer, TagCompression, TypeShort, 1, 1);
        WriteEntry(writer, TagPhotometric, TypeShort, 1, 2);
        WriteEntry(writer, TagStripOffsets, TypeLong, 1, (uint)pixelDataOffset);
        WriteEntry(writer, TagSamplesPerPixel, TypeShort, 1, 3);
        WriteEntry(writer, TagRowsPerStrip, TypeLong, 1, (uint)height);
        WriteEntry(writer, TagStripByteCounts, TypeLong, 1, stripByteCount);
        WriteEntry(writer, TagPlanarConfig, TypeShort, 1, 1);
        WriteEntry(writer, TagSampleFormat, TypeShort, 1, 1);
        WriteEntry(writer, TagModelPixelScale, TypeDouble, 3, (uint)pixelScaleOffset);
        WriteEntry(writer, TagModelTiepoint, TypeDouble, 6, (uint)tiepointOffset);
        WriteEntry(writer, TagGeoKeyDirectory, TypeShort, (uint)geoKeys.Length, (uint)geoKeyOffset);
        writer.Write((uint)0);

        foreach (var bits in new ushort[] { 8, 8, 8 })
        {
            writer.Write(bits);
        }

        foreach (var value in new[] { pixelSizeMeters, pixelSizeMeters, 0d })
        {
            writer.Write(value);
        }

        foreach (var value in new[] { 0d, 0d, 0d, originEastingWestCorner, originNorthingNorthCorner, 0d })
        {
            writer.Write(value);
        }

        foreach (var value in geoKeys)
        {
            writer.Write(value);
        }

        // Chunky pixel rows in one contiguous run; rgb already orders row 0 northernmost.
        writer.Write(rgb);
    }

    private static ushort[] BuildGeoKeyDirectory(int projectedEpsg)
    {
        // Header: version 1, revision 1, no minor revision, no vertical keys.
        var keys = new System.Collections.Generic.List<ushort> { 1, 1, 0, 0 };

        void AddKey(ushort keyId, ushort value)
        {
            keys.Add(keyId);
            keys.Add(0);
            keys.Add(1);
            keys.Add(value);
        }

        AddKey(KeyModelType, 1);
        AddKey(KeyRasterType, 1);
        AddKey(KeyProjectedCSType, checked((ushort)projectedEpsg));

        keys[3] = checked((ushort)((keys.Count - 4) / 4));

        return [.. keys];
    }

    private static void WriteEntry(BinaryWriter writer, ushort tag, ushort type, uint count, uint valueOrOffset)
    {
        writer.Write(tag);
        writer.Write(type);
        writer.Write(count);
        writer.Write(valueOrOffset);
    }
}
