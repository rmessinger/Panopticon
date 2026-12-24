using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Data.WarBuilder;

public sealed class WarBuilderBigFileSystemTests
{
    [Fact]
    public void CaseInsensitiveLookupAndRecursiveEnumerationFindSubfolderArchives()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        WriteArchive(temporary.Path, "bigs/sub/z.big", "Data/Test.bin", "contents");

        using (var fileSystem = new WarBuilderBigFileSystem(temporary.Path))
        {
            var entry = fileSystem.GetFile("data\\TEST.BIN");
            Assert.NotNull(entry);
            Assert.Equal((uint)8, entry.Length);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("contents", reader.ReadToEnd());
            Assert.Null(fileSystem.GetFile("data/missing.bin"));
            Assert.Single(fileSystem.GetFilesInDirectory("DATA", "*.BIN", SearchOption.AllDirectories));
            Assert.Empty(fileSystem.GetFilesInDirectory("", "*.BIN"));
        }

        Directory.Delete(temporary.Path, recursive: true);
    }

    [Fact]
    public void CrossArchiveCollisionKeepsTotalSortedWinnerAndReportsOverride()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        WriteArchive(temporary.Path, "BIGS/a.big", "Data/shared.bin", "first");
        WriteArchive(temporary.Path, "BIGS/A.BIG", "data\\SHARED.bin", "case tie");
        WriteArchive(temporary.Path, "BIGS/b.big", "DATA/SHARED.BIN", "last");

        using var fileSystem = new WarBuilderBigFileSystem(temporary.Path);
        Assert.Equal(3, fileSystem.ArchiveResults.Count);
        Assert.Equal(
            fileSystem.ArchiveResults.OrderBy(result => result.ArchivePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(result => result.ArchivePath, StringComparer.Ordinal)
                .Select(result => result.ArchivePath),
            fileSystem.ArchiveResults.Select(result => result.ArchivePath));
        Assert.Equal(2, fileSystem.ArchiveResults.Count(result =>
            result.Status == WarBuilderArchiveStatus.Readable && result.Reason.Contains("collision", StringComparison.OrdinalIgnoreCase)));
        using var reader = new StreamReader(fileSystem.GetFile("DATA/shared.bin")!.Open());
        Assert.Equal("case tie", reader.ReadToEnd());
    }

    [Fact]
    public void UnsupportedAndMalformedArchivesAreReportedWhileValidSiblingRemainsQueryable()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        WriteArchive(temporary.Path, "BIGS/0-good.big", "valid.bin", "valid");
        WriteBytes(temporary.Path, "BIGS/1-unsupported.big",
            SyntheticWarBuilderBigBuilder.BuildBytes([], "WAR-BUILDER", 11, 2).Bytes);
        WriteBytes(temporary.Path, "BIGS/2-malformed.big", [0, 1, 2]);

        using var fileSystem = new WarBuilderBigFileSystem(temporary.Path);
        Assert.Equal(3, fileSystem.ArchiveResults.Count);
        Assert.Equal(WarBuilderArchiveStatus.Readable, fileSystem.ArchiveResults[0].Status);
        Assert.Equal(WarBuilderArchiveStatus.Unsupported, fileSystem.ArchiveResults[1].Status);
        Assert.Equal(WarBuilderArchiveStatus.Failed, fileSystem.ArchiveResults[2].Status);
        Assert.All(fileSystem.ArchiveResults, result => Assert.False(string.IsNullOrWhiteSpace(result.Reason)));
        using var reader = new StreamReader(fileSystem.GetFile("valid.bin")!.Open());
        Assert.Equal("valid", reader.ReadToEnd());
    }

    [Fact]
    public void DuplicateTopLevelBigsDirectoriesAreRejected()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        Directory.CreateDirectory(Path.Combine(temporary.Path, "BIGS"));
        Directory.CreateDirectory(Path.Combine(temporary.Path, "bigs"));

        var exception = Assert.Throws<InvalidDataException>(() => new WarBuilderBigFileSystem(temporary.Path));
        Assert.Contains("BIGS", exception.Message);
    }

    private static void WriteArchive(string root, string relativePath, string entryPath, string text)
    {
        WriteBytes(root, relativePath, SyntheticWarBuilderBigBuilder.BuildBytes(
            new SyntheticWarBuilderBigBuilder.Entry(entryPath, Encoding.UTF8.GetBytes(text))).Bytes);
    }

    private static void WriteBytes(string root, string relativePath, byte[] bytes)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
