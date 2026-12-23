using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

public sealed class PackFileTests
{
    private const string PackPath = "bad.pack";
    private const uint ReleaseRaw = 0x01;
    private const uint ReleaseCompressed = 0x21;

    [Fact]
    public void RawEntryRoundTripsWithoutOptionalFields()
    {
        var payload = Encoding.ASCII.GetBytes("raw-payload");
        var bytes = SyntheticPackBuilder.Build(ReleaseRaw, new[] { SyntheticPackBuilder.Raw(@"units\a.txt", payload) });

        var pack = Read(bytes);

        Assert.Equal(PackVariant.Pfhs, pack.Variant);
        Assert.Equal(PackType.Release, pack.BaseType);
        Assert.False(pack.HasStoredSizes);
        Assert.False(pack.HasEntryTimestamps);
        var entry = Assert.Single(pack.Entries);
        Assert.Equal(@"units\a.txt", entry.Path);
        Assert.False(entry.IsCompressed);
        Assert.Null(entry.Timestamp);
        Assert.Equal((uint)payload.Length, entry.StoredSize);
        Assert.Equal(0UL, entry.Offset % 16);
        using var stream = entry.Open();
        Assert.Equal(payload, ReadAll(stream));
    }

    [Fact]
    public void CompressedLiteralsEntryRoundTrips()
    {
        var payload = Encoding.ASCII.GetBytes(new string('q', 300));
        var bytes = SyntheticPackBuilder.Build(ReleaseCompressed, new[] { SyntheticPackBuilder.Lz4Literals("data.bin", payload) });

        var entry = Assert.Single(Read(bytes).Entries);

        Assert.True(entry.IsCompressed);
        Assert.True(entry.StoredSize > entry.UncompressedSize);
        using var stream = entry.Open();
        Assert.Equal((long)payload.Length, stream.Length);
        Assert.Equal(0L, stream.Position);
        Assert.Equal(payload, ReadAll(stream));
    }

    [Fact]
    public void StoredSizeAndTimestampFlagsRoundTrip()
    {
        const uint TypeWord = 0x61; // Release with 0x20 and 0x40
        var raw = SyntheticPackBuilder.Raw("raw.txt", Encoding.ASCII.GetBytes("abcd"));
        raw = raw with { Timestamp = 1234 };
        var compressed = SyntheticPackBuilder.Lz4Literals("packed.txt", Encoding.ASCII.GetBytes("efghijkl"));
        compressed = compressed with { Timestamp = 5678 };

        var pack = Read(SyntheticPackBuilder.Build(TypeWord, new[] { raw, compressed }, timestamp: 99));

        Assert.True(pack.HasStoredSizes);
        Assert.True(pack.HasEntryTimestamps);
        Assert.Equal(99UL, pack.Timestamp);
        Assert.Equal(PackType.Release, pack.BaseType);
        Assert.Equal(1234UL, pack.Entries[0].Timestamp);
        Assert.False(pack.Entries[0].IsCompressed);
        Assert.Equal(5678UL, pack.Entries[1].Timestamp);
        Assert.True(pack.Entries[1].IsCompressed);
        Assert.Equal(compressed.Stored.Length, (int)pack.Entries[1].StoredSize);
        using var stream = pack.Entries[1].Open();
        Assert.Equal("efghijkl", Encoding.ASCII.GetString(ReadAll(stream)));
    }

    [Fact]
    public void BootTypeWithFlagsParses()
    {
        var pack = Read(SyntheticPackBuilder.Build(0x60, new[] { SyntheticPackBuilder.Raw("x", new byte[] { 1 }) }));

        Assert.Equal(PackType.Boot, pack.BaseType);
        Assert.True(pack.HasStoredSizes);
        Assert.True(pack.HasEntryTimestamps);
    }

    [Fact]
    public void StoredSizeEqualToUncompressedOpensRawBytes()
    {
        // These bytes form a valid LZ4 literal block; they must come back unchanged because stored == uncompressed.
        var payload = new byte[] { 0x40, (byte)'a', (byte)'b', (byte)'c', (byte)'d' };
        var pack = Read(SyntheticPackBuilder.Build(ReleaseCompressed, new[] { SyntheticPackBuilder.Raw("same.bin", payload) }));

        var entry = pack.Entries[0];
        Assert.False(entry.IsCompressed);
        Assert.Equal(payload.Length, (int)entry.StoredSize);
        using var stream = entry.Open();
        Assert.Equal(payload, ReadAll(stream));
    }

    [Fact]
    public void RawStreamIsBoundedAndSeekable()
    {
        var bytes = SyntheticPackBuilder.Build(
            ReleaseCompressed,
            new[]
            {
                SyntheticPackBuilder.Raw("first.bin", Encoding.ASCII.GetBytes("ABCD")),
                SyntheticPackBuilder.Raw("second.bin", Encoding.ASCII.GetBytes("WXYZ")),
            });
        var pack = Read(bytes);

        using var stream = pack.Entries[0].Open();

        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Equal(4L, stream.Length);
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
        Assert.Throws<IOException>(() => stream.Position = -1);

        Assert.Equal(2L, stream.Seek(-2, SeekOrigin.End));
        Assert.Equal("CD", Encoding.ASCII.GetString(ReadAll(stream)));

        stream.Position = 0;
        var buffer = new byte[100];
        Assert.Equal(4, stream.Read(buffer, 0, buffer.Length));
        Assert.Equal("ABCD", Encoding.ASCII.GetString(buffer, 0, 4));
        Assert.Equal(0, stream.Read(buffer, 0, buffer.Length));
        Assert.Equal(-1, stream.ReadByte());
    }

