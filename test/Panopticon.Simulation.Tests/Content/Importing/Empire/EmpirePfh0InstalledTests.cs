using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Reads the installed EMPIRE: Total War packs. Interactive: requires EMPIRE_TOTAL_WAR_PATH pointing at the
/// install root that holds data. Tests skip at discovery when it is unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpirePfh0InstalledTests
{
    private static readonly string[] PatchChain = { "patch.pack", "patch2.pack", "patch3.pack", "patch4.pack", "patch5.pack" };

    [EmpireFact]
    public void EveryInstalledPackReadsAsPfh0WithoutDiagnostics()
    {
        var packPaths = Directory.GetFiles(EmpireInstall.GetDataDirectory(), "*.pack");
        Assert.NotEmpty(packPaths);

        foreach (var path in packPaths)
        {
            using var stream = File.OpenRead(path);
            var pack = PackFile.Read(stream, path);
            Assert.Equal(PackVariant.Pfh0, pack.Variant);
        }

        using var fileSystem = EmpireInstall.CreateFileSystem();
        Assert.Equal(packPaths.Length, fileSystem.Packs.Count);
        Assert.Empty(fileSystem.Diagnostics);
    }

    [EmpireFact]
    public void FirstAndLastEntryOfEveryPackOpenAtFullLength()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();

        foreach (var pack in fileSystem.Packs)
        {
            Assert.NotEmpty(pack.Entries);
            AssertEntryReadsFully(pack.Entries[0]);
            AssertEntryReadsFully(pack.Entries[^1]);
        }
    }

    [EmpireFact]
    public void PatchChainMountsInDependencyOrder()
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        var mounted = fileSystem.Packs.Select(pack => Path.GetFileName(pack.Path)).ToList();

        var indices = PatchChain
            .Select(name => mounted.FindIndex(mountedName => string.Equals(mountedName, name, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        Assert.All(indices, index => Assert.True(index >= 0));
        Assert.Equal(indices.OrderBy(index => index).ToArray(), indices);

        for (var i = 1; i < PatchChain.Length; i++)
        {
            var pack = fileSystem.Packs[indices[i]];
            Assert.Contains(PatchChain[i - 1], pack.References, StringComparer.OrdinalIgnoreCase);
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
