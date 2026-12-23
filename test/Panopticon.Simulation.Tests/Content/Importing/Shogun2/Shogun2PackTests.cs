using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Reads the installed SHOGUN 2 packs. Interactive: requires SHOGUN2_PATH pointing at the install
/// root that holds data. Tests skip at discovery when it is unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2PackTests
{
    private const int ExpectedCompressedTotal = 76254;

    private static readonly (string Name, uint TypeWord, int Files, int Compressed)[] Census =
    {
        ("audio.pack", 0x01, 32288, 0),
        ("boot.pack", 0x40, 59, 0),
        ("bp_orig.pack", 0x01, 26, 0),
        ("campaign_streaming.pack", 0x01, 28, 0),
        ("data.pack", 0x21, 24802, 24793),
        ("data_fots.pack", 0x01, 22024, 0),
        ("local_global.pack", 0x01, 154, 0),
        ("models.pack", 0x21, 10654, 10646),
        ("models2.pack", 0x21, 4731, 4731),
        ("movies.pack", 0x04, 528, 0),
        ("movies2.pack", 0x04, 138, 0),
        ("movies_fots.pack", 0x04, 31, 0),
        ("shaders.pack", 0x41, 786, 0),
        ("terrain.pack", 0x21, 36085, 36084),
        ("web_content.pack", 0x01, 25772, 0),
    };

    private readonly ITestOutputHelper _output;

    public Shogun2PackTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void InstalledPacksMatchMeasuredCensusAndIndexBoundaries()
    {
        var dataDirectory = Shogun2Install.GetDataDirectory();
        var packFiles = Directory.GetFiles(dataDirectory, "*.pack").Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Assert.Equal(Census.Length, packFiles.Length);

        var compressedTotal = 0;
        foreach (var (name, typeWord, files, compressed) in Census)
        {
            var path = Path.Combine(dataDirectory, name);
            using var stream = File.OpenRead(path);
            var header = new byte[32];
            stream.ReadExactly(header, 0, header.Length);
            var referenceCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
            var referenceSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
            var indexSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));

            var pack = PackFile.Read(stream, path);

            Assert.Equal(PackVariant.Pfhs, pack.Variant);
            Assert.Equal(typeWord, pack.TypeWord);
            Assert.Equal(0u, referenceCount);
            Assert.Empty(pack.References);
            Assert.Equal(files, pack.Entries.Count);
            Assert.Equal(compressed, pack.Entries.Count(entry => entry.IsCompressed));
            Assert.Equal((ulong)(32 + referenceSize + indexSize), pack.IndexEnd);
            Assert.Equal((ulong)stream.Length, pack.FileLength);
            Assert.All(pack.Entries, entry => Assert.Equal(0UL, entry.Offset % 16));

            var finalEntry = pack.Entries.MaxBy(entry => entry.Offset)!;
            Assert.Equal((ulong)stream.Length, finalEntry.Offset + finalEntry.StoredSize);

            compressedTotal += compressed;
            _output.WriteLine($"{name}: type 0x{typeWord:X} files {pack.Entries.Count} compressed {pack.Entries.Count(entry => entry.IsCompressed)} index end {pack.IndexEnd} bytes");
        }

        Assert.Equal(ExpectedCompressedTotal, compressedTotal);
    }

    [Shogun2Fact]
    public void EveryCompressedEntryDecodesToItsRecordedSize()
    {
        var dataDirectory = Shogun2Install.GetDataDirectory();
        var totalStopwatch = Stopwatch.StartNew();
        long totalDecodedBytes = 0;
        var totalEntries = 0;

        foreach (var (name, _, _, _) in Census)
        {
            var path = Path.Combine(dataDirectory, name);
            using var stream = File.OpenRead(path);
            var pack = PackFile.Read(stream, path);

            var stopwatch = Stopwatch.StartNew();
            var packEntries = 0;
            long packDecodedBytes = 0;
            foreach (var entry in pack.Entries.Where(entry => entry.IsCompressed))
            {
                using var entryStream = entry.Open();
                Assert.Equal((long)entry.UncompressedSize, entryStream.Length);

                var buffer = new byte[entryStream.Length];
                entryStream.ReadExactly(buffer, 0, buffer.Length);
                Assert.Equal(-1, entryStream.ReadByte());

                packEntries++;
                packDecodedBytes += buffer.Length;
            }

            stopwatch.Stop();
            totalEntries += packEntries;
            totalDecodedBytes += packDecodedBytes;
            _output.WriteLine($"{name}: decoded {packEntries} compressed entries, {packDecodedBytes} bytes in {stopwatch.Elapsed.TotalSeconds:F2}s");
        }

        totalStopwatch.Stop();
        _output.WriteLine($"total: decoded {totalEntries} compressed entries, {totalDecodedBytes} bytes in {totalStopwatch.Elapsed.TotalSeconds:F2}s");
        Assert.Equal(ExpectedCompressedTotal, totalEntries);
    }

    [Shogun2Fact]
    public void ProofEntriesHaveVariantSignatures()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();

        AssertSignedEntry(fileSystem, @"variantmodels\units\ashigaru_inf_yari_ashigaru.soldier.unit_variant", "VRNT");
        AssertSignedEntry(fileSystem, @"variantmodels\unitparts\japan\heads\ashigaru\mesh.variant_part_mesh", "VMPF");
    }

    [Shogun2Fact]
    public void LookupIsCaseInsensitiveAndSlashNormalized()
    {
        using var fileSystem = Shogun2Install.CreateFileSystem();

        var canonical = fileSystem.GetFile(@"variantmodels\units\ashigaru_inf_yari_ashigaru.soldier.unit_variant");
        Assert.NotNull(canonical);

        var upperBackslash = fileSystem.GetFile(@"VARIANTMODELS\UNITS\ASHIGARU_INF_YARI_ASHIGARU.SOLDIER.UNIT_VARIANT");
        var mixedSlash = fileSystem.GetFile("VariantModels/Units/ashigaru_inf_yari_ashigaru.soldier.unit_variant");

        Assert.NotNull(upperBackslash);
        Assert.NotNull(mixedSlash);
        Assert.Equal(canonical!.FilePath, upperBackslash!.FilePath);
        Assert.Equal(canonical.FilePath, mixedSlash!.FilePath);
        Assert.Equal(canonical.Length, upperBackslash.Length);
        Assert.Equal(canonical.Length, mixedSlash.Length);

        var listed = fileSystem.GetFilesInDirectory(@"variantmodels/units", "ashigaru_inf_yari_ashigaru*").Select(entry => entry.FilePath).ToArray();
        Assert.Contains(canonical.FilePath, listed);
        _output.WriteLine($"variantmodels/units listing for the soldier prefix: {listed.Length} entries");
    }

    private void AssertSignedEntry(PackFileSystem fileSystem, string path, string signature)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        Assert.True(entry!.Length > 0, $"{path} has zero length.");

        using var stream = entry.Open();
        Assert.Equal((long)entry.Length, stream.Length);

        var buffer = new byte[entry.Length];
        stream.ReadExactly(buffer, 0, buffer.Length);
        Assert.Equal(-1, stream.ReadByte());
        Assert.Equal(signature, Encoding.ASCII.GetString(buffer, 0, 4));
        _output.WriteLine($"{path}: {signature} signature, {entry.Length} bytes");
    }
}