    [Fact]
    public void ReferenceIndexIsParsed()
    {
        var bytes = SyntheticPackBuilder.Build(
            ReleaseRaw,
            new[] { SyntheticPackBuilder.Raw("a.txt", new byte[] { 1 }) },
            references: new[] { "first.pack", "second.pack" });

        var pack = Read(bytes);

        Assert.Equal(new[] { "first.pack", "second.pack" }, pack.References);
    }

    [Fact]
    public void StreamIsNotOwnedByRead()
    {
        var bytes = SyntheticPackBuilder.Build(ReleaseRaw, new[] { SyntheticPackBuilder.Raw("a.txt", new byte[] { 7 }) });
        var stream = new MemoryStream(bytes);

        var pack = PackFile.Read(stream, PackPath);

        Assert.True(stream.CanRead);
        Assert.Equal((long)bytes.Length, stream.Length);
        using var entryStream = pack.Entries[0].Open();
        Assert.Equal(new byte[] { 7 }, ReadAll(entryStream));
    }

    [Fact]
    public void UnknownMagicThrowsWithPath()
    {
        var bytes = Valid();
        Encoding.ASCII.GetBytes("XXXX").CopyTo(bytes, 0);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("unknown magic", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Theory]
    [InlineData("PFH0")]
    [InlineData("PFH5")]
    public void ReservedVariantsAreNotSupported(string magic)
    {
        var bytes = Valid();
        Encoding.ASCII.GetBytes(magic).CopyTo(bytes, 0);

        var exception = Assert.Throws<NotSupportedException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
        Assert.Contains("offset 0", exception.Message);
    }

    [Fact]
    public void UnknownBaseTypeThrows()
    {
        var bytes = Valid();
        SyntheticPackBuilder.WriteU32(bytes, 4, 0x05);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("unknown base type 5", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void UnsupportedFlagThrows()
    {
        var bytes = Valid();
        SyntheticPackBuilder.WriteU32(bytes, 4, 0x81);

        var exception = Assert.Throws<NotSupportedException>(() => Read(bytes));

        Assert.Contains("unsupported type flags", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void TruncatedHeaderThrows()
    {
        var bytes = Valid()[..20];

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void TruncatedIndexThrows()
    {
        var bytes = Valid()[..40];

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("past the", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void UnterminatedEntryPathThrows()
    {
        var bytes = Valid();
        bytes[IndexEnd(bytes) - 1] = (byte)'x';

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("not NUL-terminated", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void MisalignedDataOffsetThrows()
    {
        var bytes = Valid();
        var offset = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(32));
        SyntheticPackBuilder.WriteU64(bytes, 32, offset + 1);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("aligned", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void DataOffsetBeyondEndOfFileThrows()
    {
        var bytes = Valid();
        SyntheticPackBuilder.WriteU64(bytes, 32, 0x100000);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("exceeds", exception.Message);
        Assert.Contains("entry 0", exception.Message);
    }

    [Fact]
    public void StoredRangeBeyondEndOfFileThrows()
    {
        var bytes = Build(ReleaseCompressed, SyntheticPackBuilder.Lz4Literals("data.bin", new byte[40]));
        SyntheticPackBuilder.WriteU32(bytes, 32 + 12, 1_000_000);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("exceeds", exception.Message);
        Assert.Contains("data.bin", exception.Message);
    }

    [Fact]
    public void IndexSizeMismatchThrows()
    {
        var bytes = Valid();
        var indexSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20));
        SyntheticPackBuilder.WriteU32(bytes, 20, indexSize + 4);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void FileCountMismatchThrows()
    {
        var bytes = Valid();
        SyntheticPackBuilder.WriteU32(bytes, 16, 2);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("truncated", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void ReferenceCountMismatchThrows()
    {
        var bytes = Valid();
        SyntheticPackBuilder.WriteU32(bytes, 8, 1);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("reference", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void FinalEntryNotAtEndOfFileThrows()
    {
        var bytes = Valid();
        Array.Resize(ref bytes, bytes.Length + 1);

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("not at end of file", exception.Message);
        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void MalformedCompressedInputThrowsOnOpenWithContext()
    {
        var malformed = new SyntheticPackBuilder.Entry("bad.bin", new byte[] { 0x10, (byte)'a', 0x05, 0x00 }, 8);
        var pack = Read(Build(ReleaseCompressed, malformed));

        var entry = pack.Entries[0];
        var exception = Assert.Throws<InvalidDataException>(() => entry.Open());

        Assert.Contains(PackPath, exception.Message);
        Assert.Contains("bad.bin", exception.Message);
        Assert.Contains("failed to decode", exception.Message);
    }

    [Fact]
    public void CompressedEntryDecodingToWrongSizeThrowsOnOpen()
    {
        var mismatched = new SyntheticPackBuilder.Entry("short.bin", SyntheticPackBuilder.Lz4LiteralBlock(Encoding.ASCII.GetBytes("abcd")), 8);
        var pack = Read(Build(ReleaseCompressed, mismatched));

        var exception = Assert.Throws<InvalidDataException>(() => pack.Entries[0].Open());

        Assert.Contains("decoded to 4 bytes", exception.Message);
        Assert.Contains("short.bin", exception.Message);
    }

    private static byte[] Valid()
    {
        return Build(ReleaseCompressed, SyntheticPackBuilder.Lz4Literals("data.bin", new byte[40]));
    }

    private static byte[] Build(uint typeWord, params SyntheticPackBuilder.Entry[] entries)
    {
        return SyntheticPackBuilder.Build(typeWord, entries);
    }

    private static int IndexEnd(byte[] bytes)
    {
        var referenceSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12));
        var indexSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20));
        return (int)(32 + referenceSize + indexSize);
    }

    private static PackFile Read(byte[] bytes)
    {
        return PackFile.Read(new MemoryStream(bytes), PackPath);
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
