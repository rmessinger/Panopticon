using System;
using System.IO;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Reads the installed NAPOLEON: Total War packs. Interactive: requires NAPOLEON_TOTAL_WAR_PATH pointing at the
/// install root that holds data. Tests skip at discovery when it is unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class NapoleonPfh0InstalledTests
{
    [NapoleonFact]
    public void EveryInstalledPackReadsAsPfh0WithoutDiagnostics()
    {
        var packPaths = Directory.GetFiles(NapoleonInstall.GetDataDirectory(), "*.pack");
        Assert.NotEmpty(packPaths);

        foreach (var path in packPaths)
        {
            using var stream = File.OpenRead(path);
            var pack = PackFile.Read(stream, path);
            Assert.Equal(PackVariant.Pfh0, pack.Variant);
        }

        using var fileSystem = NapoleonInstall.CreateFileSystem();
        Assert.Equal(packPaths.Length, fileSystem.Packs.Count);
        Assert.Empty(fileSystem.Diagnostics);
    }

    [NapoleonFact]
    public void FirstAndLastEntryOfEveryPackOpenAtFullLength()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();

        foreach (var pack in fileSystem.Packs)
        {
            Assert.NotEmpty(pack.Entries);
            AssertEntryReadsFully(pack.Entries[0]);
            AssertEntryReadsFully(pack.Entries[^1]);
        }
    }

    [NapoleonFact]
    public void NoInstalledPackDeclaresDependencies()
    {
        using var fileSystem = NapoleonInstall.CreateFileSystem();

        foreach (var pack in fileSystem.Packs)
        {
            Assert.Empty(pack.References);
        }
    }

    private static void AssertEntryReadsFully(PackEntry entry)
    {
        using var stream = entry.Open();
        Assert.Equal((long)entry.UncompressedSize, stream.Length);

        var buffer = new byte[stream.Length];
        stream.ReadExactly(buffer, 0, buffer.Length);
        Assert.Equal(-1, stream.ReadByte());
    }
}
