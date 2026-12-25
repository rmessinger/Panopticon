#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Tests.Data.WarBuilder;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Installed-only production-reader census of the Rise of Legends BHA animation clips: every
/// unique archived .bha exposed by <see cref="WarBuilderBigFileSystem"/> is enumerated in
/// deterministic ordinal order, read once through the production reader
/// <see cref="BhaLegendsFile.Read"/>, and assigned exactly one classified outcome per path.
/// Imported when Diagnostics is empty, ImportedWithDiagnostics otherwise, Unsupported for
/// <see cref="BigHugeGamesUnsupportedException"/>, Failed for
/// <see cref="BigHugeGamesMalformedException"/>; any other exception is a census anomaly and
/// fails the test. Path, reason, and chunk context are recorded; totals, reason counts, and
/// bounded examples print through ITestOutputHelper. Over the successfully read clips the
/// census counts tracks, keys, and chunk 130 flag bytes (printed as stored; their semantics
/// are unproven), verifies every key duration finite and nonnegative, and measures each
/// duration's distance to the nearest 1/30-second grid point at a 0.0005 s tolerance. The
/// grid match is a measured property of this corpus, not a fixed frame rate and not proof of
/// original-game cadence. Pinned counts are measured values of the installed corpus: 1927
/// clips with 65 unsupported multi_root_track_tree, 94 unsupported timeline_sum_mismatch, 0
/// failed, and 1833 successful reads. A non-root track whose key sum outlasts the root is
/// unsupported rather than malformed because a track running past the global timeline has no
/// meaning under the verified interval-to-next key reading. Nothing is written to the install
/// root and no evidence payload is committed.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("Rise of Legends install")]
public sealed partial class RiseOfLegendsBhaInstalledTests
{
    // Stable reader reasons; BhaLegendsFile.Read carries the literals and exposes no constants.
    private const string MultiRootReason = "multi_root_track_tree";
    private const string TimelineSumMismatchReason = "timeline_sum_mismatch";

    private const int GridDivisions = 30;
    private const double GridTolerance = 5e-4;

    private const int ExampleLimit = 10;

    // Outcome pins measured by this census on the installed corpus after the timeline decision:
    // 1833 clips import, all 94 rejections are unsupported (65 multi_root_track_tree and 29
    // timeline_sum_mismatch), and none is failed.
    private const int ExpectedClipCount = 1927;
    private const int ExpectedImportedClips = 1833;
    private const int ExpectedImportedWithDiagnosticsClips = 0;
    private const int ExpectedUnsupportedClips = 94;
    private const int ExpectedFailedClips = 0;

    // Reason pins measured by this census; the two reader rejection reasons carry all 94
    // rejected clips as unsupported outcomes, and no diagnostic reason fires on the imported
    // clips.
    private static readonly (string Reason, int Count)[] ExpectedReasonCounts =
    [
        (MultiRootReason, 65),
        (TimelineSumMismatchReason, 29),
    ];

    // Timing pins measured by this census over the 1833 successfully read clips: nearly
    // every track ends in a zero-duration terminal key, every key duration lies within the
    // 0.0005 s tolerance of the 1/30 s grid (max error 0.00026702880859375 s), and the raw
    // chunk 130 flag values observed are 0, 1, 2, 3, 4, 5, 8, 10, 12, printed as stored.
    private const int ExpectedTimingTracks = 83590;
    private const int ExpectedTimingKeys = 2955782;
    private const int ExpectedTimingFlagTracks = 41220;
    private const int ExpectedTimingFlags = 1308076;
    private const int ExpectedTimingZeroTerminalDurationTracks = 83555;
    private const string ExpectedTimingFlagValues =
        "0 x12831, 1 x63026, 2 x27257, 3 x239710, 4 x108760, 5 x763646, 8 x2146, 10 x49343, 12 x41357";

    // Proof clips printed with their measured track counts and durations (five Imp_Musk
    // infantry clips and four jaguarknight clips; nine total).
    private static readonly string[] ProofClipNames =
    [
        "Imp_Musk_idle_1",
        "Imp_Musk_idle_2",
        "Imp_Musk_idle_3",
        "Imp_Musk_walk_1",
        "Imp_Musk_walk_2",
        "jaguarknight_default",
        "jaguarknight_idle1",
        "jaguarknight_idle3",
        "jaguarknight_walk",
    ];

