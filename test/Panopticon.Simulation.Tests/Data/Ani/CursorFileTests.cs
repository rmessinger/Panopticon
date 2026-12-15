using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Data.Ani;
using Panopticon.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Tests.Data.Ani;

/// <summary>
/// Synthetic in-memory ICO/CUR and RIFF ANI fixtures. No game or third-party assets are read.
/// </summary>
public class CursorFileTests
{
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    [Fact]
    public void ParsesThreeImageCurWithAllDirectoryEntries()
    {
        var bytes = BuildIconBlob(new[]
        {
            SquareEntry(16),
            SquareEntry(32),
            SquareEntry(64),
        });

        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);

        var content = IconChunkContent.Parse(reader, bytes.Length);

        Assert.Equal(3, content.NumImages);
        Assert.Equal(3, content.IconDirEntries.Length);
        Assert.Equal(3, content.Images.Length);
        Assert.Equal(new uint[] { 16, 32, 64 }, content.IconDirEntries.Select(e => e.Width).ToArray());
        Assert.Equal(new uint[] { 16, 32, 64 }, content.IconDirEntries.Select(e => e.Height).ToArray());
    }

    [Fact]
    public void ZeroDirectoryDimensionMapsTo256()
    {
        var entry = CreateEntry("large.cur", BuildIconBlob(new[]
        {
            new IconEntrySpec(0, 0, EncodePng(256, 256, Solid(256, 256, 10, 20, 30, 255))),
        }));

        IconChunkContent content;
        using (var stream = entry.Open())
        using (var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true))
        {
            content = IconChunkContent.Parse(reader, stream.Length);
        }

        Assert.Equal(256u, content.IconDirEntries[0].Width);
        Assert.Equal(256u, content.IconDirEntries[0].Height);

        var cursor = CursorFile.FromFileSystemEntry(entry);

        Assert.Equal(256u, cursor.Images[0].Width);
        Assert.Equal(256u, cursor.Images[0].Height);
        Assert.Equal(256 * 256 * 4, cursor.Images[0].PixelsBgra.Length);
    }

    [Theory]
    [InlineData(32, 32)]
    [InlineData(48, 48)]
    [InlineData(64, 64)]
    [InlineData(40, 48)]
    [InlineData(16, 32)]
    [InlineData(96, 64)]
    public void SelectsBestSizeFromMultiSizeCur(int targetPixelSize, uint expectedSize)
    {
        var entry = CreateEntry("multi.cur", BuildIconBlob(new[]
        {
            SquareEntry(32),
            SquareEntry(48),
            SquareEntry(64),
        }));

        var cursor = CursorFile.FromFileSystemEntry(entry, targetPixelSize);

        Assert.Single(cursor.Images);
        Assert.Equal(expectedSize, cursor.Images[0].Width);
        Assert.Equal(expectedSize, cursor.Images[0].Height);
    }

    [Fact]
    public void DefaultTargetSizeSelects32()
    {
        var entry = CreateEntry("multi.cur", BuildIconBlob(new[]
        {
            SquareEntry(32),
            SquareEntry(48),
            SquareEntry(64),
        }));

        var cursor = CursorFile.FromFileSystemEntry(entry);

        Assert.Equal(32u, cursor.Images[0].Width);
    }

    [Theory]
    [InlineData(32, 32)]
    [InlineData(40, 48)]
    [InlineData(16, 32)]
    [InlineData(96, 64)]
    public void SelectsBestSizeFromMultiSizeAni(int targetPixelSize, uint expectedSize)
    {
        var frame = BuildIconBlob(new[]
        {
            SquareEntry(32),
            SquareEntry(48),
            SquareEntry(64),
        });
        var entry = CreateEntry("multi.ani", BuildAni(new[] { frame, frame }));

        var cursor = CursorFile.FromFileSystemEntry(entry, targetPixelSize);

        Assert.Equal(2, cursor.Images.Length);
        Assert.All(cursor.Images, image => Assert.Equal(expectedSize, image.Width));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveTargetSizeThrows(int targetPixelSize)
    {
        var curEntry = CreateEntry("multi.cur", BuildIconBlob(new[] { SquareEntry(32) }));
        var aniEntry = CreateEntry("multi.ani", BuildAni(new[] { BuildIconBlob(new[] { SquareEntry(32) }) }));

        Assert.Throws<ArgumentOutOfRangeException>(() => CursorFile.FromFileSystemEntry(curEntry, targetPixelSize));
        Assert.Throws<ArgumentOutOfRangeException>(() => CursorFile.FromFileSystemEntry(aniEntry, targetPixelSize));
    }

    [Fact]
    public void PngSubImageDecodesToSameBgraBytesAsBmpInCur()
    {
        var rgba = PatternRgba8x8();

        var pngCursor = CursorFile.FromFileSystemEntry(CreateEntry("png.cur", BuildIconBlob(new[]
        {
            new IconEntrySpec(8, 8, EncodePng(8, 8, rgba)),
        })));

        var bmpCursor = CursorFile.FromFileSystemEntry(CreateEntry("bmp.cur", BuildIconBlob(new[]
        {
            new IconEntrySpec(8, 8, BuildBmpIconData(8, 8, rgba)),
        })));

        Assert.Equal(bmpCursor.Images[0].PixelsBgra, pngCursor.Images[0].PixelsBgra);

        // Explicit expectations guard against a shared R/B channel swap in both decoders.
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pngCursor.Images[0].PixelsBgra.AsSpan(0, 4).ToArray());
        Assert.Equal(new byte[] { 0, 255, 0, 128 }, pngCursor.Images[0].PixelsBgra.AsSpan(4, 4).ToArray());
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pngCursor.Images[0].PixelsBgra.AsSpan(8, 4).ToArray());
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, pngCursor.Images[0].PixelsBgra.AsSpan(12, 4).ToArray());
    }

    [Fact]
    public void PngSubImageDecodesToSameBgraBytesAsBmpInAni()
    {
        var rgba = PatternRgba8x8();

        var pngAni = CursorFile.FromFileSystemEntry(CreateEntry("png.ani", BuildAni(new[]
        {
            BuildIconBlob(new[] { new IconEntrySpec(8, 8, EncodePng(8, 8, rgba)) }),
        })));

        var bmpAni = CursorFile.FromFileSystemEntry(CreateEntry("bmp.ani", BuildAni(new[]
        {
            BuildIconBlob(new[] { new IconEntrySpec(8, 8, BuildBmpIconData(8, 8, rgba)) }),
        })));

        Assert.Equal(bmpAni.Images[0].PixelsBgra, pngAni.Images[0].PixelsBgra);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pngAni.Images[0].PixelsBgra.AsSpan(0, 4).ToArray());
    }

    [Fact]
    public void PaddedPngCanvasUsesDecodedDimensions()
    {
        var entry = CreateEntry("padded.cur", BuildIconBlob(new[]
        {
            new IconEntrySpec(16, 16, EncodePng(32, 32, Solid(32, 32, 1, 2, 3, 255))),
        }));

        var cursor = CursorFile.FromFileSystemEntry(entry);

        Assert.Equal(32u, cursor.Images[0].Width);
        Assert.Equal(32u, cursor.Images[0].Height);
        Assert.Equal(32 * 32 * 4, cursor.Images[0].PixelsBgra.Length);
    }

    [Fact]
    public void ThreeFrameAniWithoutSequenceUsesDefaultRate()
    {
        var frame = BuildIconBlob(new[] { SquareEntry(32) });
        var entry = CreateEntry("default.ani", BuildAni(new[] { frame, frame, frame }, defaultRate: 10));

        var cursor = CursorFile.FromFileSystemEntry(entry);

        Assert.Equal(3, cursor.Images.Length);
        Assert.Equal(new uint[] { 0, 1, 2 }, cursor.AnimationFrames.Select(f => f.FrameIndex).ToArray());
        Assert.All(cursor.AnimationFrames, f => Assert.Equal(10 / 60.0, f.Duration.TotalSeconds, 3));
    }

    [Fact]
    public void ThreeFrameAniWithoutSequenceUsesRateTable()
    {
        var frame = BuildIconBlob(new[] { SquareEntry(32) });
        var entry = CreateEntry("rates.ani", BuildAni(new[] { frame, frame, frame }, defaultRate: 10, rates: new uint[] { 4, 15, 6 }));

        var cursor = CursorFile.FromFileSystemEntry(entry);

        Assert.Equal(new uint[] { 0, 1, 2 }, cursor.AnimationFrames.Select(f => f.FrameIndex).ToArray());
        Assert.Equal(4 / 60.0, cursor.AnimationFrames[0].Duration.TotalSeconds, 3);
        Assert.Equal(15 / 60.0, cursor.AnimationFrames[1].Duration.TotalSeconds, 3);
        Assert.Equal(6 / 60.0, cursor.AnimationFrames[2].Duration.TotalSeconds, 3);
    }

    [Fact]
    public void SingleFrameStaticAniWithoutSequenceHasNoAnimationFrames()
    {
        var entry = CreateEntry("static.ani", BuildAni(new[] { BuildIconBlob(new[] { SquareEntry(32) }) }));

        var cursor = CursorFile.FromFileSystemEntry(entry);

        Assert.Single(cursor.Images);
        Assert.Empty(cursor.AnimationFrames);
    }

    [Fact]
    public void AniWithSequencePreservesIndicesAndRates()
    {
        var frame = BuildIconBlob(new[] { SquareEntry(32) });
        var entry = CreateEntry("seq.ani", BuildAni(
            new[] { frame, frame, frame },
            defaultRate: 10,
            rates: new uint[] { 5, 5, 10, 5 },
            sequence: new uint[] { 0, 2, 1, 0 }));

        var cursor = CursorFile.FromFileSystemEntry(entry);

        Assert.Equal(new uint[] { 0, 2, 1, 0 }, cursor.AnimationFrames.Select(f => f.FrameIndex).ToArray());
        Assert.Equal(5 / 60.0, cursor.AnimationFrames[0].Duration.TotalSeconds, 3);
        Assert.Equal(5 / 60.0, cursor.AnimationFrames[1].Duration.TotalSeconds, 3);
        Assert.Equal(10 / 60.0, cursor.AnimationFrames[2].Duration.TotalSeconds, 3);
        Assert.Equal(5 / 60.0, cursor.AnimationFrames[3].Duration.TotalSeconds, 3);
    }

    [Fact]
    public void ZeroImageCurThrowsInvalidData()
    {
        var entry = CreateEntry("empty.cur", BuildIconBlob(Array.Empty<IconEntrySpec>()));

        Assert.Throws<InvalidDataException>(() => CursorFile.FromFileSystemEntry(entry));
    }

    [Fact]
    public void CorruptPngPayloadThrows()
    {
        var garbage = PngSignature.Concat(Enumerable.Range(0, 16).Select(i => (byte)(0xA0 + i))).ToArray();
        var entry = CreateEntry("corrupt.cur", BuildIconBlob(new[] { new IconEntrySpec(32, 32, garbage) }));

        Assert.ThrowsAny<Exception>(() => CursorFile.FromFileSystemEntry(entry));
    }

    private sealed record IconEntrySpec(byte RawWidth, byte RawHeight, byte[] Data);

    private static IconEntrySpec SquareEntry(int size)
    {
        var raw = size == 256 ? (byte)0 : (byte)size;
        return new IconEntrySpec(raw, raw, EncodePng(size, size, Solid(size, size, 200, 100, 50, 255)));
    }

    private static FileSystemEntry CreateEntry(string filePath, byte[] bytes)
    {
        return new FileSystemEntry(null!, filePath, (uint)bytes.Length, () => new MemoryStream(bytes, writable: false));
    }

    private static byte[] BuildIconBlob(IReadOnlyList<IconEntrySpec> entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)2);
            writer.Write((ushort)entries.Count);

            var dataOffset = 6 + (16 * entries.Count);
            foreach (var entry in entries)
            {
                writer.Write(entry.RawWidth);
                writer.Write(entry.RawHeight);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)0);
                writer.Write((ushort)0);
                writer.Write((uint)entry.Data.Length);
                writer.Write((uint)dataOffset);
                dataOffset += entry.Data.Length;
            }

            foreach (var entry in entries)
            {
                writer.Write(entry.Data);
            }
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Builds a 32-bit BI_RGB DIB icon entry (XOR mask plus an all-opaque AND mask). Width must be a multiple of 8.
    /// </summary>
    private static byte[] BuildBmpIconData(int width, int height, byte[] rgbaTopDown)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(40u);
            writer.Write(width);
            writer.Write(height * 2);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);

            // DIB rows are stored bottom-to-top, with B, G, R, A byte order.
            for (var y = height - 1; y >= 0; y--)
            {
                for (var x = 0; x < width; x++)
                {
                    var i = ((y * width) + x) * 4;
                    writer.Write(rgbaTopDown[i + 2]);
                    writer.Write(rgbaTopDown[i + 1]);
                    writer.Write(rgbaTopDown[i + 0]);
                    writer.Write(rgbaTopDown[i + 3]);
                }
            }

            writer.Write(new byte[((width + 31) / 32) * 4 * height]);
        }

        return stream.ToArray();
    }

    private static byte[] EncodePng(int width, int height, byte[] rgba)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static byte[] Solid(int width, int height, byte red, byte green, byte blue, byte alpha)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i + 0] = red;
            rgba[i + 1] = green;
            rgba[i + 2] = blue;
            rgba[i + 3] = alpha;
        }

        return rgba;
    }

    /// <summary>
    /// 8x8 pattern cycling red, semi-transparent green, blue, and fully transparent pixels.
    /// </summary>
    private static byte[] PatternRgba8x8()
    {
        byte[][] palette =
        {
            new byte[] { 255, 0, 0, 255 },
            new byte[] { 0, 255, 0, 128 },
            new byte[] { 0, 0, 255, 255 },
            new byte[] { 0, 0, 0, 0 },
        };

        var rgba = new byte[8 * 8 * 4];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                Array.Copy(palette[(x + y) % 4], 0, rgba, ((y * 8) + x) * 4, 4);
            }
        }

        return rgba;
    }

    private static byte[] BuildAni(IReadOnlyList<byte[]> frameBlobs, uint defaultRate = 10, uint[]? rates = null, uint[]? sequence = null)
    {
        var parts = new List<byte[]>
        {
            Encoding.ASCII.GetBytes("ACON"),
            Chunk("anih", AnihPayload(frameBlobs.Count, defaultRate, sequence != null)),
            Chunk("LIST", Concat(Encoding.ASCII.GetBytes("fram"), frameBlobs.SelectMany(b => Chunk("icon", b)).ToArray())),
        };

        if (rates != null)
        {
            parts.Add(Chunk("rate", UInt32Payload(rates)));
        }

        if (sequence != null)
        {
            parts.Add(Chunk("seq ", UInt32Payload(sequence)));
        }

        return Chunk("RIFF", Concat(parts.ToArray()));
    }

    private static byte[] AnihPayload(int numFrames, uint defaultRate, bool hasSequence)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(36u);
            writer.Write((uint)numFrames);
            writer.Write((uint)numFrames);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(1u);
            writer.Write(defaultRate);
            writer.Write(hasSequence ? 3u : 1u);
        }

        return stream.ToArray();
    }

    private static byte[] UInt32Payload(IEnumerable<uint> values)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            foreach (var value in values)
            {
                writer.Write(value);
            }
        }

        return stream.ToArray();
    }

    private static byte[] Chunk(string fourCc, byte[] payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes(fourCc));
            writer.Write((uint)payload.Length);
            writer.Write(payload);
            if (payload.Length % 2 != 0)
            {
                writer.Write((byte)0);
            }
        }

        return stream.ToArray();
    }

    private static byte[] Concat(params byte[][] parts)
    {
        return parts.SelectMany(p => p).ToArray();
    }
}
