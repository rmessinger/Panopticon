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
    public void LookupIsCaseInsensitiveAndSubfolderArchivesAreEnumerated()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        SyntheticWarBuilderBigBuilder.Build(Path.Combine(root, "bigs", "sub", "one.BIG"), "Data/Test.bin", Encoding.UTF8.GetBytes("content"));
        using var fs = new WarBuilderBigFileSystem(root);
        var entry = fs.GetFile("data\\TEST.BIN");
        Assert.NotNull(entry);
        Assert.Equal((uint)7, entry.Length);
        Assert.Single(fs.GetFilesInDirectory("DATA", "*", SearchOption.AllDirectories));
        Directory.Delete(root, true);
    }

    [Fact]
    public void CrossArchiveCollisionKeepsSortedWinnerAndReportsOverride()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var archiveDirectory = Path.Combine(root, "BIGS");
        SyntheticWarBuilderBigBuilder.Build(Path.Combine(archiveDirectory, "a.big"), "Data/shared.bin", Encoding.UTF8.GetBytes("first"));
        SyntheticWarBuilderBigBuilder.Build(Path.Combine(archiveDirectory, "b.big"), "data\\SHARED.bin", Encoding.UTF8.GetBytes("second"));
        using var fs = new WarBuilderBigFileSystem(root);
        Assert.Equal(2, fs.ArchiveResults.Count);
        Assert.Contains(fs.ArchiveResults, result => result.Error?.Contains("collision", StringComparison.OrdinalIgnoreCase) == true);
        using var reader = new StreamReader(fs.GetFile("DATA/shared.BIN")!.Open());
        Assert.Equal("first", reader.ReadToEnd());
        Directory.Delete(root, true);
    }
}