    // One shared census for the class: the corpus is read and measured once, not once per test.
    private static readonly Lazy<CensusResult> SharedCensus = new(ComputeCensus);

    private readonly ITestOutputHelper _output;

    public RiseOfLegendsBhaInstalledTests(ITestOutputHelper output) => _output = output;

    [WarBuilderRiseOfLegendsFact]
    public void BhaCensus_ClassifiesEveryInstallClipWithExactlyOneOutcome()
    {
        var census = SharedCensus.Value;

        _output.WriteLine($"Install: {census.InstallRoot}");
        _output.WriteLine($"Enumerated {census.Paths.Count} unique archived .bha clips in ordinal path order.");
        _output.WriteLine(
            $"Outcomes: imported {census.Imported}, imported_with_diagnostics {census.ImportedWithDiagnostics}, "
            + $"unsupported {census.Unsupported}, failed {census.Failed}.");
        _output.WriteLine("Reason counts: " + DescribeReasonCounts(census.ReasonCounts));

        var rejected = census.Entries
            .Where(entry => entry.Status is ExternalImportStatus.Unsupported or ExternalImportStatus.Failed)
            .ToList();
        _output.WriteLine(
            $"Rejected clips ({rejected.Count}); every unsupported and failed clip is listed with its measured reader diagnostic:");
        foreach (var entry in rejected)
        {
            _output.WriteLine($"  {entry.Path} status={entry.Status} reason={entry.Reason} chunk={entry.ChunkPaths}");
            if (entry.ExceptionMessage is not null)
            {
                _output.WriteLine($"    {entry.ExceptionMessage}");
            }
        }

        var diagnosticsEntries = census.Entries
            .Where(entry => entry.Status == ExternalImportStatus.ImportedWithDiagnostics)
            .ToList();
        _output.WriteLine(
            $"Imported-with-diagnostics examples ({Math.Min(diagnosticsEntries.Count, ExampleLimit)} of {diagnosticsEntries.Count}):");
        foreach (var entry in diagnosticsEntries.Take(ExampleLimit))
        {
            _output.WriteLine($"  {entry.Path} reason={entry.Reason} chunk={entry.ChunkPaths}");
        }

        if (census.Anomalies.Count > 0)
        {
            _output.WriteLine("Anomalies:");
            foreach (var anomaly in census.Anomalies)
            {
                _output.WriteLine($"  {anomaly}");
            }
        }

        // Exactly one outcome per enumerated clip, in enumeration order, no clip skipped or
        // double-reported.
        Assert.Equal(census.Paths, census.Entries.Select(entry => entry.Path).ToArray());
        Assert.Equal(census.Paths.Distinct(StringComparer.Ordinal).Count(), census.Paths.Count);

        // An unclassified exception is a test failure, never a silently classified outcome.
        Assert.True(census.Anomalies.Count == 0, string.Join(Environment.NewLine, census.Anomalies));

        // The diagnostics-empty-to-Imported mapping governs the clips the reader returned; a
        // rejected clip carries no diagnostics because the read threw.
        foreach (var entry in census.Entries)
        {
            if (entry.Status is ExternalImportStatus.Imported or ExternalImportStatus.ImportedWithDiagnostics)
            {
                var clean = entry.Status is ExternalImportStatus.Imported;
                Assert.Equal(clean, entry.Diagnostics.Count == 0);
                Assert.Equal(!clean, entry.Reason.Length > 0);
            }
            else
            {
                Assert.True(entry.Reason.Length > 0, $"Outcome {entry.Status} for '{entry.Path}' carries no reason.");
            }
        }

        var mismatches = new List<string>();
        Check(ExpectedClipCount, census.Paths.Count, "enumerated clips", mismatches);
        Check(ExpectedImportedClips, census.Imported, "imported", mismatches);
        Check(ExpectedImportedWithDiagnosticsClips, census.ImportedWithDiagnostics, "imported_with_diagnostics", mismatches);
        Check(ExpectedUnsupportedClips, census.Unsupported, "unsupported", mismatches);
        Check(ExpectedFailedClips, census.Failed, "failed", mismatches);

        var measuredReasonCounts = census.ReasonCounts
            .Select(pair => (pair.Key, pair.Value))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToArray();
        var expectedReasonCounts = ExpectedReasonCounts
            .Select(pair => (pair.Reason, pair.Count))
            .OrderBy(pair => pair.Reason, StringComparer.Ordinal)
            .ToArray();
        if (!measuredReasonCounts.SequenceEqual(expectedReasonCounts))
        {
            mismatches.Add(
                $"reason counts: measured {DescribeReasonCounts(census.ReasonCounts)}, pinned {DescribeReasonCounts(expectedReasonCounts)}");
        }

        if (mismatches.Count > 0)
        {
            Assert.Fail("BHA census diverges from the pinned measured counts: " + string.Join("; ", mismatches) + ".");
        }

        // Every timeline_sum_mismatch clip must carry the sole Unsupported
        // rejection with the measured root sum, longest non-root track index
        // and sum, and tolerance, and the longest sum must strictly exceed the
        // root by more than that tolerance. The reader throws this reason only
        // from the final timeline check, after ReadTrackTree completes the
        // whole tree read (structural coverage, track-children, keys, and
        // flags validation), so the classification proves each clip passed
        // every earlier structural and per-track check.
        var timelineEntries = census.Entries
            .Where(entry => string.Equals(entry.Reason, TimelineSumMismatchReason, StringComparison.Ordinal))
            .ToList();
        foreach (var entry in timelineEntries)
        {
            Assert.Equal(ExternalImportStatus.Unsupported, entry.Status);
            Assert.DoesNotContain(";", entry.Reason);
            var match = TimelineDiagnosticRegex().Match(entry.ExceptionMessage ?? string.Empty);
            Assert.True(
                match.Success,
                $"Timeline diagnostic for '{entry.Path}' lacks the measured root sum, longest track, or tolerance: {entry.ExceptionMessage}");
            var rootSum = ParseNumber(match.Groups["root"].Value);
            var longestSum = ParseNumber(match.Groups["longest"].Value);
            var tolerance = ParseNumber(match.Groups["tolerance"].Value);
            var longestIndex = int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture);
            Assert.True(
                longestSum - rootSum > tolerance,
                Invariant($"Timeline diagnostic for '{entry.Path}' is self-inconsistent: longest {longestSum:R}, root {rootSum:R}, tolerance {tolerance:R}."));
            Assert.True(
                longestIndex >= 1,
                $"Timeline diagnostic for '{entry.Path}' names track {longestIndex}, which is the root track itself.");
        }

