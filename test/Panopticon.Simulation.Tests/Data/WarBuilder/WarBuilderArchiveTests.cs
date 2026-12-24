using System;
using System.IO;
using System.Text;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Data.WarBuilder;

public sealed class WarBuilderArchiveTests
{
    [Fact]
    public void SyntheticArchive_ReadsIndexAndPayload()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".big");
        var expected = Encoding.UTF8.GetBytes("war builder synthetic payload");
        SyntheticWarBuilderBigBuilder.Build(path, "Data/Test.bin", expected);
        var archive = new WarBuilderArchive(path);
        Assert.True(archive.IsSupported);
        Assert.Single(archive.Entries);
        using var stream = archive.Open(archive.Entries[0]);
        using var result = new MemoryStream();
        stream.CopyTo(result);
        Assert.Equal(expected, result.ToArray());
        File.Delete(path);
    }
}
