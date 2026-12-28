using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

public sealed class Pfh0PackFileSystemTests
{
    private const uint ReleaseType = 0x01;
    private const uint PatchType = 0x02;
    private static readonly string[] NoReferences = Array.Empty<string>();

    [Fact]
    public void ChainedPatchResolvesToDependentPackWhenNameOrderDisagrees()
    {
        WithTempDirectory(directory =>
        {
            // Name order is a, b, c; the chain is a -> b -> c, so c mounts first and a wins.
            WritePack(directory, "a.pack", ReleaseType, new[] { "b.pack" }, "shared.txt", "from a");
            WritePack(directory, "b.pack", ReleaseType, new[] { "c.pack" }, "shared.txt", "from b");
            WritePack(directory, "c.pack", ReleaseType, NoReferences, "shared.txt", "from c");

            using var fileSystem = new PackFileSystem(directory);

            Assert.Equal(new[] { "c.pack", "b.pack", "a.pack" }, MountedNames(fileSystem));
            Assert.Equal("from a", ReadText(fileSystem, "shared.txt"));
            Assert.Empty(fileSystem.Diagnostics);
        });
    }

    [Fact]
    public void BaseTypeOverridesSamePathRegardlessOfDependencies()
    {
        WithTempDirectory(directory =>
        {
            WritePack(directory, "a.pack", ReleaseType, new[] { "z.pack" }, "shared.txt", "from a");
            WritePack(directory, "z.pack", ReleaseType, NoReferences, "shared.txt", "from z");
            WritePack(directory, "p.pack", PatchType, NoReferences, "shared.txt", "from patch");

            using var fileSystem = new PackFileSystem(directory);

            Assert.Equal("from patch", ReadText(fileSystem, "shared.txt"));
            Assert.Equal(new[] { "z.pack", "a.pack", "p.pack" }, MountedNames(fileSystem));
        });
    }

    [Fact]
    public void DependencyInHigherBaseTypeDoesNotReorderAcrossTypes()
    {
        WithTempDirectory(directory =>
        {
            WritePack(directory, "a.pack", ReleaseType, new[] { "p.pack" }, "shared.txt", "from a");
            WritePack(directory, "p.pack", PatchType, NoReferences, "shared.txt", "from patch");

            using var fileSystem = new PackFileSystem(directory);

            Assert.Equal(new[] { "a.pack", "p.pack" }, MountedNames(fileSystem));
            Assert.Equal("from patch", ReadText(fileSystem, "shared.txt"));
            Assert.Empty(fileSystem.Diagnostics);
        });
    }

    [Fact]
    public void MissingDependencyReportsDiagnosticAndFilesStillResolve()
    {
        WithTempDirectory(directory =>
        {
            WritePack(directory, "a.pack", ReleaseType, new[] { "gone.pack" }, "units\\a.txt", "still here");

            using var fileSystem = new PackFileSystem(directory);

            var diagnostic = Assert.Single(fileSystem.Diagnostics);
            Assert.Equal(PackDiagnosticKind.MissingDependency, diagnostic.Kind);
            Assert.Equal("a.pack", diagnostic.PackName);
            Assert.Equal(new[] { "gone.pack" }, diagnostic.DependencyNames);
            Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
            Assert.Equal("still here", ReadText(fileSystem, "units/a.txt"));
        });
    }

    [Fact]
    public void TwoPackCycleReportsOneDiagnosticWithDeterministicOrder()
    {
        WithTempDirectory(directory =>
        {
            WritePack(directory, "b.pack", ReleaseType, new[] { "a.pack" }, "shared.txt", "from b");
            WritePack(directory, "a.pack", ReleaseType, new[] { "b.pack" }, "shared.txt", "from a");

            using var first = new PackFileSystem(directory);
            using var second = new PackFileSystem(directory);

            var diagnostic = Assert.Single(first.Diagnostics);
            Assert.Equal(PackDiagnosticKind.DependencyCycle, diagnostic.Kind);
            Assert.Equal("a.pack", diagnostic.PackName);
            Assert.Equal(new[] { "a.pack", "b.pack" }, diagnostic.DependencyNames);
            Assert.Equal(new[] { "a.pack", "b.pack" }, MountedNames(first));
            Assert.Equal(MountedNames(first), MountedNames(second));
            Assert.Equal(first.Diagnostics.Single().Message, second.Diagnostics.Single().Message);
            Assert.Equal("from b", ReadText(first, "shared.txt"));
        });
    }

    [Fact]
    public void SelfReferenceReportsCycleAndFilesResolve()
    {
        WithTempDirectory(directory =>
        {
            WritePack(directory, "self.pack", ReleaseType, new[] { "self.pack" }, "shared.txt", "self");

            using var fileSystem = new PackFileSystem(directory);

            var diagnostic = Assert.Single(fileSystem.Diagnostics);
            Assert.Equal(PackDiagnosticKind.DependencyCycle, diagnostic.Kind);
            Assert.Equal("self.pack", diagnostic.PackName);
            Assert.Equal(new[] { "self.pack" }, diagnostic.DependencyNames);
            Assert.Equal("self", ReadText(fileSystem, "shared.txt"));
        });
    }

    [Fact]
    public void DependencyNamesResolveCaseInsensitively()
    {
        WithTempDirectory(directory =>
        {
            WritePack(directory, "a.pack", ReleaseType, new[] { "BASE.PACK" }, "shared.txt", "from a");
            WritePack(directory, "Base.pack", ReleaseType, NoReferences, "shared.txt", "from base");

            using var fileSystem = new PackFileSystem(directory);

            Assert.Equal(new[] { "Base.pack", "a.pack" }, MountedNames(fileSystem));
            Assert.Empty(fileSystem.Diagnostics);
            Assert.Equal("from a", ReadText(fileSystem, "SHARED.TXT"));
        });
    }

    [Theory]
    [InlineData("..\\x.txt")]
    [InlineData("..\\..\\x.txt")]
    [InlineData("a\\..\\x.txt")]
    public void TraversalRequestsReturnNull(string request)
    {
        WithTempDirectory(directory =>
        {
            WritePack(directory, "x.pack", ReleaseType, NoReferences, "x.txt", "x");

            using var fileSystem = new PackFileSystem(directory);

            Assert.Null(fileSystem.GetFile(request));
        });
    }

    private static void WritePack(string directory, string name, uint typeWord, IReadOnlyList<string> references, string path, string content)
    {
        var bytes = Pfh0PackBuilder.Build(
            typeWord,
            references,
            new[] { Pfh0PackBuilder.File(path, Encoding.UTF8.GetBytes(content)) });
        File.WriteAllBytes(Path.Combine(directory, name), bytes);
    }

    private static string[] MountedNames(PackFileSystem fileSystem)
    {
        return fileSystem.Packs.Select(pack => Path.GetFileName(pack.Path)).ToArray();
    }

    private static string ReadText(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WithTempDirectory(Action<string> action)
    {
        var directory = Pfh0PackBuilder.CreateTempDirectory();
        try
        {
            action(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
