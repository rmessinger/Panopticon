using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

public sealed class PackFileSystemTests
{
    private const uint BootRaw = 0x00;
    private const uint ReleaseRaw = 0x01;
    private const uint PatchRaw = 0x02;
    private const uint ModRaw = 0x03;
    private const uint MovieRaw = 0x04;
    private const uint ReleaseCompressed = 0x21;

    [Fact]
    public void TypeOrderBeatsFileNameOrder()
    {
        WithTempDirectory(directory =>
        {
            // The boot pack sorts last by name; type order still lets the release pack win.
            using var fileSystem = MountPacks(
                directory,
                ("zz_boot.pack", BootRaw, "shared.txt", "boot"),
                ("a_release.pack", ReleaseRaw, "shared.txt", "release"));

            Assert.Equal("release", ReadText(fileSystem, "shared.txt"));
        });
    }

    [Fact]
    public void TypeOrderIsAscendingAcrossAllBaseTypes()
    {
        WithTempDirectory(directory =>
        {
            // Names are reversed relative to type, so name order alone would pick boot.
            using var fileSystem = MountPacks(
                directory,
                ("z_boot.pack", BootRaw, "shared.txt", "boot"),
                ("y_release.pack", ReleaseRaw, "shared.txt", "release"),
                ("x_patch.pack", PatchRaw, "shared.txt", "patch"),
                ("w_mod.pack", ModRaw, "shared.txt", "mod"),
                ("v_movie.pack", MovieRaw, "shared.txt", "movie"));

            Assert.Equal("movie", ReadText(fileSystem, "shared.txt"));
        });
    }

    [Fact]
    public void WithinTypeLaterNamePackOverrides()
    {
        WithTempDirectory(directory =>
        {
            using var fileSystem = MountPacks(
                directory,
                ("models2.pack", ReleaseCompressed, "shared.txt", "models2"),
                ("models.pack", ReleaseCompressed, "shared.txt", "models"));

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
    public void CaseOnlyNameDifferenceUsesOrdinalTieBreaker()
    {
        WithTempDirectory(directory =>
        {
            // Equal case-insensitively; ordinal puts 'X.pack' before 'x.pack', so 'x.pack' loads last.
            using var fileSystem = MountPacks(
                directory,
                ("X.pack", ReleaseRaw, "shared.txt", "upper"),
                ("x.pack", ReleaseRaw, "shared.txt", "lower"));

            Assert.Equal("lower", ReadText(fileSystem, "shared.txt"));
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
            Assert.Equal(new[] { "one.dat", "three.dat" }, SortedNames(fileSystem.GetFilesInDirectory("a", "*.dat", SearchOption.AllDirectories)));
            Assert.Equal(new[] { "one.dat", "two.txt" }, SortedNames(fileSystem.GetFilesInDirectory("a", "*")));
            Assert.Empty(fileSystem.GetFilesInDirectory("missing"));
        });
    }

    [Fact]
    public void LengthIsUncompressedSizeAndOpenIsLazy()
    {
        WithTempDirectory(directory =>
        {
            var malformed = new SyntheticPackBuilder.Entry("bad.bin", new byte[] { 0x10, (byte)'a', 0x05, 0x00 }, 8);
            File.WriteAllBytes(
                Path.Combine(directory, "lazy.pack"),
                SyntheticPackBuilder.Build(ReleaseCompressed, new[] { malformed }));

            using var fileSystem = new PackFileSystem(directory);

            var entry = fileSystem.GetFile("bad.bin");
            Assert.NotNull(entry);
            Assert.Equal(8u, entry!.Length);
            Assert.Throws<InvalidDataException>(() => entry.Open());
        });
    }

    [Fact]
    public void CompressedEntryDecodesThroughFileSystem()
    {
        WithTempDirectory(directory =>
        {
            var payload = Encoding.ASCII.GetBytes("hello from a compressed pack entry");
            File.WriteAllBytes(
                Path.Combine(directory, "packed.pack"),
                SyntheticPackBuilder.Build(ReleaseCompressed, new[] { SyntheticPackBuilder.Lz4Literals(@"text\hello.txt", payload) }));

            using var fileSystem = new PackFileSystem(directory);

            var entry = fileSystem.GetFile(@"TEXT/HELLO.TXT");
            Assert.NotNull(entry);
            Assert.Equal((uint)payload.Length, entry!.Length);
            using var stream = entry.Open();
            Assert.Equal((long)payload.Length, stream.Length);
            Assert.Equal("hello from a compressed pack entry", ReadAllText(stream));
        });
    }

    [Fact]
    public void MountsOnlyPackFilesDirectlyUnderDataDirectory()
    {
        WithTempDirectory(directory =>
        {
            var nested = Directory.CreateDirectory(Path.Combine(directory, "nested"));
            File.WriteAllBytes(
                Path.Combine(nested.FullName, "hidden.pack"),
                SyntheticPackBuilder.Build(ReleaseRaw, new[] { SyntheticPackBuilder.Raw("hidden.txt", new byte[] { 1 }) }));
            File.WriteAllText(Path.Combine(directory, "readme.txt"), "not a pack");
            File.WriteAllBytes(
                Path.Combine(directory, "visible.pack"),
                SyntheticPackBuilder.Build(ReleaseRaw, new[] { SyntheticPackBuilder.Raw("visible.txt", new byte[] { 2 }) }));

            using var fileSystem = new PackFileSystem(directory);

            Assert.Null(fileSystem.GetFile("hidden.txt"));
            Assert.NotNull(fileSystem.GetFile("visible.txt"));
        });
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        WithTempDirectory(directory =>
        {
            var fileSystem = MountPacks(directory, ("data.pack", ReleaseRaw, "a.txt", "a"));

            fileSystem.Dispose();
            fileSystem.Dispose();
        });
    }

    private static PackFileSystem MountPacks(string directory, params (string Name, uint Type, string Path, string Content)[] packs)
    {
        foreach (var pack in packs)
        {
            var bytes = SyntheticPackBuilder.Build(
                pack.Type,
                new[] { SyntheticPackBuilder.Raw(pack.Path, Encoding.UTF8.GetBytes(pack.Content)) });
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
        var directory = SyntheticPackBuilder.CreateTempDirectory();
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
