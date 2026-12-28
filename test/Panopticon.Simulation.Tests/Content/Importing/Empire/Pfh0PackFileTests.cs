using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

public sealed class Pfh0PackFileTests
{
    private const string PackPath = "bad.pack";
    private const uint ReleaseType = 0x01;

    [Fact]
    public void ValidPackExposesMetadataAndEntries()
    {
        var bytes = Pfh0PackBuilder.Build(
            ReleaseType,
            new[] { "base.pack" },
            new[]
            {
                Pfh0PackBuilder.File(@"units\a.txt", Encoding.ASCII.GetBytes("alpha")),
                Pfh0PackBuilder.File(@"units\b.txt", Encoding.ASCII.GetBytes("beta!")),
            });

        var pack = Read(bytes);

        Assert.Equal(PackVariant.Pfh0, pack.Variant);
        Assert.Equal(PackType.Release, pack.BaseType);
        Assert.Equal(ReleaseType, pack.TypeWord);
        Assert.False(pack.HasStoredSizes);
        Assert.False(pack.HasEntryTimestamps);
        Assert.Equal(0UL, pack.Timestamp);
        Assert.Equal(new[] { "base.pack" }, pack.References);
        Assert.Equal((ulong)bytes.Length, pack.FileLength);
        Assert.Equal(2, pack.Entries.Count);

        var first = pack.Entries[0];
        var second = pack.Entries[1];
        Assert.Equal(@"units\a.txt", first.Path);
        Assert.Equal(@"units\b.txt", second.Path);
        Assert.Equal(pack.IndexEnd, first.Offset);
        Assert.Equal(first.Offset + first.StoredSize, second.Offset);
        Assert.Equal(5u, first.UncompressedSize);
        Assert.Equal(5u, first.StoredSize);
        Assert.False(first.IsCompressed);
        Assert.Null(first.Timestamp);

        using var stream = second.Open();
        Assert.Equal("beta!", ReadAllText(stream));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("reference region")]
    [InlineData("file index record")]
    [InlineData("payload")]
    public void TruncatedPackThrowsInvalidDataException(string region)
    {
        var bytes = region switch
        {
            "header" => Pfh0PackBuilder.Build(ReleaseType, Array.Empty<string>(), new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1 }) })[..10],
            "reference region" => Pfh0PackBuilder.Build(ReleaseType, new[] { "base.pack" }, new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1 }) })[..(Pfh0PackBuilder.HeaderSize + 4)],
            "file index record" => Pfh0PackBuilder.Assemble(
                ReleaseType,
                0,
                Array.Empty<byte>(),
                2,
                Pfh0PackBuilder.FileIndexRegion(new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1, 2, 3 }) }).Concat(new byte[] { 3, 0, 0, 0 }).ToArray(),
                new byte[] { 1, 2, 3 }),
            _ => Pfh0PackBuilder.Build(ReleaseType, Array.Empty<string>(), new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1, 2, 3, 4, 5, 6 }) })[..^2],
        };

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void TrailingBytesAfterPayloadsThrow()
    {
        var bytes = Pfh0PackBuilder.Build(ReleaseType, Array.Empty<string>(), new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1 }) });
        var padded = bytes.Concat(new byte[] { 0 }).ToArray();

        var exception = Assert.Throws<InvalidDataException>(() => Read(padded));

        Assert.Contains("not at end of file", exception.Message);
    }

    [Theory]
    [InlineData("..\\a")]
    [InlineData("a\\..\\b")]
    [InlineData("\\a")]
    [InlineData("c:\\a")]
    public void TraversalAndDrivePathsAreRejected(string path)
    {
        var bytes = Pfh0PackBuilder.Build(ReleaseType, Array.Empty<string>(), new[] { Pfh0PackBuilder.File(path, new byte[] { 1 }) });

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a\\b")]
    [InlineData("a/b")]
    [InlineData("c:x")]
    [InlineData("")]
    public void InvalidDependencyNamesAreRejected(string reference)
    {
        var bytes = Pfh0PackBuilder.Build(ReleaseType, new[] { reference }, new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1 }) });

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void FileCountMismatchThrows(int delta)
    {
        var files = new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1, 2 }), Pfh0PackBuilder.File("b.txt", new byte[] { 3, 4 }) };
        var bytes = Pfh0PackBuilder.Assemble(
            ReleaseType,
            0,
            Array.Empty<byte>(),
            (uint)(files.Length + delta),
            Pfh0PackBuilder.FileIndexRegion(files),
            Pfh0PackBuilder.Payloads(files));

        Assert.Throws<InvalidDataException>(() => Read(bytes));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ReferenceCountMismatchThrows(int delta)
    {
        var files = new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1 }) };
        var bytes = Pfh0PackBuilder.Assemble(
            ReleaseType,
            (uint)(1 + delta),
            Pfh0PackBuilder.ReferenceRegion(new[] { Pfh0PackBuilder.Utf8("base.pack") }),
            1,
            Pfh0PackBuilder.FileIndexRegion(files),
            Pfh0PackBuilder.Payloads(files));

        Assert.Throws<InvalidDataException>(() => Read(bytes));
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x20)]
    [InlineData(0x41)]
    [InlineData(0x80)]
    public void UnsupportedTypeFlagsThrow(int typeWord)
    {
        var bytes = Pfh0PackBuilder.Build((uint)typeWord, Array.Empty<string>(), new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1 }) });

        var exception = Assert.Throws<NotSupportedException>(() => Read(bytes));

        Assert.Contains(PackPath, exception.Message);
    }

    [Fact]
    public void UnknownBaseTypeThrows()
    {
        var bytes = Pfh0PackBuilder.Build(0x05, Array.Empty<string>(), new[] { Pfh0PackBuilder.File("a.txt", new byte[] { 1 }) });

        var exception = Assert.Throws<InvalidDataException>(() => Read(bytes));

        Assert.Contains("base type 5", exception.Message);
    }

    [Fact]
    public void NonUtf8NameDecodesAsLatin1WhileValidUtf8StaysUtf8()
    {
        var latin1Entry = new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'.', (byte)'t', (byte)'x', (byte)'t' };
        var utf8Entry = Pfh0PackBuilder.Utf8("caf\u00E9b.txt");
        var latin1Reference = new byte[] { (byte)'b', (byte)'a', (byte)'s', (byte)'e', 0xE9, (byte)'.', (byte)'p', (byte)'a', (byte)'c', (byte)'k' };
        var files = new[]
        {
            new Pfh0PackBuilder.PackedFile(latin1Entry, new byte[] { 1 }),
            new Pfh0PackBuilder.PackedFile(utf8Entry, new byte[] { 2 }),
        };
        var bytes = Pfh0PackBuilder.Assemble(
            ReleaseType,
            1,
            Pfh0PackBuilder.ReferenceRegion(new[] { latin1Reference }),
            2,
            Pfh0PackBuilder.FileIndexRegion(files),
            Pfh0PackBuilder.Payloads(files));

        var pack = Read(bytes);

        Assert.Equal("base\u00E9.pack", Assert.Single(pack.References));
        Assert.Equal("caf\u00E9.txt", pack.Entries[0].Path);
        Assert.Equal("caf\u00E9b.txt", pack.Entries[1].Path);
    }

    /// <summary>The stream stays open: entries read their payloads from it after Read returns.</summary>
    private static PackFile Read(byte[] bytes)
    {
        return PackFile.Read(new MemoryStream(bytes), PackPath);
    }

    private static string ReadAllText(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
