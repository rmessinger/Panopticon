using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Data;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Data.WarBuilder;

[Trait("Category", "Interactive")]
[Collection("Rise of Legends install")]
public sealed class WarBuilderArchiveInstalledTests
{
    private static readonly string[] UnsupportedArchives =
    [
        "BIGS/game_constants.big", "BIGS/game_eye_candy_dish.big", "BIGS/gametextablemgr.big",
        "BIGS/soundinfo.big", "BIGS/ui_render_manager.big", "BIGS/patch8/game_constants.big",
        "BIGS/patch8/gametextablemgr.big", "BIGS/patch8/ui_render_manager.big",
        "BIGS/patches/patch1/game_constants.big", "BIGS/patches/patch7/game_constants.big",
        "BIGS/patches/patch4/strings.big", "BIGS/patches/patch5/multiplayer_data.big",
        "BIGS/patches/patch5/strings.big", "BIGS/patches/patch6/multiplayer_data.big",
        "BIGS/patches/patch6/strings.big",
    ];

    private readonly ITestOutputHelper _output;

    public WarBuilderArchiveInstalledTests(ITestOutputHelper output) => _output = output;

    [WarBuilderRiseOfLegendsFact]
    public void EnvironmentLocatorResolvesConfiguredRiseOfLegendsRoot()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        var installation = Assert.Single(new EnvironmentInstallationLocator()
            .FindInstallations(RiseOfLegendsDefinition.Instance));
        Assert.Same(RiseOfLegendsDefinition.Instance, installation.Game);
        Assert.Equal(root, installation.Path);
        Assert.True(RiseOfLegendsDefinition.Instance.Probe(root));
    }

    [WarBuilderRiseOfLegendsFact]
    public void InstalledArchiveStatusCensusClassifiesEveryArchive()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        var physical = EnumerateArchives(root);
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        Assert.Equal(92, physical.Length);
        Assert.Equal(physical.Length, fileSystem.ArchiveResults.Count);

        var results = fileSystem.ArchiveResults.ToDictionary(
            result => Relative(root, result.ArchivePath), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(physical.Length, results.Count);
        foreach (var path in physical)
        {
            var relative = Relative(root, path);
            Assert.True(results.TryGetValue(relative, out var result), $"Missing archive result for {relative}.");
            Assert.NotNull(result);
            Assert.False(string.IsNullOrWhiteSpace(result.Reason));
            _output.WriteLine($"ARCHIVE {result.Status} {relative} bytes={new FileInfo(path).Length} reason={result.Reason}");
        }

        var unsupported = results.Where(pair => pair.Value.Status == WarBuilderArchiveStatus.Unsupported)
            .Select(pair => pair.Key).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        Assert.Equal(77, results.Count(pair => pair.Value.Status == WarBuilderArchiveStatus.Readable));
        Assert.Equal(15, unsupported.Length);
        Assert.Equal(0, results.Count(pair => pair.Value.Status == WarBuilderArchiveStatus.Failed));
        Assert.Equal(UnsupportedArchives.OrderBy(path => path, StringComparer.Ordinal), unsupported);
        Assert.All(unsupported, path => Assert.False(string.IsNullOrWhiteSpace(results[path].Reason)));

        var folders = physical.Select(path => Relative(root, path))
            .GroupBy(path => Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "", StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            _output.WriteLine($"FOLDER {folder.Key}: {folder.Count()} archives");
        }

        Assert.Equal(46, results.Keys.Count(path => Path.GetDirectoryName(path)?.Replace('\\', '/') == "BIGS"));
        _output.WriteLine("CLASSIFICATION observed 77 readable, 15 unsupported, 0 failed; historical baseline 83/9/0 (deviation).");
    }

    [WarBuilderRiseOfLegendsFact]
    public void InstalledPhysicalAndUniqueExtensionCensusMatchesMeasuredCorpus()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        var physical = EnumerateArchives(root);
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var physicalCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var uniquePathAndTag = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entryCount = 0;
        foreach (var archivePath in physical)
        {
            var archive = new WarBuilderArchive(archivePath);
            if (archive.Result.Status != WarBuilderArchiveStatus.Readable)
            {
                Assert.Empty(archive.Entries);
                continue;
            }

            Assert.NotEmpty(archive.Entries);
            foreach (var entry in archive.Entries)
            {
                entryCount++;
                var extension = Path.GetExtension(entry.FullName);
                physicalCounts[extension] = physicalCounts.GetValueOrDefault(extension) + 1;
                uniquePathAndTag.Add(entry.FullName + "\0" + entry.Tag);
            }
        }

        var unique = fileSystem.GetFilesInDirectory(string.Empty, "*", SearchOption.AllDirectories).ToArray();
        var uniqueCounts = unique.GroupBy(entry => Path.GetExtension(entry.FilePath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var uniqueXmlPairs = uniquePathAndTag.Where(pair =>
                Path.GetExtension(pair[..pair.IndexOf('\0')]).Equals(".xml", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var uniqueBxmlPairs = uniqueXmlPairs.Count(pair => pair[(pair.IndexOf('\0') + 1)..].Equals("bxml", StringComparison.OrdinalIgnoreCase));
        _output.WriteLine($"ARCHIVE ENTRIES physical={entryCount} unique-resolved={unique.Length} unique-path-tag={uniquePathAndTag.Count}");
        PrintCounts("PHYSICAL", physicalCounts);
        PrintCounts("UNIQUE RESOLVED", uniqueCounts);
        _output.WriteLine($"XML path/tag pairs={uniqueXmlPairs.Length}; bxml={uniqueBxmlPairs}; non-bxml={uniqueXmlPairs.Length - uniqueBxmlPairs}");

        Assert.Equal(20199, entryCount);
        Assert.Equal(10077, unique.Length);
        Assert.Equal(786, Count(physicalCounts, ".bh3"));
        Assert.Equal(1928, Count(physicalCounts, ".bha"));
        Assert.Equal(4054, Count(physicalCounts, ".tga"));
        Assert.Equal(1321, Count(physicalCounts, ".pfb"));
        Assert.Equal(11270, Count(physicalCounts, ".xml"));
        Assert.Equal(783, Count(uniqueCounts, ".bh3"));
        Assert.Equal(1927, Count(uniqueCounts, ".bha"));
        Assert.Equal(3771, Count(uniqueCounts, ".tga"));
        Assert.Equal(1321, Count(uniqueCounts, ".pfb"));
        Assert.Equal(1903, Count(uniqueCounts, ".xml"));
        Assert.Equal(234, Count(uniqueCounts, ".fxo"));
        Assert.Equal(128, Count(uniqueCounts, ".bhs"));
        Assert.Equal(10, Count(uniqueCounts, ".dds"));
        Assert.Equal(3385, uniqueXmlPairs.Length);
        Assert.Equal(1483, uniqueBxmlPairs);
        Assert.Equal(1902, uniqueXmlPairs.Length - uniqueBxmlPairs);
        _output.WriteLine("DEVIATION historical unique .xml=3359, observed unique XML path/tag pairs=3385; bxml remains 1483. Engineer physical .xml count reported 11657, current extension scan measures 11270.");
    }

    [WarBuilderRiseOfLegendsFact]
    public void InstalledLooseManifestDataArtAndPatchCensusMatchesMeasurements()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var disk = WarBuilderRiseOfLegendsInstall.CreateDiskFileSystem();
        foreach (var name in new[] { "bigmanifest.xml", "bigmanifest.bxml" })
        {
            var path = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Single(candidate => Path.GetFileName(candidate).Equals(name, StringComparison.OrdinalIgnoreCase));
            var size = new FileInfo(path).Length;
            _output.WriteLine($"MANIFEST {Relative(root, path)} bytes={size}");
            Assert.Equal(name.EndsWith(".xml", StringComparison.Ordinal) ? 23141 : 29532, size);
        }

        foreach (var folderName in new[] { "Data", "art", "patches" })
        {
            var folder = Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly)
                .Single(path => Path.GetFileName(path).Equals(folderName, StringComparison.OrdinalIgnoreCase));
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToArray();
            _output.WriteLine($"LOOSE {folderName}: {files.Length} files; " + string.Join(", ", files
                .GroupBy(path => Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => $"{group.Key}={group.Count()}")));
            if (folderName.Equals("art", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var path in files.Where(path => new[] { ".bh3", ".bha", ".tga" }
                    .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).OrderBy(path => path, StringComparer.Ordinal))
                {
                    _output.WriteLine($"LOOSE ART {Relative(root, path)} bytes={new FileInfo(path).Length}");
                }

                Assert.Equal(114, files.Length);
                var looseBh3 = files.Count(path => Path.GetExtension(path).Equals(".bh3", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(21, looseBh3);
                Assert.Equal(0, files.Count(path => Path.GetExtension(path).Equals(".bha", StringComparison.OrdinalIgnoreCase)));
                Assert.Equal(9, files.Count(path => Path.GetExtension(path).Equals(".tga", StringComparison.OrdinalIgnoreCase)));
                Assert.Equal(files.Length, disk.GetFilesInDirectory("art", "*", SearchOption.AllDirectories).Count());
            }
        }

        _output.WriteLine("DEVIATION current top-level BIGS=46 vs earlier 48; loose art BH3/BHA/TGA=21/0/9 vs earlier 21/0/11. Prior census context reported 1 BH3; recursive current disk scan measures 21.");
    }

    private static string[] EnumerateArchives(string root)
    {
        var bigs = Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly)
            .Single(path => Path.GetFileName(path).Equals("BIGS", StringComparison.OrdinalIgnoreCase));
        return Directory.EnumerateFiles(bigs, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).Equals(".big", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => Relative(root, path), StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => Relative(root, path), StringComparer.Ordinal).ToArray();
    }

    private static string Relative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    private static int Count(Dictionary<string, int> counts, string extension) => counts.GetValueOrDefault(extension);

    private void PrintCounts(string name, Dictionary<string, int> counts)
    {
        _output.WriteLine($"{name} EXTENSIONS:");
        foreach (var (extension, count) in counts.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            _output.WriteLine($"  {extension}: {count}");
        }
    }
}
