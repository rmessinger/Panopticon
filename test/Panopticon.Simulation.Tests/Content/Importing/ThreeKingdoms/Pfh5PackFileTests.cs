using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class Pfh5PackFileTests
{
    private const string PackPath = "bad.pack";
    private const uint ReleaseRaw = 0x01;
    private const uint ReleaseTimestamped = 0x41;
    private const uint BootTimestamped = 0x40;
    private const uint Size = 0xF000_0000;

    [Fact]
    public void RawEntryParsesWithoutTimestamps()
    {
        var payload = Encoding.ASCII.GetBytes("raw-payload");
        var bytes = Pfh5PackBuilder.Build(ReleaseRaw, new[] { Pfh5PackBuilder.Raw(@"units\a.txt", payload) }, timestamp: 99);

        var pack = Read(bytes);

        Assert.Equal(PackVariant.Pfh5, pack.Variant);
        Assert.Equal(PackType.Release, pack.BaseType);
        Assert.Equal(ReleaseRaw, pack.TypeWord);
        Assert.False(pack.HasEntryTimestamps);
        Assert.Equal(99UL, pack.Timestamp);
        Assert.Empty(pack.References);
        Assert.Equal((ulong)bytes.Length, pack.FileLength);

        // Header 28 bytes, then one record: u32 size, u8 compression, 11-byte path, NUL = 17 bytes.
        Assert.Equal(45UL, pack.IndexEnd);
        var entry = Assert.Single(pack.Entries);
        Assert.Equal(@"units\a.txt", entry.Path);
        Assert.Equal(45UL, entry.Offset);
        Assert.Equal((uint)payload.Length, entry.UncompressedSize);
        Assert.Equal((uint)payload.Length, entry.StoredSize);
        Assert.False(entry.IsCompressed);
        Assert.Null(entry.Timestamp);
        using var stream = entry.Open();
        Assert.Equal(payload, ReadAll(stream));
    }

    [Fact]
    public void TimestampFlagAddsPerEntryTimestamps()
    {
        var bytes = Pfh5PackBuilder.Build(
            ReleaseTimestamped,
            new[]
            {
                new Pfh5PackBuilder.Entry("raw.txt", Encoding.ASCII.GetBytes("abcd"), Timestamp: 1234),
                new Pfh5PackBuilder.Entry("second.txt", Encoding.ASCII.GetBytes("efghijkl"), Timestamp: 5678),
            },
            timestamp: 99);

        var pack = Read(bytes);

        Assert.True(pack.HasEntryTimestamps);
        Assert.Equal(99UL, pack.Timestamp);
        Assert.Equal(2, pack.Entries.Count);

        // Records: 4 + 4 + 1 + 7 + 1 = 17 and 4 + 4 + 1 + 10 + 1 = 20 bytes after the 28-byte header.
        Assert.Equal(65UL, pack.Entries[0].Offset);
        Assert.Equal(1234UL, pack.Entries[0].Timestamp);
        Assert.Equal(4u, pack.Entries[0].StoredSize);
        Assert.Equal(69UL, pack.Entries[1].Offset);
        Assert.Equal(5678UL, pack.Entries[1].Timestamp);
        Assert.Equal(8u, pack.Entries[1].StoredSize);
        using var stream = pack.Entries[1].Open();
        Assert.Equal("efghijkl", Encoding.ASCII.GetString(ReadAll(stream)));
    }

    [Fact]
    public void BootTypeWithTimestampFlagParses()
    {
        var pack = Read(Pfh5PackBuilder.Build(BootTimestamped, new[] { new Pfh5PackBuilder.Entry("x", new byte[] { 1 }, Timestamp: 7) }));

        Assert.Equal(PackType.Boot, pack.BaseType);
        Assert.Equal(BootTimestamped, pack.TypeWord);
        Assert.True(pack.HasEntryTimestamps);
        Assert.Equal(7UL, Assert.Single(pack.Entries).Timestamp);
    }

    [Fact]
    public void ShaderTypeKeepsReleaseBaseAndTimestampFlag()
    {
        var pack = Read(Pfh5PackBuilder.Build(ReleaseTimestamped, new[] { Pfh5PackBuilder.Raw("s.bin", new byte[] { 1 }) }));

        Assert.Equal(PackType.Release, pack.BaseType);
        Assert.Equal(ReleaseTimestamped, pack.TypeWord);
        Assert.True(pack.HasEntryTimestamps);
    }

    [Fact]
    public void ReferenceListIsParsedAndShiftsPayloadOffset()
    {
        var bytes = Pfh5PackBuilder.Build(
            ReleaseRaw,
            new[] { Pfh5PackBuilder.Raw("a.txt", new byte[] { 1 }) },
            references: new[] { "first.pack", "second.pack" });

        var pack = Read(bytes);

        Assert.Equal(new[] { "first.pack", "second.pack" }, pack.References);

        // Header 28, references 11 + 12 = 23 bytes, one record 4 + 1 + 5 + 1 = 11 bytes.
        Assert.Equal(62UL, pack.IndexEnd);
        Assert.Equal(62UL, Assert.Single(pack.Entries).Offset);
    }

    [Fact]
    public void MultipleEntriesAreSequentialAndUnaligned()
    {
        var bytes = Pfh5PackBuilder.Build(
            ReleaseRaw,
            new[]
            {
                Pfh5PackBuilder.Raw("a.bin", new byte[] { 1 }),
                Pfh5PackBuilder.Raw(@"dir\b.bin", new byte[] { 2, 2, 2, 2, 2, 2, 2 }),
                Pfh5PackBuilder.Raw("dir/sub/c.bin", Encoding.ASCII.GetBytes(new string('c', 13))),
            });

        var pack = Read(bytes);

        // Records: 11 + 15 + 19 = 45 bytes after the 28-byte header, so payloads start at 73.
        Assert.Equal(73UL, pack.IndexEnd);
        Assert.Equal(3, pack.Entries.Count);
        Assert.Equal(73UL, pack.Entries[0].Offset);
        Assert.Equal(74UL, pack.Entries[1].Offset);
        Assert.Equal(81UL, pack.Entries[2].Offset);
        Assert.NotEqual(0UL, pack.Entries[1].Offset % 16);
        Assert.Equal(94UL, pack.FileLength);

        for (var i = 1; i < pack.Entries.Count; i++)
        {
            Assert.Equal(pack.Entries[i - 1].Offset + pack.Entries[i - 1].StoredSize, pack.Entries[i].Offset);
        }

        Assert.Equal(pack.FileLength, pack.Entries[^1].Offset + pack.Entries[^1].StoredSize);
        Assert.Equal(new[] { "a.bin", @"dir\b.bin", "dir/sub/c.bin" }, pack.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal(new byte[] { 1 }, ReadEntry(pack.Entries[0]));
        Assert.Equal(new byte[] { 2, 2, 2, 2, 2, 2, 2 }, ReadEntry(pack.Entries[1]));
        Assert.Equal(Encoding.ASCII.GetBytes(new string('c', 13)), ReadEntry(pack.Entries[2]));
    }

    [Fact]
    public void NonAsciiUtf8PathRoundTrips()
    {
        const string path = "\u00FCnits\\\u00E9.txt";
        var pack = Read(Pfh5PackBuilder.Build(ReleaseRaw, new[] { Pfh5PackBuilder.Raw(path, new byte[] { 5 }) }));

        Assert.Equal(path, Assert.Single(pack.Entries).Path);
    }

    [Fact]
    public void EntryStreamIsBoundedAndSeekable()
    {
        var pack = Read(Pfh5PackBuilder.Build(
            ReleaseRaw,
            new[]
            {
                Pfh5PackBuilder.Raw("first.bin", Encoding.ASCII.GetBytes("ABCD")),
                Pfh5PackBuilder.Raw("second.bin", Encoding.ASCII.GetBytes("WXYZ")),
            }));

        using var stream = pack.Entries[0].Open();

        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Equal(4L, stream.Length);
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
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
    public void OffsetsAboveFourGiBStayUnsigned64Bit()
    {
        var head = Pfh5PackBuilder.BuildHead(ReleaseRaw, Records());
        var length = (long)head.Length + 3L * Size;
        using var stream = new Pfh5SparseStream(head, length);

        var pack = PackFile.Read(stream, PackPath);

        Assert.Equal((ulong)length, pack.FileLength);
        Assert.Equal(3, pack.Entries.Count);
        for (var i = 0; i < pack.Entries.Count; i++)
        {
            Assert.Equal((ulong)head.Length + (ulong)i * Size, pack.Entries[i].Offset);
            Assert.Equal(Size, pack.Entries[i].StoredSize);
            Assert.Equal(Size, pack.Entries[i].UncompressedSize);
        }

        Assert.True(pack.Entries[2].Offset > uint.MaxValue);
        Assert.Equal(pack.FileLength, pack.Entries[2].Offset + pack.Entries[2].StoredSize);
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

    private static byte[] ReadEntry(PackEntry entry)
    {
        using var stream = entry.Open();
        return ReadAll(stream);
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
