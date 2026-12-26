using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class Pfh5PackFileSystemTests
{
    private const uint BootTimestamped = 0x40;
    private const uint ReleaseRaw = 0x01;
    private const uint ShaderTimestamped = 0x41;

    [Fact]
    public void TypeOrderBeatsFileNameOrder()
    {
        WithTempDirectory(directory =>
        {
            // The boot pack sorts last by name; type order still lets the release pack win.
            using var fileSystem = MountPacks(
                directory,
                ("zz_boot.pack", BootTimestamped, "shared.txt", "boot"),
                ("a_release.pack", ReleaseRaw, "shared.txt", "release"));

            Assert.Equal("release", ReadText(fileSystem, "shared.txt"));
        });
    }

    [Fact]
    public void ShaderPackSharesReleaseBaseAndLoadsByName()
    {
        WithTempDirectory(directory =>
        {
            // Both packs have base type release; the shader pack is later by name and overrides.
            using var fileSystem = MountPacks(
                directory,
                ("a_release.pack", ReleaseRaw, "shared.txt", "release"),
                ("b_shaders.pack", ShaderTimestamped, "shared.txt", "shaders"));

            Assert.Equal("shaders", ReadText(fileSystem, "shared.txt"));
        });
    }

    [Fact]
    public void WithinBaseTypeLaterNamePackOverrides()
    {
        WithTempDirectory(directory =>
        {
            using var fileSystem = MountPacks(
                directory,
                ("models2.pack", ReleaseRaw, "shared.txt", "models2"),
                ("models.pack", ReleaseRaw, "shared.txt", "models"));

            Assert.Equal("models2", ReadText(fileSystem, "shared.txt"));
        });
    }

    [Fact]
    public void NameOrderIsCaseInsensitive()
    {
        WithTempDirectory(directory =>
        {
            // Ordinal order would place 'B.pack' first ('B' < 'a'); case-insensitive order places it last.
            using var fileSystem = MountPacks(
                directory,
                ("a.pack", ReleaseRaw, "shared.txt", "a"),
                ("B.pack", ReleaseRaw, "shared.txt", "b"));

            Assert.Equal("b", ReadText(fileSystem, "shared.txt"));
        });
    }

    [Fact]
    public void LookupIsCaseInsensitiveAndAcceptsBothSeparators()
    {
        WithTempDirectory(directory =>
        {
            using var fileSystem = MountPacks(
                directory,
                ("data.pack", ReleaseRaw, @"Units\Sub\Thing.TXT", "thing"));

            var entry = fileSystem.GetFile("units/sub/thing.txt");
            Assert.NotNull(entry);
            Assert.NotNull(fileSystem.GetFile(@"UNITS\SUB\THING.TXT"));
            Assert.NotNull(fileSystem.GetFile(@"units/Sub\thing.txt"));
            Assert.Null(fileSystem.GetFile(@"units\sub\missing.txt"));
            Assert.Equal(FileSystem.NormalizeFilePath(@"Units\Sub\Thing.TXT"), entry!.FilePath);
            Assert.Equal((uint)Encoding.UTF8.GetByteCount("thing"), entry.Length);
        });
    }

    [Fact]
    public void TimestampedPacksMountAndOpenThroughFileSystem()
    {
        WithTempDirectory(directory =>
        {
            File.WriteAllBytes(
                Path.Combine(directory, "boot.pack"),
                Pfh5PackBuilder.Build(
                    BootTimestamped,
                    new[] { new Pfh5PackBuilder.Entry(@"boot\start.txt", Encoding.UTF8.GetBytes("boot-data"), Timestamp: 11) },
                    timestamp: 3));
            File.WriteAllBytes(
                Path.Combine(directory, "shaders.pack"),
                Pfh5PackBuilder.Build(
                    ShaderTimestamped,
                    new[]
                    {
                        new Pfh5PackBuilder.Entry(@"shaders\one.txt", Encoding.UTF8.GetBytes("first"), Timestamp: 22),
                        new Pfh5PackBuilder.Entry(@"shaders\two.txt", Encoding.UTF8.GetBytes("second"), Timestamp: 33),
                    }));

            using var fileSystem = new PackFileSystem(directory);

            Assert.Equal("boot-data", ReadText(fileSystem, "BOOT/START.TXT"));
            Assert.Equal("second", ReadText(fileSystem, "shaders/two.txt"));
            Assert.Equal(new[] { "one.txt", "two.txt" }, SortedNames(fileSystem.GetFilesInDirectory("shaders", "*.txt")));
        });
    }

    [Fact]
    public void DirectoryEnumerationHonorsPatternAndDepth()
    {
        WithTempDirectory(directory =>
        {
            using var fileSystem = MountPacks(
                directory,
                ("data.pack", ReleaseRaw, @"a\one.dat", "1"),
                ("extra.pack", ReleaseRaw, @"a\two.txt", "2"),
                ("more.pack", ReleaseRaw, @"a\sub\three.dat", "3"));

            Assert.Equal(new[] { "one.dat" }, Names(fileSystem.GetFilesInDirectory("A", "*.dat")));
            Assert.Equal(new[] { "one.dat", "three.dat" }, SortedNames(fileSystem.GetFilesInDirectory("A", "*.dat", SearchOption.AllDirectories)));
            Assert.Equal(new[] { "one.dat", "two.txt" }, SortedNames(fileSystem.GetFilesInDirectory("a", "*")));
            Assert.Empty(fileSystem.GetFilesInDirectory("missing"));
        });
    }

    private static PackFileSystem MountPacks(string directory, params (string Name, uint Type, string Path, string Content)[] packs)
    {
        foreach (var pack in packs)
        {
            var bytes = Pfh5PackBuilder.Build(
                pack.Type,
                new[] { Pfh5PackBuilder.Raw(pack.Path, Encoding.UTF8.GetBytes(pack.Content)) });
            File.WriteAllBytes(Path.Combine(directory, pack.Name), bytes);
        }

        return new PackFileSystem(directory);
    }

    private static string ReadText(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        return ReadAllText(stream);
    }

    private static string ReadAllText(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string[] Names(IEnumerable<FileSystemEntry> entries)
    {
        return entries.Select(entry => Path.GetFileName(entry.FilePath)).ToArray();
    }

    private static string[] SortedNames(IEnumerable<FileSystemEntry> entries)
    {
        return Names(entries).OrderBy(name => name, StringComparer.Ordinal).ToArray();
    }

    private static void WithTempDirectory(Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "panopticon-pfh5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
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