        _output.WriteLine(
            $"Timeline sum mismatch: {timelineEntries.Count} clips, each Unsupported with the measured root sum, longest track index and sum, and tolerance in its diagnostic; the reader throws this reason only after the full track tree read completes, so each clip passed structural coverage and per-track key and flag validation first.");
        _output.WriteLine(
            "Limits: unknown or skipped chunk bytes inside rejected clips are never validated and their diagnostics are dropped when the read throws, so skipped content cannot be ruled out for the rejected clips; key-duration sums are the only timing property checked, and unsupported versus malformed reflects unknown meaning past the global timeline, not proof of cadence.");
    }

    [WarBuilderRiseOfLegendsFact]
    public void BhaCensus_TimingMeasuresKeyFlagAndGridEvidenceOverImportedClips()
    {
        var census = SharedCensus.Value;
        var timing = census.Timing;

        _output.WriteLine($"Eligible clips (successfully read): {timing.Clips}");
        _output.WriteLine(Invariant(
            $"Tracks {timing.Tracks}, keys {timing.Keys}, chunk 130 flag tracks {timing.FlagTracks}, flag bytes {timing.Flags}."));
        _output.WriteLine(Invariant($"Zero terminal-duration tracks {timing.ZeroTerminalDurationTracks}."));
        _output.WriteLine("Raw chunk 130 flag values as stored (semantics unproven): " + DescribeFlagValues(timing.FlagValues));
        _output.WriteLine(Invariant(
            $"Grid 1/30 s: {timing.GridWithinTolerance} of {timing.Keys} key durations within {GridTolerance:R} s, max error {timing.MaxGridError:R} s."));
        _output.WriteLine(
            "The grid match is a measured property of this corpus, not a fixed frame rate and not proof of original-game cadence.");
        _output.WriteLine("Proof clips:");
        foreach (var row in timing.ProofClips)
        {
            _output.WriteLine(Invariant($"  {row.Name}: {row.Path}, tracks {row.Tracks}, keys {row.Keys}, duration {row.Duration:R} s"));
        }

        if (census.Anomalies.Count > 0)
        {
            _output.WriteLine("Anomalies:");
            foreach (var anomaly in census.Anomalies)
            {
                _output.WriteLine($"  {anomaly}");
            }
        }

        Assert.True(census.Anomalies.Count == 0, string.Join(Environment.NewLine, census.Anomalies));
        Assert.Equal(census.Imported + census.ImportedWithDiagnostics, timing.Clips);
        Assert.Equal(ProofClipNames.Length, timing.ProofClips.Count);
        Assert.True(
            timing.MaxGridError < GridTolerance,
            Invariant($"Largest grid error {timing.MaxGridError:R} s reaches the {GridTolerance:R} s tolerance."));

        var mismatches = new List<string>();
        Check(ExpectedTimingTracks, timing.Tracks, "tracks", mismatches);
        Check(ExpectedTimingKeys, timing.Keys, "keys", mismatches);
        Check(ExpectedTimingFlagTracks, timing.FlagTracks, "chunk 130 flag tracks", mismatches);
        Check(ExpectedTimingFlags, timing.Flags, "flag bytes", mismatches);
        Check(ExpectedTimingZeroTerminalDurationTracks, timing.ZeroTerminalDurationTracks, "zero terminal-duration tracks", mismatches);
        Check(ExpectedTimingKeys, timing.GridWithinTolerance, "key durations within the 1/30 s grid tolerance", mismatches);
        var measuredFlagValues = DescribeFlagValues(timing.FlagValues);
        if (!string.Equals(measuredFlagValues, ExpectedTimingFlagValues, StringComparison.Ordinal))
        {
            mismatches.Add($"raw flag values: measured {measuredFlagValues}, pinned {ExpectedTimingFlagValues}");
        }

        if (mismatches.Count > 0)
        {
            Assert.Fail("BHA timing census diverges from the pinned measured counts: " + string.Join("; ", mismatches) + ".");
        }
    }

    private static CensusResult ComputeCensus()
    {
        var installRoot = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var paths = fileSystem
            .GetFilesInDirectory(string.Empty, "*.bha", SearchOption.AllDirectories)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var entries = new List<CensusEntry>(paths.Length);
        var anomalies = new List<string>();
        var reasonCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var proofCandidates = new Dictionary<string, List<(string Path, int Tracks, int Keys, double Duration)>>(
            StringComparer.OrdinalIgnoreCase);

        int imported = 0;
        int importedWithDiagnostics = 0;
        int unsupported = 0;
        int failed = 0;
        int tracks = 0;
        int keys = 0;
        int flagTracks = 0;
        int flags = 0;
        int zeroTerminalDurationTracks = 0;
        int gridWithinTolerance = 0;
        double maxGridError = 0;
        var flagValues = new SortedDictionary<byte, int>();

        foreach (var path in paths)
        {
            var entry = fileSystem.GetFile(path);
            Assert.NotNull(entry);
            byte[] bytes;
            using (var stream = entry!.Open())
            using (var buffered = new MemoryStream())
            {
                stream.CopyTo(buffered);
                bytes = buffered.ToArray();
            }

            BhaLegendsFile? file = null;
            BigHugeGamesChunkException? classified = null;
            try
            {
                file = BhaLegendsFile.Read(bytes, path);
            }
            catch (BigHugeGamesChunkException caught)
            {
                classified = caught;
            }
            catch (Exception caught)
            {
                // The reader reports every classified failure through a BigHugeGamesChunkException
                // subclass; anything else is not one of the classified outcomes and must not pass
                // silently.
                anomalies.Add($"{path}: unclassified {caught.GetType().Name}: {caught.Message}");
            }

            ExternalImportStatus status;
            string reason;
            string chunkPaths;
            string? exceptionMessage = null;
            if (file is not null)
            {
                var reasons = file.Diagnostics
                    .Select(diagnostic => diagnostic.Reason)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                status = reasons.Length > 0 ? ExternalImportStatus.ImportedWithDiagnostics : ExternalImportStatus.Imported;
                reason = string.Join(";", reasons);
                chunkPaths = string.Join(";", file.Diagnostics
                    .Select(diagnostic => diagnostic.ChunkPath)
                    .Distinct(StringComparer.Ordinal));

                AccumulateTiming(file, path, anomalies, proofCandidates, ref tracks, ref keys, ref flagTracks, ref flags,
                    ref zeroTerminalDurationTracks, ref gridWithinTolerance, ref maxGridError, flagValues);
            }
            else if (classified is BigHugeGamesUnsupportedException unsupportedException)
            {
                status = ExternalImportStatus.Unsupported;
                reason = unsupportedException.Reason;
                chunkPaths = unsupportedException.ChunkPath;
                exceptionMessage = unsupportedException.Message;
            }
            else if (classified is not null)
            {
                status = ExternalImportStatus.Failed;
                reason = classified.Reason;
                chunkPaths = classified.ChunkPath;
                exceptionMessage = classified.Message;
            }
            else
            {
                status = ExternalImportStatus.Failed;
                reason = "unclassified_exception";
                chunkPaths = string.Empty;
                exceptionMessage = null;
            }

            if (reason.Length > 0)
            {
                foreach (var single in reason.Split(';'))
                {
                    reasonCounts[single] = reasonCounts.GetValueOrDefault(single) + 1;
                }
            }

            switch (status)
            {
                case ExternalImportStatus.Imported:
                    imported++;
                    break;
                case ExternalImportStatus.ImportedWithDiagnostics:
                    importedWithDiagnostics++;
                    break;
                case ExternalImportStatus.Unsupported:
                    unsupported++;
                    break;
                default:
                    failed++;
                    break;
            }

            entries.Add(new CensusEntry(path, bytes.Length, status, reason, chunkPaths, exceptionMessage, file?.Diagnostics ?? []));
        }

        var proofClips = new List<ProofClipRow>();
        foreach (var name in ProofClipNames)
        {
            if (!proofCandidates.TryGetValue(name, out var candidates))
            {
                anomalies.Add($"proof clip '{name}' matched no archived .bha clip.");
                continue;
            }

            if (candidates.Count > 1)
            {
                anomalies.Add(
                    $"proof clip '{name}' matched {candidates.Count} archived clips: {string.Join(", ", candidates.Select(candidate => candidate.Path))}.");
                continue;
            }

            var candidate = candidates[0];
            proofClips.Add(new ProofClipRow(name, candidate.Path, candidate.Tracks, candidate.Keys, candidate.Duration));
        }

        var timing = new TimingStats(
            imported + importedWithDiagnostics,
            tracks,
            keys,
            flagTracks,
            flags,
            zeroTerminalDurationTracks,
            gridWithinTolerance,
            maxGridError,
            flagValues,
            proofClips);

        return new CensusResult(
            installRoot,
            paths,
            entries,
            anomalies,
            imported,
            importedWithDiagnostics,
            unsupported,
            failed,
            reasonCounts,
            timing);
    }

    private static void AccumulateTiming(
        BhaLegendsFile file,
        string path,
        List<string> anomalies,
        Dictionary<string, List<(string Path, int Tracks, int Keys, double Duration)>> proofCandidates,
        ref int tracks,
        ref int keys,
        ref int flagTracks,
        ref int flags,
        ref int zeroTerminalDurationTracks,
        ref int gridWithinTolerance,
        ref double maxGridError,
        SortedDictionary<byte, int> flagValues)
    {
        tracks += file.Tracks.Count;
        var leafName = Path.GetFileNameWithoutExtension(path);
        var isProofClip = ProofClipNames.Contains(leafName, StringComparer.OrdinalIgnoreCase);
        var clipKeys = 0;

        foreach (var track in file.Tracks)
        {
            keys += track.Keys.Count;
            clipKeys += track.Keys.Count;
            if (track.Flags.Count > 0)
            {
                flagTracks++;
                flags += track.Flags.Count;
                foreach (var flag in track.Flags)
                {
                    flagValues[flag] = flagValues.GetValueOrDefault(flag) + 1;
                }
            }

            if (track.Keys.Count > 0 && track.Keys[^1].Duration == 0f)
            {
                zeroTerminalDurationTracks++;
            }

            foreach (var key in track.Keys)
            {
                var duration = key.Duration;
                if (!float.IsFinite(duration) || duration < 0f)
                {
                    anomalies.Add($"{path}: track {track.Index} key carries an invalid duration {duration}.");
                    continue;
                }

                var error = Math.Abs(duration - Math.Round(duration * GridDivisions) / GridDivisions);
                maxGridError = Math.Max(maxGridError, error);
                if (error <= GridTolerance)
                {
                    gridWithinTolerance++;
                }
            }
        }

        if (isProofClip)
        {
            if (!proofCandidates.TryGetValue(leafName, out var candidates))
            {
                candidates = [];
                proofCandidates.Add(leafName, candidates);
            }

            candidates.Add((path, file.Tracks.Count, clipKeys, file.Duration));
        }
    }

    private static void Check(int expected, int actual, string label, List<string> mismatches)
    {
        if (expected != actual)
        {
            mismatches.Add($"{label}: measured {actual}, pinned {expected}");
        }
    }

    private static string DescribeReasonCounts(IReadOnlyDictionary<string, int> reasonCounts)
        => reasonCounts.Count == 0
            ? "none"
            : string.Join(
                ", ",
                reasonCounts.Select(pair => $"{pair.Key} {pair.Value}").OrderBy(reason => reason, StringComparer.Ordinal));

    private static string DescribeReasonCounts((string Reason, int Count)[] reasonCounts)
        => reasonCounts.Length == 0
            ? "none"
            : string.Join(
                ", ",
                reasonCounts.Select(pair => $"{pair.Reason} {pair.Count}").OrderBy(reason => reason, StringComparer.Ordinal));

    private static string DescribeFlagValues(IReadOnlyDictionary<byte, int> flagValues)
        => flagValues.Count == 0
            ? "none"
            : string.Join(
                ", ",
                flagValues.Select(pair => Invariant($"{pair.Key} x{pair.Value}")));

    private static string Invariant(FormattableString value) => FormattableString.Invariant(value);

    [GeneratedRegex(@"Root track key sum (?<root>\S+) is exceeded by track (?<index>\d+) key sum (?<longest>\S+) by more than the (?<tolerance>\S+) s tolerance")]
    private static partial Regex TimelineDiagnosticRegex();

    private static double ParseNumber(string value)
        => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private sealed record CensusEntry(
        string Path,
        int SizeBytes,
        ExternalImportStatus Status,
        string Reason,
        string ChunkPaths,
        string? ExceptionMessage,
        IReadOnlyList<BigHugeGamesDiagnostic> Diagnostics);

    private sealed record ProofClipRow(string Name, string Path, int Tracks, int Keys, double Duration);

    private sealed record TimingStats(
        int Clips,
        int Tracks,
        int Keys,
        int FlagTracks,
        int Flags,
        int ZeroTerminalDurationTracks,
        int GridWithinTolerance,
        double MaxGridError,
        IReadOnlyDictionary<byte, int> FlagValues,
        IReadOnlyList<ProofClipRow> ProofClips);

    private sealed record CensusResult(
        string InstallRoot,
        IReadOnlyList<string> Paths,
        IReadOnlyList<CensusEntry> Entries,
        IReadOnlyList<string> Anomalies,
        int Imported,
        int ImportedWithDiagnostics,
        int Unsupported,
        int Failed,
        IReadOnlyDictionary<string, int> ReasonCounts,
        TimingStats Timing);
}
