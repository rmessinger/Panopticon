#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Reads installed THREE KINGDOMS .anim files read-only through the pack file system. Interactive: requires
/// THREE_KINGDOMS_PATH and skips at discovery otherwise. Writes nothing to the install.
/// </summary>
public sealed class ThreeKingdomsAnimInstalledTests
{
    private const string Male01SkeletonPath = "animations/skeletons/male01.anim";
    private const string BattleClipPath = "animations/battle/character/male01/infantry/inf_1h095dun/default/inf_1h095dun_default_01.anim";
    private const string Horse01SkeletonName = "horse01_3k.anim";
    private const uint ExpectedBattleSizeBytes = 24390;
    private const int ExpectedMale01Bones = 121;
    private const uint ExpectedMale01SizeBytes = 8330;
    private const int ExpectedHorse01Bones = 54;
    private const uint ExpectedHorse01SizeBytes = 3596;
    private const int ExpectedCensusTotal = 4677;
    private const int ExpectedV7Parsed = 4663;
    private const int ExpectedV5Rejected = 14;

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsAnimInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledSkeletonsLoadWithMeasuredBoneCounts()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());

        FileSystemEntry male01 = RequireEntry(fileSystem.GetFile(Male01SkeletonPath), Male01SkeletonPath);
        ThreeKingdomsAnimFile male = ReadEntry(male01);
        Assert.Equal(ExpectedMale01SizeBytes, male01.Length);
        Assert.Equal(ExpectedMale01Bones, male.BoneCount);
        Assert.Equal(20f, male.FramesPerSecond);

        FileSystemEntry horse01 = Assert.Single(fileSystem.GetFilesInDirectory(string.Empty, Horse01SkeletonName, SearchOption.AllDirectories));
        ThreeKingdomsAnimFile horse = ReadEntry(horse01);
        Assert.Equal(ExpectedHorse01SizeBytes, horse01.Length);
        Assert.Equal(ExpectedHorse01Bones, horse.BoneCount);

        _output.WriteLine($"anim skeletons: male01 bones={male.BoneCount} fps={male.FramesPerSecond}; {horse01.FilePath} bones={horse.BoneCount} fps={horse.FramesPerSecond}");
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledBattleClipConsumesFileExactly()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        FileSystemEntry entry = RequireEntry(fileSystem.GetFile(BattleClipPath), BattleClipPath);
        Assert.Equal(ExpectedBattleSizeBytes, entry.Length);

        // Read throws on truncation and on trailing bytes, so a successful read consumes the whole file.
        ThreeKingdomsAnimFile clip = ReadEntry(entry);

        Assert.Equal(20f, clip.FramesPerSecond);
        Assert.Equal(31, clip.FrameCount);
        Assert.Equal(1.5f, clip.DurationSeconds);
        _output.WriteLine($"anim battle clip: bones={clip.BoneCount} fps={clip.FramesPerSecond} frames={clip.FrameCount} duration={clip.DurationSeconds} bytes={entry.Length}");
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledAnimCensusClassifiesEveryRejection()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var versions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var frameRates = new SortedDictionary<float, int>();
        var rejections = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int enumerated = 0;
        int parsed = 0;
        int otherFailures = 0;

        foreach (FileSystemEntry entry in fileSystem.GetFilesInDirectory(string.Empty, "*.anim", SearchOption.AllDirectories))
        {
            enumerated++;
            try
            {
                using Stream stream = entry.Open();
                ThreeKingdomsAnimFile clip = ThreeKingdomsAnimFile.Read(stream, entry.FilePath);
                parsed++;
                versions[$"v{clip.Version}"] = versions.GetValueOrDefault($"v{clip.Version}") + 1;
                frameRates[clip.FramesPerSecond] = frameRates.GetValueOrDefault(clip.FramesPerSecond) + 1;
            }
            catch (NotSupportedException exception)
            {
                string version = Regex.Match(exception.Message, @"version (\d+)").Groups[1].Value;
                string key = $"unsupported-version:v{version}";
                rejections[key] = rejections.GetValueOrDefault(key) + 1;
                _output.WriteLine($"anim rejected: {entry.FilePath}: {exception.Message}");
            }
            catch (InvalidDataException exception)
            {
                string category = Categorize(exception.Message);
                rejections[category] = rejections.GetValueOrDefault(category) + 1;
                _output.WriteLine($"anim rejected: {entry.FilePath}: {exception.Message}");
            }
            catch (Exception exception)
            {
                otherFailures++;
                _output.WriteLine($"anim unexpected failure: {entry.FilePath}: {exception.GetType().Name}: {exception.Message}");
            }
        }

        int rejected = rejections.Values.Sum();
        _output.WriteLine(
            $"ANIM census: enumerated={enumerated}; parsedExactEof={parsed}; rejected={rejected}; " +
            $"otherUnexpected={otherFailures}; versions={FormatCounts(versions)}; " +
            $"fps={FormatCounts(frameRates)}; rejections={FormatCounts(rejections)}");

        Assert.Equal(ExpectedCensusTotal, enumerated);
        Assert.Equal(0, otherFailures);
        Assert.Equal(enumerated, parsed + rejected);
        Assert.Equal(ExpectedV7Parsed, parsed);
        Assert.Equal(ExpectedV5Rejected, rejections.GetValueOrDefault("unsupported-version:v5"));
        Assert.Equal(ExpectedV5Rejected, rejected);
        Assert.Equal(3579, frameRates.GetValueOrDefault(20f));
        Assert.Equal(648, frameRates.GetValueOrDefault(60f));
        Assert.Equal(352, frameRates.GetValueOrDefault(30f));
        Assert.Equal(84, frameRates.GetValueOrDefault(10f));
    }

    private static FileSystemEntry RequireEntry(FileSystemEntry? entry, string path)
    {
        return entry ?? throw new InvalidOperationException($"Installed .anim '{path}' was not found.");
    }

    private static ThreeKingdomsAnimFile ReadEntry(FileSystemEntry entry)
    {
        using Stream stream = entry.Open();
        return ThreeKingdomsAnimFile.Read(stream, entry.FilePath);
    }

    /// <summary>Maps a reader rejection message to a census category. Order matters: more specific phrases come first.</summary>
    private static string Categorize(string message)
    {
        if (message.Contains("non-printable", StringComparison.Ordinal))
        {
            return "invalid-ascii";
        }

        if (message.Contains("not finite", StringComparison.Ordinal))
        {
            return "non-finite-value";
        }

        if (message.Contains("remap", StringComparison.Ordinal))
        {
            return "invalid-remap";
        }

        if (message.Contains("trailing", StringComparison.Ordinal))
        {
            return "trailing-bytes";
        }

        if (message.Contains("truncated", StringComparison.Ordinal))
        {
            return "truncated";
        }

        if (message.Contains("parent", StringComparison.Ordinal) || message.Contains("cycle", StringComparison.Ordinal))
        {
            return "invalid-hierarchy";
        }

        if (message.Contains("name", StringComparison.Ordinal))
        {
            return "invalid-bone-name";
        }

        if (message.Contains("frames per second", StringComparison.Ordinal) || message.Contains("duration", StringComparison.Ordinal))
        {
            return "invalid-timing";
        }

        if (message.Contains("frame", StringComparison.Ordinal))
        {
            return "invalid-frames";
        }

        return "other-invalid";
    }

    private static string FormatCounts<TKey>(IEnumerable<KeyValuePair<TKey, int>> counts)
        where TKey : notnull
    {
        return string.Join(",", counts.Select(pair => $"{pair.Key}:{pair.Value}"));
    }
}
