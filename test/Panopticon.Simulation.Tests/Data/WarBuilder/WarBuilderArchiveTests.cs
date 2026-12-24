using System.IO;
using System.Linq;
using System.Text;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Data.WarBuilder;

public sealed class WarBuilderArchiveTests
{
    [Fact]
    public void ValidIndexReadsUtf16FieldsAndBoundedZlibPayload()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var expected = Encoding.UTF8.GetBytes("synthetic WAR-BUILDER data");
        var path = Write(temporary, new SyntheticWarBuilderBigBuilder.Entry(
            "Data/\u00DCnicode.bin", expected, Extension: ".BIN"));
        var archive = new WarBuilderArchive(path);

        Assert.Equal(WarBuilderArchiveStatus.Readable, archive.Result.Status);
        Assert.Single(archive.Entries);
        Assert.Equal("Data/\u00DCnicode.bin", archive.Entries[0].FullName);
        Assert.Equal((uint)expected.Length, archive.Entries[0].Length);
        using var stream = archive.Open(archive.Entries[0]);
        using var output = new MemoryStream();
        stream.CopyTo(output);
        Assert.Equal(expected, output.ToArray());
        Assert.False(stream.CanWrite);
    }

    [Fact]
    public void ValidMultiEntryArchiveReadsBothPayloadsAtTheirDistinctOffsets()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var first = Encoding.UTF8.GetBytes("first independent payload");
        var second = Encoding.UTF8.GetBytes("second payload is longer");
        var path = Path.Combine(temporary.Path, "multi.big");
        File.WriteAllBytes(path, SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("alpha/one.bin", first),
            new SyntheticWarBuilderBigBuilder.Entry("beta/two.dat", second)).Bytes);
        var archive = new WarBuilderArchive(path);

        Assert.Equal(WarBuilderArchiveStatus.Readable, archive.Result.Status);
        Assert.Equal(2, archive.Entries.Count);
        Assert.Equal(["alpha/one.bin", "beta/two.dat"], archive.Entries.Select(entry => entry.FullName));
        Assert.Equal([(uint)first.Length, (uint)second.Length], archive.Entries.Select(entry => entry.Length));
        Assert.NotEqual(archive.Entries[0].Offset, archive.Entries[1].Offset);
        Assert.Equal(first, ReadAll(archive.Open(archive.Entries[0])));
        Assert.Equal(second, ReadAll(archive.Open(archive.Entries[1])));
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("/absolute")]
    [InlineData("..\\evil")]
    [InlineData("x:y")]
    public void MaliciousExtensionsAreRejectedWithArchiveAndEntryContext(string extension)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var path = Path.Combine(temporary.Path, "extension.big");
        File.WriteAllBytes(path, SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("safe/item.bin", [1], Extension: extension)).Bytes);
        var archive = new WarBuilderArchive(path);

        Assert.Equal(WarBuilderArchiveStatus.Failed, archive.Result.Status);
        Assert.Contains(path, archive.Result.Reason);
        Assert.Contains("safe/item.bin", archive.Result.Reason);
        Assert.Contains("entry 0", archive.Result.Reason);
    }

    [Theory]
    [InlineData("bin")]
    [InlineData(".bin")]
    public void RecordedExtensionIsAppendedExactlyOnce(string extension)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var path = Path.Combine(temporary.Path, "fixture.big");
        File.WriteAllBytes(path, SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("Data/asset", [1], Extension: extension)).Bytes);
        var archive = new WarBuilderArchive(path);

        Assert.Equal("Data/asset.bin", Assert.Single(archive.Entries).FullName);
    }

    [Theory]
    [InlineData(10u, "WAR-BUILDER", (byte)1, WarBuilderArchiveStatus.Failed)]
    [InlineData(11u, "WAR-BUILDER", (byte)0, WarBuilderArchiveStatus.Failed)]
    [InlineData(11u, "BAD-BUILDER", (byte)1, WarBuilderArchiveStatus.Failed)]
    [InlineData(11u, "WAR-BUILDER", (byte)2, WarBuilderArchiveStatus.Unsupported)]
    public void HeaderFailuresAreExplicit(uint headerLength, string magic, byte marker, WarBuilderArchiveStatus status)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var fixture = SyntheticWarBuilderBigBuilder.BuildBytes(
            [new SyntheticWarBuilderBigBuilder.Entry("x.bin", [1])], magic, headerLength, marker);
        var archive = Read(temporary, fixture.Bytes);

        Assert.Equal(status, archive.Result.Status);
        Assert.False(string.IsNullOrWhiteSpace(archive.Result.Reason));
        Assert.Contains(archive.Result.ArchivePath, archive.Result.Reason);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(31)]
    [InlineData(40)]
    [InlineData(76)]
    [InlineData(94)]
    public void TruncatedHeaderIndexPathExtensionAndRowsFailExplicitly(int length)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var fixture = SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("Data/file.bin", [1, 2, 3]));
        Assert.True(length < fixture.Bytes.Length);
        var archive = Read(temporary, fixture.Bytes[..length]);

        Assert.Equal(WarBuilderArchiveStatus.Failed, archive.Result.Status);
        Assert.Contains(archive.Result.ArchivePath, archive.Result.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NonzeroReservedFieldsAreRejected(bool firstReserved)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var entry = firstReserved
            ? new SyntheticWarBuilderBigBuilder.Entry("x.bin", [1], FirstReserved: 1)
            : new SyntheticWarBuilderBigBuilder.Entry("x.bin", [1], SecondReserved: 1);
        var archive = Read(temporary, SyntheticWarBuilderBigBuilder.BuildBytes(entry).Bytes);

        Assert.Equal(WarBuilderArchiveStatus.Failed, archive.Result.Status);
        Assert.Contains("reserved", archive.Result.Reason);
    }

    [Theory]
    [InlineData(uint.MaxValue, null)]
    [InlineData(null, uint.MaxValue)]
    public void InvalidPayloadRangesAreRejected(uint? offset, uint? compressedLength)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var entry = new SyntheticWarBuilderBigBuilder.Entry(
            "x.bin", [1, 2, 3], OffsetOverride: offset, CompressedLengthOverride: compressedLength);
        var archive = Read(temporary, SyntheticWarBuilderBigBuilder.BuildBytes(entry).Bytes);

        Assert.Equal(WarBuilderArchiveStatus.Failed, archive.Result.Status);
        Assert.Contains("entry 0", archive.Result.Reason);
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("truncated")]
    [InlineData("short")]
    [InlineData("long")]
    public void CorruptTruncatedAndWrongSizedZlibPayloadsFailOnRead(string failure)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var actual = Encoding.UTF8.GetBytes("payload with enough bytes to distinguish");
        var compressed = SyntheticWarBuilderBigBuilder.Compress(actual);
        var declared = actual.Length;
        switch (failure)
        {
            case "corrupt":
                compressed = [0, 1, 2, 3, 4];
                break;
            case "truncated":
                compressed = compressed[..^2];
                break;
            case "short":
                declared += 3;
                break;
            case "long":
                declared -= 3;
                break;
        }

        var archive = Read(temporary, SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry(
                "folder/item.bin", actual, Compressed: compressed, DeclaredLength: (uint)declared)).Bytes);
        Assert.Equal(WarBuilderArchiveStatus.Readable, archive.Result.Status);
        var error = Assert.Throws<InvalidDataException>(() =>
        {
            using var stream = archive.Open(archive.Entries.Single());
            stream.CopyTo(Stream.Null);
        });
        Assert.Contains(archive.Result.ArchivePath, error.Message);
        Assert.Contains("folder/item.bin", error.Message);
    }

    [Theory]
    [InlineData("../escape.bin")]
    [InlineData("folder/../escape.bin")]
    [InlineData("/absolute.bin")]
    [InlineData("\\absolute.bin")]
    [InlineData("C:\\drive.bin")]
    [InlineData("C:drive.bin")]
    public void TraversalAndRootedPathsAreRejected(string entryPath)
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var archive = Read(temporary, SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry(entryPath, [1])).Bytes);

        Assert.Equal(WarBuilderArchiveStatus.Failed, archive.Result.Status);
        Assert.Contains("entry 0", archive.Result.Reason);
    }

    [Fact]
    public void DuplicateNormalizedPathsAreRejectedWithinArchive()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var archive = Read(temporary, SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("Data/file.bin", [1]),
            new SyntheticWarBuilderBigBuilder.Entry("data\\FILE.BIN", [2])).Bytes);

        Assert.Equal(WarBuilderArchiveStatus.Failed, archive.Result.Status);
        Assert.Contains("duplicate", archive.Result.Reason);
    }

    [Fact]
    public void TruncationBetweenIndexAndPayloadIsRejected()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var fixture = SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry("x.bin", [1, 2, 3]));
        var archive = Read(temporary, fixture.Bytes[..fixture.FirstPayloadOffset]);

        Assert.Equal(WarBuilderArchiveStatus.Failed, archive.Result.Status);
        Assert.Contains("offset", archive.Result.Reason);
    }

    private static string Write(SyntheticWarBuilderBigBuilder.TempDirectory temporary, SyntheticWarBuilderBigBuilder.Entry entry)
    {
        var path = Path.Combine(temporary.Path, "fixture.big");
        File.WriteAllBytes(path, SyntheticWarBuilderBigBuilder.BuildBytes(entry).Bytes);
        return path;
    }

    private static WarBuilderArchive Read(SyntheticWarBuilderBigBuilder.TempDirectory temporary, byte[] bytes)
    {
        var path = Path.Combine(temporary.Path, "fixture.big");
        File.WriteAllBytes(path, bytes);
        return new WarBuilderArchive(path);
    }

    private static byte[] ReadAll(Stream stream)
    {
        using (stream)
        using (var output = new MemoryStream())
        {
            stream.CopyTo(output);
            return output.ToArray();
        }
    }
}
