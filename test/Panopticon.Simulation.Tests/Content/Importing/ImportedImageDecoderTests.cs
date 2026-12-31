using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Loaders;
using Panopticon.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Tests.Content.Importing;

public sealed class ImportedImageDecoderTests
{
    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    public void ExternalAndEmbedded_DecodeToSameRgba8(string format)
    {
        var encoded = EncodeTestImage(format, out var width, out var height);

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile($"models/textures/base.{format}", encoded);

        var external = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateVirtualPath($"models/textures/base.{format}"),
            fileSystem);
        var embedded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateEmbeddedBytes(encoded, format == "png" ? "image/png" : "image/jpeg", "helmet.glb#image-2"),
            fileSystem);

        Assert.Equal(width, external.Width);
        Assert.Equal(height, external.Height);
        Assert.Equal(external.RgbaPixels.ToArray(), embedded.RgbaPixels.ToArray());
        Assert.Equal("models/textures/base." + format, external.DiagnosticName);
        Assert.Equal("helmet.glb#image-2", embedded.DiagnosticName);

        if (format == "png")
        {
            // JPEG is lossy, so exact pixel values are only asserted for the PNG round trip.
            var pixels = external.RgbaPixels.ToArray();
            Assert.Equal(255, pixels[0]);
            Assert.Equal(0, pixels[1]);
            Assert.Equal(0, pixels[2]);
            Assert.Equal(255, pixels[3]);
            Assert.Equal(255, pixels[(width * 4) + 2]);
        }
    }

    [Fact]
    public void ExternalSource_OpensOnlyTheExactPath()
    {
        var encoded = EncodeTestImage("png", out _, out _);
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("textures/base.png", encoded);

        var decoded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateVirtualPath("textures/base.png"),
            fileSystem);
        Assert.Equal(2, decoded.Width);

        // No extension probing: the exact path only, no SAGE texture-path fallback.
        Assert.Throws<FileNotFoundException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateVirtualPath("textures/base"),
                fileSystem));
    }

    [Fact]
    public void MissingExternalSource_FailsWithContext()
    {
        var fileSystem = new MemoryFileSystem();

        var exception = Assert.Throws<FileNotFoundException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateVirtualPath("textures/absent.png"),
                fileSystem));
        Assert.Contains("textures/absent.png", exception.Message);
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    public void EmbeddedMimeMismatch_FailsWithContext(string declaredMime)
    {
        var encoded = EncodeTestImage(declaredMime == "image/png" ? "jpg" : "png", out _, out _);

        var exception = Assert.Throws<InvalidDataException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateEmbeddedBytes(encoded, declaredMime, "helmet.glb#image-0"),
                new MemoryFileSystem()));
        Assert.Contains("MIME", exception.Message);
    }

    [Fact]
    public void TruncatedPng_FailsWithContext()
    {
        var encoded = EncodeTestImage("png", out _, out _);
        var truncated = new byte[encoded.Length / 2];
        Array.Copy(encoded, truncated, truncated.Length);

        Assert.Throws<InvalidDataException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateEmbeddedBytes(truncated, "image/png", "truncated.png"),
                new MemoryFileSystem()));
    }

    [Fact]
    public void EmptyContent_Fails()
    {
        Assert.Throws<InvalidDataException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateEmbeddedBytes(new byte[] { 0x89 }, "image/png", "almost-empty.png"),
                new MemoryFileSystem()));
    }

    [Fact]
    public void DdsSources_DecodeBaseMipToRgba8()
    {
        AssertDdsBaseMip(Encoding.ASCII.GetBytes("DXT1"), null, 40);
        AssertDdsBaseMip(Encoding.ASCII.GetBytes("DXT5"), null, 80);
        AssertDdsBaseMip(Encoding.ASCII.GetBytes("DX10"), 98, 80);
    }

    [Fact]
    public void ImportedDdsUnsupportedDxgiIncludesValueAndContext()
    {
        var bytes = CreateDds(Encoding.ASCII.GetBytes("DX10"), 74, 80);
        var exception = Assert.Throws<InvalidDataException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateEmbeddedBytes(bytes, "image/vnd-ms.dds", "crate.dds"),
                new MemoryFileSystem()));
        Assert.Contains("74", exception.Message);
        Assert.Contains("could not be decoded", exception.Message);
    }

    [Fact]
    public void UncompressedBgraDds_DecodesToRgba()
    {
        // Memory order is B, G, R, A per texel; the decoder must place red and blue in the RGBA order.
        byte[] payload =
        [
            30, 20, 10, 40,
            70, 60, 50, 80,
            110, 100, 90, 120,
            150, 140, 130, 160,
        ];
        var bytes = CreateRgb32Dds(
            flags: 0x41,
            rMask: 0x00FF0000u,
            gMask: 0x0000FF00u,
            bMask: 0x000000FFu,
            aMask: 0xFF000000u,
            payload: payload,
            width: 2,
            height: 2);

        var decoded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateEmbeddedBytes(bytes, "image/vnd-ms.dds", "bgra.dds"),
            new MemoryFileSystem());

        Assert.Equal(2, decoded.Width);
        Assert.Equal(2, decoded.Height);
        Assert.Equal(
            new byte[]
            {
                10, 20, 30, 40,
                50, 60, 70, 80,
                90, 100, 110, 120,
                130, 140, 150, 160,
            },
            decoded.RgbaPixels.ToArray());
    }

    [Fact]
    public void UncompressedRgbaDds_DecodesUnchanged()
    {
        byte[] payload =
        [
            10, 20, 30, 40,
            50, 60, 70, 80,
            90, 100, 110, 120,
            130, 140, 150, 160,
        ];
        var bytes = CreateRgb32Dds(
            flags: 0x41,
            rMask: 0x000000FFu,
            gMask: 0x0000FF00u,
            bMask: 0x00FF0000u,
            aMask: 0xFF000000u,
            payload: payload,
            width: 2,
            height: 2);

        var decoded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateEmbeddedBytes(bytes, "image/vnd-ms.dds", "rgba.dds"),
            new MemoryFileSystem());

        Assert.Equal(payload, decoded.RgbaPixels.ToArray());
    }

    [Fact]
    public void UncompressedDdsWithoutAlphaPixels_DecodesWithOpaqueAlpha()
    {
        // Flags 0x40 alone (no AlphaPixels) mean the stored alpha byte is ignored and decodes as 255.
        byte[] payload =
        [
            30, 20, 10, 7,
            70, 60, 50, 9,
            110, 100, 90, 0,
            150, 140, 130, 128,
        ];
        var bytes = CreateRgb32Dds(
            flags: 0x40,
            rMask: 0x00FF0000u,
            gMask: 0x0000FF00u,
            bMask: 0x000000FFu,
            aMask: 0u,
            payload: payload,
            width: 2,
            height: 2);

        var decoded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateEmbeddedBytes(bytes, "image/vnd-ms.dds", "rgb.dds"),
            new MemoryFileSystem());

        var pixels = decoded.RgbaPixels.ToArray();
        Assert.Equal(10, pixels[0]);
        Assert.Equal(20, pixels[1]);
        Assert.Equal(30, pixels[2]);
        for (var i = 3; i < pixels.Length; i += 4)
        {
            Assert.Equal(255, pixels[i]);
        }
    }

    [Fact]
    public void UncompressedDdsWithUnsupportedChannelMask_FailsWithContext()
    {
        var payload = new byte[2 * 2 * 4];
        var bytes = CreateRgb32Dds(
            flags: 0x41,
            rMask: 0x0000FF00u,
            gMask: 0x00FF0000u,
            bMask: 0x000000FFu,
            aMask: 0xFF000000u,
            payload: payload,
            width: 2,
            height: 2);

        var exception = Assert.Throws<InvalidDataException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateEmbeddedBytes(bytes, "image/vnd-ms.dds", "odd.dds"),
                new MemoryFileSystem()));
        Assert.Contains("odd.dds", exception.Message);
        Assert.Contains("could not be decoded", exception.Message);
    }

    private static byte[] CreateRgb32Dds(
        uint flags,
        uint rMask,
        uint gMask,
        uint bMask,
        uint aMask,
        byte[] payload,
        int width,
        int height)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write(Encoding.ASCII.GetBytes("DDS "));
        writer.Write(124u);
        writer.Write(0x1007u);
        writer.Write((uint)height);
        writer.Write((uint)width);
        writer.Write((uint)(width * 4));
        writer.Write(0u);
        writer.Write(1u);
        for (var i = 0; i < 11; i++) writer.Write(0u);
        writer.Write(32u);
        writer.Write(flags);
        writer.Write(0u);
        writer.Write(32u);
        writer.Write(rMask);
        writer.Write(gMask);
        writer.Write(bMask);
        writer.Write(aMask);
        writer.Write(0x401000u);
        writer.Write(0u);
        for (var i = 0; i < 3; i++) writer.Write(0u);
        writer.Write(payload);
        return stream.ToArray();
    }

    private static void AssertDdsBaseMip(byte[] fourCcBytes, uint? dxgiFormat, int payloadLength)
    {
        var bytes = CreateDds(fourCcBytes, dxgiFormat, payloadLength);
        Assert.Equal("DDS ", Encoding.ASCII.GetString(bytes, 0, 4));
        var decoded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateEmbeddedBytes(bytes, "image/vnd-ms.dds", "crate.dds"),
            new MemoryFileSystem());
        Assert.Equal(8, decoded.Width);
        Assert.Equal(8, decoded.Height);
        Assert.Equal(8 * 8 * 4, decoded.RgbaPixels.Length);
    }

    private static byte[] CreateDds(byte[] fourCcBytes, uint? dxgiFormat, int payloadLength)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write(Encoding.ASCII.GetBytes("DDS "));
        writer.Write(124u);
        writer.Write(0xa1007u);
        writer.Write(8u);
        writer.Write(8u);
        writer.Write((uint)payloadLength);
        writer.Write(0u);
        writer.Write(2u);
        for (var i = 0; i < 11; i++) writer.Write(0u);
        writer.Write(32u);
        writer.Write(4u);
        writer.Write(BitConverter.ToUInt32(fourCcBytes));
        writer.Write(0u);
        for (var i = 0; i < 4; i++) writer.Write(0u);
        writer.Write(0x401008u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        writer.Write(0u);
        if (dxgiFormat.HasValue)
        {
            writer.Write(dxgiFormat.Value);
            writer.Write(3u);
            writer.Write(0u);
            writer.Write(1u);
            writer.Write(0u);
        }

        writer.Write(new byte[payloadLength]);
        return stream.ToArray();
    }

    [Fact]
    public void UnrecognizedExternalContent_Fails()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("textures/mystery.bin", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

        Assert.Throws<InvalidDataException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateVirtualPath("textures/mystery.bin"),
                fileSystem));
    }

    [Fact]
    public void ExternalSource_NonSeekableStream_Decodes()
    {
        // WAR-BUILDER archive entries open as forward-only streams; the decoder must buffer them.
        var encoded = EncodeTestImage("png", out var width, out var height);
        var fileSystem = new NonSeekableEntryFileSystem("textures/base.png", encoded);

        var decoded = ImportedImageDecoder.Decode(
            ImportedImageSource.CreateVirtualPath("textures/base.png"),
            fileSystem);

        Assert.Equal(width, decoded.Width);
        Assert.Equal(height, decoded.Height);
        Assert.Equal(255, decoded.RgbaPixels.ToArray()[0]);
        Assert.Equal(0, decoded.RgbaPixels.ToArray()[1]);
    }

    [Theory]
    [InlineData("external")]
    [InlineData("embedded")]
    public void TgaSources_ProduceRgba8Contract(string form)
    {
        var tga = CreateUncompressedRgbTga(width: 2, height: 1, pixels: [(255, 0, 0), (0, 255, 0)]);

        ImportedImageSource source;
        var fileSystem = new MemoryFileSystem();
        if (form == "external")
        {
            fileSystem.AddFile("textures/plate.tga", tga);
            source = ImportedImageSource.CreateVirtualPath("textures/plate.tga");
        }
        else
        {
            source = ImportedImageSource.CreateEmbeddedBytes(tga, "image/x-tga", "helmet.glb#tga-1");
        }

        var decoded = ImportedImageDecoder.Decode(source, fileSystem);

        Assert.Equal(2, decoded.Width);
        Assert.Equal(1, decoded.Height);
        var pixels = decoded.RgbaPixels.ToArray();
        Assert.Equal(255, pixels[0]);
        Assert.Equal(0, pixels[1]);
        Assert.Equal(0, pixels[2]);
        Assert.Equal(255, pixels[3]);
        Assert.Equal(0, pixels[4]);
        Assert.Equal(255, pixels[5]);
        Assert.Equal(0, pixels[6]);
        Assert.Equal(255, pixels[7]);
    }

    [Fact]
    public void TgaSources_RejectMalformedContent()
    {
        // Valid TGA-shaped header claiming 8x8 but no pixel payload follows.
        var malformed = new byte[18];
        malformed[2] = 2;
        malformed[12] = 8;
        malformed[13] = 0;
        malformed[14] = 8;
        malformed[15] = 0;
        malformed[16] = 0x18;

        Assert.Throws<InvalidDataException>(() =>
            ImportedImageDecoder.Decode(
                ImportedImageSource.CreateEmbeddedBytes(malformed, "image/x-tga", "broken.tga"),
                new MemoryFileSystem()));
    }

    private static byte[] EncodeTestImage(string format, out int width, out int height)
    {
        width = 2;
        height = 2;
        using var image = new Image<Rgba32>(width, height);
        image[0, 0] = new Rgba32(255, 0, 0, 255);
        image[1, 0] = new Rgba32(0, 255, 0, 255);
        image[0, 1] = new Rgba32(0, 0, 255, 255);
        image[1, 1] = new Rgba32(255, 255, 0, 255);

        using var stream = new MemoryStream();
        image.Save(stream, format == "png"
            ? new SixLabors.ImageSharp.Formats.Png.PngEncoder()
            : new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder());
        return stream.ToArray();
    }

    private static byte[] CreateUncompressedRgbTga(
        int width,
        int height,
        params (byte R, byte G, byte B)[] pixels)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)2);
        writer.Write((short)0);
        writer.Write((short)0);
        writer.Write((byte)0);
        writer.Write((short)0);
        writer.Write((short)0);
        writer.Write((short)width);
        writer.Write((short)height);
        writer.Write((byte)24);
        writer.Write((byte)0);

        // TGA stores bottom-up; write rows in reverse.
        for (var y = height - 1; y >= 0; y--)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = pixels[y * width + x];
                writer.Write(pixel.B);
                writer.Write(pixel.G);
                writer.Write(pixel.R);
            }
        }

        return stream.ToArray();
    }

    private sealed class NonSeekableStream : Stream
    {
        private readonly MemoryStream _inner;

        public NonSeekableStream(byte[] bytes) => _inner = new MemoryStream(bytes);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NonSeekableEntryFileSystem : FileSystem
    {
        private readonly string _path;
        private readonly byte[] _bytes;

        public NonSeekableEntryFileSystem(string path, byte[] bytes)
        {
            _path = path;
            _bytes = bytes;
        }

        public override FileSystemEntry? GetFile(string filePath)
        {
            return filePath == _path
                ? new FileSystemEntry(this, _path, (uint)_bytes.Length, () => new NonSeekableStream(_bytes))
                : null;
        }

        public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
            string directoryPath,
            string searchPattern = "*",
            SearchOption searchOption = SearchOption.TopDirectoryOnly)
        {
            return [];
        }
    }
}
