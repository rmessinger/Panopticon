using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>WARSCAPE atlas index reader: version 1 records of 1048 bytes, checked exactly.</summary>
public sealed class WarscapeAtlasFileTests
{
    private const int RecordSize = 1048;
    private const string Path = "atlas.atlas";

    [Fact]
    public void ValidFileReadsEveryRecord()
    {
        var bytes = Atlas(
            Record("head_b", "unitmodels/parts/textures/head_b_diffuse", 0.25f, 0.5f, 0.125f, 0.25f, 256f, 128f));
        var file = WarscapeAtlasFile.Read(new MemoryStream(bytes), Path);

        var entry = Assert.Single(file.Entries);
        Assert.Equal("head_b", entry.SourceStem);
        Assert.Equal("unitmodels/parts/textures/head_b_diffuse", entry.SourceFile);
        Assert.Equal(0.25f, entry.U);
        Assert.Equal(0.5f, entry.V);
        Assert.Equal(0.125f, entry.Width);
        Assert.Equal(0.25f, entry.Height);
        Assert.Equal(256f, entry.SourcePixelWidth);
        Assert.Equal(128f, entry.SourcePixelHeight);
    }

    [Fact]
    public void BlankTextureMeansNoSourceFile()
    {
        var bytes = Atlas(Record("blank", "BlankTexture", 0f, 0f, 1f, 1f, 4f, 4f));
        var entry = Assert.Single(WarscapeAtlasFile.Read(new MemoryStream(bytes), Path).Entries);

        Assert.Null(entry.SourceFile);
    }

    [Fact]
    public void TruncatedFileThrowsWithPathAndOffset()
    {
        var bytes = Atlas(Record("a", "b", 0f, 0f, 1f, 1f, 1f, 1f));
        var error = Assert.Throws<InvalidDataException>(() =>
            WarscapeAtlasFile.Read(new MemoryStream(bytes[..^1]), Path));

        Assert.Contains(Path, error.Message);
        Assert.Contains("offset", error.Message);
    }

    [Fact]
    public void TrailingByteThrows()
    {
        var bytes = Atlas(Record("a", "b", 0f, 0f, 1f, 1f, 1f, 1f));
        Array.Resize(ref bytes, bytes.Length + 1);
        var error = Assert.Throws<InvalidDataException>(() => WarscapeAtlasFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("1 trailing bytes", error.Message);
        Assert.Contains(Path, error.Message);
    }

    [Fact]
    public void BadVersionThrows()
    {
        var bytes = Atlas(Record("a", "b", 0f, 0f, 1f, 1f, 1f, 1f));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0), 2);
        var error = Assert.Throws<InvalidDataException>(() => WarscapeAtlasFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("version is 2, expected 1", error.Message);
        Assert.Contains(Path, error.Message);
    }

    private static byte[] Atlas(params byte[][] records)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1u);
        writer.Write(0u);
        writer.Write((uint)records.Length);
        foreach (var record in records)
        {
            writer.Write(record);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] Record(string stem, string file, float u, float v, float width, float height, float pixelWidth, float pixelHeight)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        WriteField(writer, stem);
        WriteField(writer, file);
        foreach (var value in new[] { u, v, width, height, pixelWidth, pixelHeight })
        {
            writer.Write(value);
        }

        writer.Flush();
        var bytes = stream.ToArray();
        Assert.Equal(RecordSize, bytes.Length);
        return bytes;
    }

    private static void WriteField(BinaryWriter writer, string text)
    {
        var field = new byte[512];
        Encoding.Unicode.GetBytes(text).CopyTo(field, 0);
        writer.Write(field);
    }
}
