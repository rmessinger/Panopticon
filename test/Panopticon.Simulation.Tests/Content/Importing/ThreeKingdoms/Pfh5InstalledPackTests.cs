using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Reads the installed THREE KINGDOMS packs read-only. Interactive: requires THREE_KINGDOMS_PATH
/// pointing at the install root that holds data. Tests skip at discovery when it is unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Pfh5InstalledPackTests
{
    private const int ExpectedPackCount = 38;
    private const uint EncryptedFlags = 0x90;

    private static readonly (string Name, int Files)[] NamedCensus =
    {
        ("data.pack", 44200),
        ("fast.pack", 9749),
        ("variants.pack", 16357),
        ("variants_dds.pack", 5473),
        ("models.pack", 2912),
        ("models2.pack", 7027),
        ("database.pack", 1503),
    };

    private static readonly byte[] TableMagicLittle = { 0xFD, 0xFE, 0xFC, 0xFF };
    private static readonly byte[] TableMagicBig = { 0xFC, 0xFD, 0xFE, 0xFF };

    private readonly ITestOutputHelper _output;

    public Pfh5InstalledPackTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    public void EveryPackParsesWithMeasuredCensus()
    {
        var dataDirectory = ThreeKingdomsInstall.GetDataDirectory();
        var packPaths = Directory.EnumerateFiles(dataDirectory)
            .Where(path => path.EndsWith(".pack", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(ExpectedPackCount, packPaths.Length);

        var fileCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in packPaths)
        {
            var name = Path.GetFileName(path);
            using var stream = File.OpenRead(path);
            var pack = PackFile.Read(stream, path);

            Assert.Equal(PackVariant.Pfh5, pack.Variant);
            Assert.Empty(pack.References);
            Assert.Equal(0u, pack.TypeWord & EncryptedFlags);
            Assert.Equal((ulong)stream.Length, pack.FileLength);
            Assert.All(pack.Entries, entry => Assert.False(entry.IsCompressed));
            Assert.All(pack.Entries, entry => Assert.Equal(entry.UncompressedSize, entry.StoredSize));
            if (pack.HasEntryTimestamps)
            {
                Assert.All(pack.Entries, entry => Assert.NotNull(entry.Timestamp));
            }

            AssertPayloadsContiguous(pack);
            fileCounts[name] = pack.Entries.Count;
            _output.WriteLine($"{name}: type 0x{pack.TypeWord:X2} files {pack.Entries.Count} index end {pack.IndexEnd} bytes");
        }

        foreach (var (name, files) in NamedCensus)
        {
            Assert.Equal(files, fileCounts[name]);
        }
    }

    [ThreeKingdomsFact]
    public void RepresentativeEntriesFromDifferentPacksOpenWithValidLengths()
    {
        var dataDirectory = ThreeKingdomsInstall.GetDataDirectory();

        WithPack(dataDirectory, "data.pack", pack =>
        {
            var clip = FindFirst(pack, entry => entry.Path.StartsWith(@"animations\", StringComparison.OrdinalIgnoreCase)
                && entry.Path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase));
            Assert.NotEmpty(ReadEntry(clip));
            _output.WriteLine($"data.pack: {clip.Path} {clip.UncompressedSize} bytes");
        });

        WithPack(dataDirectory, "fast.pack", pack =>
        {
            var model = FindFirst(pack, entry => HasPrefix(entry, "RMV2"u8));
            Assert.StartsWith("RMV2", Text(ReadEntry(model)));
            _output.WriteLine($"fast.pack: {model.Path} {model.UncompressedSize} bytes");
        });

        WithPack(dataDirectory, "variants.pack", pack =>
        {
            var model = FindFirst(pack, entry => HasPrefix(entry, "RMV2"u8));
            Assert.StartsWith("RMV2", Text(ReadEntry(model)));
            _output.WriteLine($"variants.pack: {model.Path} {model.UncompressedSize} bytes");
        });

        WithPack(dataDirectory, "variants_dds.pack", pack =>
        {
            var texture = FindFirst(pack, entry => HasPrefix(entry, "DDS "u8));
            Assert.StartsWith("DDS ", Text(ReadEntry(texture)));
            _output.WriteLine($"variants_dds.pack: {texture.Path} {texture.UncompressedSize} bytes");
        });

        WithPack(dataDirectory, "models.pack", pack =>
        {
            var entry = FindFirst(pack, _ => true);
            Assert.Equal(entry.UncompressedSize, (uint)ReadEntry(entry).Length);
            _output.WriteLine($"models.pack: {entry.Path} {entry.UncompressedSize} bytes");
        });

        WithPack(dataDirectory, "models2.pack", pack =>
        {
            var entry = FindFirst(pack, _ => true);
            Assert.Equal(entry.UncompressedSize, (uint)ReadEntry(entry).Length);
            _output.WriteLine($"models2.pack: {entry.Path} {entry.UncompressedSize} bytes");
        });

        WithPack(dataDirectory, "boot.pack", pack =>
        {
            var entry = FindFirst(pack, candidate => candidate.Timestamp.HasValue);
            Assert.Equal(entry.UncompressedSize, (uint)ReadEntry(entry).Length);
            _output.WriteLine($"boot.pack: {entry.Path} timestamp {entry.Timestamp} {entry.UncompressedSize} bytes");
        });

        WithPack(dataDirectory, "database.pack", pack =>
        {
            var table = FindFirst(pack, entry => entry.Path.EndsWith("data__", StringComparison.OrdinalIgnoreCase)
                && (HasPrefix(entry, TableMagicLittle) || HasPrefix(entry, TableMagicBig)));
            Assert.Equal(table.UncompressedSize, (uint)ReadEntry(table).Length);
            _output.WriteLine($"database.pack: {table.Path} {table.UncompressedSize} bytes");
        });
    }

    [ThreeKingdomsFact]
    public void PackFileSystemResolvesInstalledEntryCaseInsensitively()
    {
        var dataDirectory = ThreeKingdomsInstall.GetDataDirectory();
        using var fileSystem = new PackFileSystem(dataDirectory);

        var fastPath = Path.Combine(dataDirectory, "fast.pack");
        using var stream = File.OpenRead(fastPath);
        var model = FindFirst(PackFile.Read(stream, fastPath), entry => HasPrefix(entry, "RMV2"u8));

        var lookup = fileSystem.GetFile(model.Path.ToUpperInvariant().Replace('\\', '/'));
        Assert.NotNull(lookup);
        using var opened = lookup!.Open();
        Assert.Equal((long)lookup.Length, opened.Length);
        _output.WriteLine($"filesystem: {lookup.FilePath} {lookup.Length} bytes");
    }

    private static void AssertPayloadsContiguous(PackFile pack)
    {
        var ordered = pack.Entries.OrderBy(entry => entry.Offset).ToArray();
        if (ordered.Length == 0)
        {
            return;
        }

        Assert.Equal(pack.IndexEnd, ordered[0].Offset);
        for (var i = 1; i < ordered.Length; i++)
        {
            Assert.Equal(ordered[i - 1].Offset + ordered[i - 1].StoredSize, ordered[i].Offset);
        }

        Assert.Equal(pack.FileLength, ordered[^1].Offset + ordered[^1].StoredSize);
    }

    private static void WithPack(string dataDirectory, string name, Action<PackFile> action)
    {
        var path = Path.Combine(dataDirectory, name);
        using var stream = File.OpenRead(path);
        action(PackFile.Read(stream, path));
    }

    private static PackEntry FindFirst(PackFile pack, Func<PackEntry, bool> predicate)
    {
        var entry = pack.Entries.FirstOrDefault(predicate);
        Assert.NotNull(entry);
        return entry!;
    }

    private static bool HasPrefix(PackEntry entry, ReadOnlySpan<byte> prefix)
    {
        using var stream = entry.Open();
        if (stream.Length < prefix.Length)
        {
            return false;
        }

        var buffer = new byte[prefix.Length];
        stream.ReadExactly(buffer, 0, buffer.Length);
        return buffer.AsSpan().SequenceEqual(prefix);
    }

    private static byte[] ReadEntry(PackEntry entry)
    {
        using var stream = entry.Open();
        Assert.Equal((long)entry.UncompressedSize, stream.Length);

        var buffer = new byte[stream.Length];
        stream.ReadExactly(buffer, 0, buffer.Length);
        Assert.Equal(-1, stream.ReadByte());
        return buffer;
    }

    private static string Text(byte[] bytes)
    {
        return System.Text.Encoding.ASCII.GetString(bytes, 0, Math.Min(4, bytes.Length));
    }
}
