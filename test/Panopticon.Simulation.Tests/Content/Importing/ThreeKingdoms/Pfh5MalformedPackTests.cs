using System;
using System.IO;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class Pfh5MalformedPackTests
{
    private const string PackPath = "bad.pack";
    private const uint ReleaseRaw = 0x01;
    private const uint Size = 0xF000_0000;

    // Valid() layout: header 0-27, one record 28-41 (size 28-31, compression 32, "data.bin" 33-40, NUL 41), payload 42-45.
    private const int RecordStart = Pfh5PackBuilder.HeaderSize;
    private const int RecordPathStart = RecordStart + 5;
    private const int RecordTerminator = 41;

    [Fact]
    public void TruncatedHeaderThrows()
    {
        var bytes = Valid()[..27];

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void IndexPastEndOfFileThrows()
    {
        var bytes = Valid();
        Pfh5PackBuilder.WriteU32(bytes, Pfh5PackBuilder.IndexSizeOffset, 1000);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void IndexSmallerThanRecordsThrows()
    {
        var bytes = Valid();
        Pfh5PackBuilder.WriteU32(bytes, Pfh5PackBuilder.IndexSizeOffset, 13);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void IndexLargerThanRecordsThrows()
    {
        // The extra two bytes fall inside the payload; the parser must not treat them as index bytes.
        var bytes = Valid();
        Pfh5PackBuilder.WriteU32(bytes, Pfh5PackBuilder.IndexSizeOffset, 16);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void FileCountAboveRecordsThrows()
    {
        var bytes = Valid();
        Pfh5PackBuilder.WriteU32(bytes, Pfh5PackBuilder.FileCountOffset, 2);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void FileCountBelowRecordsThrows()
    {
        var bytes = Valid();
        Pfh5PackBuilder.WriteU32(bytes, Pfh5PackBuilder.FileCountOffset, 0);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void ReferenceCountAboveReferencesThrows()
    {
        var bytes = Pfh5PackBuilder.Build(ReleaseRaw, new[] { Pfh5PackBuilder.Raw("a.txt", new byte[] { 1 }) }, references: new[] { "a.pack" });
        Pfh5PackBuilder.WriteU32(bytes, Pfh5PackBuilder.ReferenceCountOffset, 2);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void UnterminatedReferenceThrows()
    {
        var bytes = Pfh5PackBuilder.Build(ReleaseRaw, new[] { Pfh5PackBuilder.Raw("a.txt", new byte[] { 1 }) }, references: new[] { "a.pack" });
        // The reference "a.pack" occupies 28-34 with its NUL at 34.
        bytes[RecordStart + 6] = (byte)'x';

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void UnterminatedPathThrows()
    {
        var bytes = Valid();
        bytes[RecordTerminator] = (byte)'x';

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void EmptyNameThrows()
    {
        var bytes = Pfh5PackBuilder.Build(ReleaseRaw, new[] { Pfh5PackBuilder.Raw(string.Empty, new byte[] { 1 }) });

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void InvalidUtf8NameThrows()
    {
        var bytes = Valid();
        bytes[RecordPathStart] = 0xFF;

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Theory]
    [InlineData(0x11u)]
    [InlineData(0x81u)]
    [InlineData(0x91u)]
    public void EncryptedDataOrIndexIsRejectedWithContext(uint typeWord)
    {
        var bytes = Pfh5PackBuilder.Build(typeWord, new[] { Pfh5PackBuilder.Raw("data.bin", new byte[] { 1, 2, 3, 4 }) });

        var exception = Assert.Throws<NotSupportedException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
        Assert.True(exception.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase), exception.Message);
    }

    [Fact]
    public void NonzeroCompressionIsRejectedWithContext()
    {
        var bytes = Pfh5PackBuilder.Build(
            ReleaseRaw,
            new[] { new Pfh5PackBuilder.Entry("data.bin", new byte[] { 1, 2, 3, 4 }, Compression: 1) });

        var exception = Assert.Throws<NotSupportedException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
        Assert.Contains("data.bin", exception.Message);
        Assert.True(exception.Message.Contains("compress", StringComparison.OrdinalIgnoreCase), exception.Message);
    }

    [Fact]
    public void PayloadExtentPastEndOfFileThrows()
    {
        var bytes = Valid();
        Pfh5PackBuilder.WriteU32(bytes, RecordStart, 1_000_000);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
        Assert.Contains("data.bin", exception.Message);
    }

    [Fact]
    public void TruncatedFinalPayloadThrows()
    {
        var bytes = Valid()[..^1];

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
        Assert.Contains("data.bin", exception.Message);
    }

    [Fact]
    public void TrailingByteAfterFinalPayloadThrows()
    {
        var bytes = Valid();
        Array.Resize(ref bytes, bytes.Length + 1);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void CumulativeOffsetPastEndOfFileThrows()
    {
        var head = Pfh5PackBuilder.BuildHead(ReleaseRaw, Records());
        using var stream = new Pfh5SparseStream(head, head.Length + 3L * Size - 1);

        var exception = Assert.Throws<InvalidDataException>(() => PackFile.Read(stream, PackPath));

        Assert.Contains(PackPath, exception.Message);
        Assert.Contains("c.bin", exception.Message);
    }

    private static byte[] Valid()
    {
        return Pfh5PackBuilder.Build(ReleaseRaw, new[] { Pfh5PackBuilder.Raw("data.bin", new byte[] { 1, 2, 3, 4 }) });
    }

    private static Pfh5PackBuilder.IndexRecord[] Records()
    {
        return new[]
        {
            new Pfh5PackBuilder.IndexRecord("a.bin", Size),
            new Pfh5PackBuilder.IndexRecord("b.bin", Size),
            new Pfh5PackBuilder.IndexRecord("c.bin", Size),
        };
    }

    private static PackFile Read(byte[] bytes)
    {
        return PackFile.Read(new MemoryStream(bytes), PackPath);
    }
}
