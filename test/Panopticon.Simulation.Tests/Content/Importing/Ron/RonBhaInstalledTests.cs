using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Installed Rise of Nations BHA animation census (task c14c-census): every install <c>.bha</c>
/// file is enumerated case-insensitively and recursively in ordinal path order, read through the
/// actual production reader <see cref="BhaFile.Read"/>, and assigned exactly one classified
/// outcome with path and reason. The reader rejects the multi-root and chunk 10 files before
/// exposing any key data, so those files get a test-local survey walk over the production chunk
/// reader (<see cref="BigHugeGamesChunk.ReadTree"/>) that measures what the reader refuses to
/// expose: per-root track counts, key sums, and chunk 10 record counts. The survey never
/// classifies; the production reader's outcome and reason are the only classification.
/// The duration interpretation (stored key times are per-key durations in seconds) is inferred,
/// not proven (deep dive section 2.5). The census measures its two supports over the corpus: the
/// 1/30 s quantum grid of root-track key times with the 1/20 s and 1/15 s grids for comparison
/// (tolerance 5e-4, the OP #1257 probe criterion, whose every-fourth-file sample is reproduced
/// exactly), and the root key sum against the longest track sum in every measured file. The
/// census performs no BH3 topology binding, so it claims no missing-target count.
/// Per-file evidence files and a summary are written into a unique per-run child directory
/// under the evidence root (C14C_BHA_EVIDENCE_DIR, default /tmp/opencode/c14/probes/c14c-bha-census).
/// Nothing is ever deleted, and every file and the run directory itself are created new, so
/// repeated and concurrent runs leave all prior evidence untouched. No game asset is copied into
/// the source. Exact counts are measured values of the documented corpus version
/// 00.2024.06.2000 and are asserted only when the install reports that version; the
/// classification invariants (one outcome per file, reasons for Unsupported and Failed, nothing
/// unclassified) hold on any install. No assertion requires every file to import.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("Ron install")]
public sealed class RonBhaInstalledTests
{
    private const string DocumentedVersion = "00.2024.06.2000";

    // Measured values of the documented corpus (deep dive sections 2.5 and 7): 2042 single-root
    // files parse cleanly, 10 carry extra key records past the stored count, 17 carry more than
    // one chunk 8 root tree, and 3 carry a chunk 10 record block beside the track tree.
    private const int ExpectedBhaFiles = 2062;
    private const int ExpectedImportedFiles = 2032;
    private const int ExpectedImportedWithDiagnosticsFiles = 10;
    private const int ExpectedUnsupportedFiles = 20;
    private const int ExpectedFailedFiles = 0;

    // Stable reader reasons; BhaFile.Read carries the literals and exposes no constants.
    private const string MultiRootReason = "multi_root_track_tree";
    private const string Chunk10Reason = "chunk10_root";
    private const string RecordsPastKeyCountReason = "records_past_key_count";

    private const int ExpectedRecordsPastKeyCountFiles = 10;
    private const int ExpectedExtraKeyRecords = 269;

    // Measured per-root track counts of the 17 multi-root files (c14c_precheck over the
    // documented corpus), in ordinal path order. The production reader carries the same counts
    // in its exception message; the survey provides the independent measurement.
    private static readonly ExpectedMultiRoot[] ExpectedMultiRootFiles =
    [
        new("art/Citizen_chainsaw_walk.BHa", [29, 3]),
        new("art/Smortar_sploded.BHa", [27, 27, 28]),
        new("art/dutch_caravan_attackrun.BHa", [47, 34]),
        new("art/dutch_caravan_death2.BHa", [47, 47]),
        new("art/dutch_caravan_run.BHa", [47, 34]),
        new("art/dutch_wholesaler_escort_death4.bha", [40, 40]),
        new("art/dutch_wholesaler_escort_sploded1.bha", [40, 40]),
        new("art/firelance_default.BHa", [30, 2]),
        new("art/firelance_idle1.BHa", [30, 2]),
        new("art/firelance_idle3.BHa", [30, 2]),
        new("art/fireraftdeath.BHa", [8, 37]),
        new("art/javelineer_attack1.bha", [31, 2]),
        new("art/merchantfleet_death1.BHa", [20, 24]),
        new("art/merchantfleet_death2.BHa", [20, 24]),
        new("art/mortarC1_shot1U.BHa", [28, 1]),
        new("art/mortar_stillU.BHa", [12, 29]),
        new("art/pt_boat_death3.bha", [22, 32]),
    ];

    // Measured chunk 10 record counts of the three chunk 10 files (deep dive section 2.5).
    private static readonly ExpectedChunk10[] ExpectedChunk10Files =
    [
        new("art/diplomat2_bribe.bha", 46),
        new("art/nuke_sub_attack.bha", 61),
        new("art/scout_sloop_death.bha", 101),
    ];

    // Grid evidence of the documented corpus (deep dive section 2.5 and c14c_precheck): the
    // OP #1257 probe sampled root-track key times from every fourth file in ordinal order.
    private const int SampleStride = 4;
    private const double GridTolerance = 5e-4;

    private const int ExpectedSampleValues = 17051;
    private const int ExpectedSampleGrid30 = 17051;
    private const int ExpectedSampleGrid20 = 1731;
    private const int ExpectedSampleGrid15 = 5487;

    private const int ExpectedRootKeyValues = 67759;
    private const int ExpectedRootKeyGrid20 = 6896;
    private const int ExpectedRootKeyGrid15 = 22717;

    private const int ExpectedAllKeyValues = 1410686;
    private const int ExpectedAllKeyGrid20 = 195858;
    private const int ExpectedAllKeyGrid15 = 562679;

    // Timeline evidence: the root key sum equals the longest track sum. 1e-6 is the probe's
    // equality criterion; the reader enforces its own 1e-4 relative tolerance and classifies a
    // mismatch Failed. 2080 is the corpus tree total: one track tree per parsed file plus the
    // survey's 38 trees across the 20 reader-rejected files.
    private const double TimelineEqualityTolerance = 1e-6;
    private const int ExpectedTimelineCheckedFiles = 2062;
    private const int ExpectedTimelineHeldFiles = 2062;
    private const int ExpectedPerTreeCheckedTrees = 2080;
    private const int ExpectedPerTreeHeldTrees = 2080;

    private const string EvidenceDirectoryEnvironmentVariable = "C14C_BHA_EVIDENCE_DIR";
    private const string DefaultEvidenceDirectory = "/tmp/opencode/c14/probes/c14c-bha-census";

    // The evidence root holds one unique per-run child directory per test run; the constant
    // names the child file prefix and the summary inside each run directory.
    private const string EvidenceFilePrefix = "c14c-bha-";
    private const string SummaryEvidenceName = "c14c-bha-summary.txt";

    private const ushort RootChunkId = 0;
    private const ushort KeysChunkId = 7;
    private const ushort TrackChunkId = 8;
    private const ushort RecordsChunkId = 10;
    private const int KeyRecordSize = 36;
    private const int RecordBlockSize = 24;

    // One shared census for the class: the corpus is read and measured once, not once per test.
    private static readonly Lazy<CensusResult> SharedCensus = new(ComputeCensus);

    private readonly ITestOutputHelper _output;

    public RonBhaInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [RonFact]
    public void BhaCensus_ClassifiesEveryInstallFileWithExactlyOneOutcome()
    {
        var census = SharedCensus.Value;
        var runDirectory = WritePerFileEvidence(census);
        var summaryPath = WriteSummaryEvidence(census, runDirectory, census.Entries.Count);

        _output.WriteLine($"Install: {census.InstallRoot}");
        _output.WriteLine($"Install version: {census.Version ?? "<missing>"}; documented corpus: {census.CorpusIsDocumented}");
        _output.WriteLine($"Enumerated {census.Paths.Count} .bha files case-insensitively under the install root, ordinal path order.");
        _output.WriteLine($"Evidence run directory (exact output path): {runDirectory}");
        _output.WriteLine($"Per-file evidence: {census.Entries.Count} files under {runDirectory}");
        _output.WriteLine($"Summary evidence: {summaryPath}");

        var statusCounts = census.Entries.GroupBy(entry => entry.Status).ToDictionary(group => group.Key, group => group.Count());
        foreach (var status in new[]
                 {
                     ExternalImportStatus.Imported,
                     ExternalImportStatus.ImportedWithDiagnostics,
                     ExternalImportStatus.Unsupported,
                     ExternalImportStatus.Failed,
                 })
        {
            _output.WriteLine($"  {status}: {statusCounts.GetValueOrDefault(status)}");
        }

        foreach (var entry in census.Entries.Where(entry => entry.Status is not ExternalImportStatus.Imported))
        {
            _output.WriteLine($"  {entry.Status} {entry.Path} ({entry.Reason})");
        }

        if (census.Anomalies.Count > 0)
        {
            _output.WriteLine("Anomalies:");
            foreach (var anomaly in census.Anomalies)
            {
                _output.WriteLine($"  {anomaly}");
            }
        }

        // Exactly one outcome per discovered file, in enumeration order.
        Assert.Equal(census.Paths, census.Entries.Select(entry => entry.Path).ToArray());

        // Nothing escaped classification: an exception that is not one of the reader's
        // classified failures is recorded as an anomaly, never silently ignored.
        Assert.True(census.Anomalies.Count == 0, string.Join(Environment.NewLine, census.Anomalies));

        foreach (var entry in census.Entries)
        {
            if (entry.Status is not ExternalImportStatus.Imported)
            {
                Assert.False(
                    entry.Reason.Length == 0,
                    $"Outcome {entry.Status} for '{entry.Path}' carries no reason.");
            }
        }

        if (!census.CorpusIsDocumented)
        {
            _output.WriteLine(
                "Install version differs from the documented corpus; the exact corpus and outcome counts are not asserted.");
            return;
        }

        Assert.Equal(ExpectedBhaFiles, census.Paths.Count);
        Assert.Equal(ExpectedImportedFiles, statusCounts.GetValueOrDefault(ExternalImportStatus.Imported));
        Assert.Equal(
            ExpectedImportedWithDiagnosticsFiles,
            statusCounts.GetValueOrDefault(ExternalImportStatus.ImportedWithDiagnostics));
        Assert.Equal(ExpectedUnsupportedFiles, statusCounts.GetValueOrDefault(ExternalImportStatus.Unsupported));
        Assert.Equal(ExpectedFailedFiles, statusCounts.GetValueOrDefault(ExternalImportStatus.Failed));

        var unsupported = census.Entries.Where(entry => entry.Status == ExternalImportStatus.Unsupported).ToList();
        Assert.All(unsupported, entry => Assert.NotNull(entry.Survey));
        Assert.All(unsupported, entry => Assert.Null(entry.Survey!.Error));

        var multiRoot = unsupported.Where(entry => entry.Reason == MultiRootReason).ToList();
        Assert.Equal(ExpectedMultiRootFiles.Length, multiRoot.Count);
        Assert.Equal(
            ExpectedMultiRootFiles.Select(file => file.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            multiRoot.Select(entry => entry.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray());
        foreach (var expected in ExpectedMultiRootFiles)
        {
            var entry = Assert.Single(multiRoot, candidate => candidate.Path == expected.Path);
            Assert.Equal(expected.RootTrackCounts, entry.Survey!.Trees.Select(tree => tree.TrackCount).ToArray());
        }

        var chunk10 = unsupported.Where(entry => entry.Reason == Chunk10Reason).ToList();
        Assert.Equal(ExpectedChunk10Files.Length, chunk10.Count);
        Assert.Equal(
            ExpectedChunk10Files.Select(file => file.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            chunk10.Select(entry => entry.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray());
        foreach (var expected in ExpectedChunk10Files)
        {
            var entry = Assert.Single(chunk10, candidate => candidate.Path == expected.Path);
            Assert.Equal(expected.Records, Assert.Single(entry.Survey!.Chunk10RecordCounts));
        }

        var diagnosticsEntries = census.Entries
            .Where(entry => entry.Status == ExternalImportStatus.ImportedWithDiagnostics)
            .ToList();
        Assert.Equal(ExpectedRecordsPastKeyCountFiles, diagnosticsEntries.Count);
        Assert.All(diagnosticsEntries, entry => Assert.Equal(RecordsPastKeyCountReason, entry.Reason));
        Assert.Equal(ExpectedExtraKeyRecords, diagnosticsEntries.Sum(entry => entry.Diagnostics.Count));
    }

    [RonFact]
    public void BhaCensus_DurationReading_MeasuresGridAndTimelineEvidenceOverTheCorpus()
    {
        var census = SharedCensus.Value;
        var duration = census.Duration;

        _output.WriteLine("Duration-interpretation evidence (deep dive section 2.5: the reading is inferred, not proven).");
        _output.WriteLine(
            "Scope: root-track key times (the first chunk 8 root tree's root track) per file; reader-exposed for parsed files, independent survey for reader-rejected files.");
        _output.WriteLine(
            "Tolerance: |t - round(t * G) / G| < 5e-4 (the OP #1257 probe criterion); the grid match alone does not separate durations from absolute times.");
        _output.WriteLine(
            Invariant($"Probe sample (every {SampleStride}th file in ordinal order): values {duration.SampleValueCount}, grid30 {duration.SampleGrid30}, grid20 {duration.SampleGrid20}, grid15 {duration.SampleGrid15}."));
        _output.WriteLine(
            Invariant($"Full corpus first-root keys: values {duration.RootKeyValueCount}, grid30 {duration.RootKeyGrid30}, grid20 {duration.RootKeyGrid20}, grid15 {duration.RootKeyGrid15}."));
        _output.WriteLine(
            Invariant($"Full corpus all track keys: values {duration.AllKeyValueCount}, grid30 {duration.AllKeyGrid30}, grid20 {duration.AllKeyGrid20}, grid15 {duration.AllKeyGrid15}."));
        _output.WriteLine(
            Invariant($"Timeline: first-root key sum equals the longest track sum in {duration.TimelineHeld} of {duration.TimelineChecked} measured files (per-tree {duration.PerTreeHeld} of {duration.PerTreeChecked}), max delta {duration.MaxTimelineDelta:R} s against the {TimelineEqualityTolerance} criterion; the reader classifies its own tolerance violations Failed with timeline_sum_mismatch."));
        _output.WriteLine("Topology binding is not performed by this census; no missing-target count is claimed.");

        Assert.True(duration.TimelineChecked > 0, "No file was measured; the census produced no duration evidence.");

        if (!census.CorpusIsDocumented)
        {
            _output.WriteLine(
                "Install version differs from the documented corpus; the exact corpus grid and timeline counts are not asserted.");
            return;
        }

        Assert.Equal(ExpectedTimelineCheckedFiles, duration.TimelineChecked);
        Assert.Equal(ExpectedTimelineHeldFiles, duration.TimelineHeld);
        Assert.Equal(ExpectedPerTreeCheckedTrees, duration.PerTreeChecked);
        Assert.Equal(ExpectedPerTreeHeldTrees, duration.PerTreeHeld);
        Assert.True(
            duration.MaxTimelineDelta < TimelineEqualityTolerance,
            Invariant($"Largest root-versus-longest delta {duration.MaxTimelineDelta:R} s reaches the {TimelineEqualityTolerance} criterion."));

        // The probe's sampling scope is reproduced exactly: same stride, same ordinal order,
        // same first-root-track scope, same tolerance and comparison grids.
        Assert.Equal(ExpectedSampleValues, duration.SampleValueCount);
        Assert.Equal(ExpectedSampleGrid30, duration.SampleGrid30);
        Assert.Equal(ExpectedSampleGrid20, duration.SampleGrid20);
        Assert.Equal(ExpectedSampleGrid15, duration.SampleGrid15);

        // Full-corpus grid measurement: every root-track key time lies on the 1/30 s grid, the
        // 1/20 s and 1/15 s grids match far fewer.
        Assert.Equal(ExpectedRootKeyValues, duration.RootKeyValueCount);
        Assert.Equal(duration.RootKeyValueCount, duration.RootKeyGrid30);
        Assert.Equal(ExpectedRootKeyGrid20, duration.RootKeyGrid20);
        Assert.Equal(ExpectedRootKeyGrid15, duration.RootKeyGrid15);
        Assert.Equal(ExpectedAllKeyValues, duration.AllKeyValueCount);
        Assert.Equal(duration.AllKeyValueCount, duration.AllKeyGrid30);
        Assert.Equal(ExpectedAllKeyGrid20, duration.AllKeyGrid20);
        Assert.Equal(ExpectedAllKeyGrid15, duration.AllKeyGrid15);
    }

    private static CensusResult ComputeCensus()
    {
        var installRoot = RonInstall.GetRoot();
        var fileSystem = RonInstall.CreateFileSystem();
        var paths = fileSystem
            .GetFilesInDirectory(string.Empty, "*.bha", SearchOption.AllDirectories)
            .Select(entry => RonPathNormalizer.Normalize(entry.FilePath))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        var entries = new List<CensusEntry>(paths.Count);
        var anomalies = new List<string>();
        var sampleTimes = new List<float>();
        var rootTimes = new List<float>();
        var allTimes = new List<float>();
        var timelineChecked = 0;
        var timelineHeld = 0;
        var perTreeChecked = 0;
        var perTreeHeld = 0;
        double maxTimelineDelta = 0;

        for (var index = 0; index < paths.Count; index++)
        {
            var path = paths[index];
            var bytes = ReadBytes(fileSystem, path);

            BhaFile? file = null;
            BigHugeGamesChunkException? classified = null;
            try
            {
                file = BhaFile.Read(bytes, path);
            }
            catch (BigHugeGamesChunkException caught)
            {
                classified = caught;
            }
            catch (Exception caught)
            {
                // The reader reports every classified failure through a
                // BigHugeGamesChunkException subclass; anything else is not one of the
                // classified outcomes and must not pass silently.
                anomalies.Add($"{path}: unclassified {caught.GetType().Name}: {caught.Message}");
            }

            ExternalImportStatus status;
            string reason;
            string? exceptionMessage = null;
            SurveyResult? survey = null;
            var evidence = new List<string>
            {
                "c14c BHA census per-file evidence",
                $"path: {path}",
                $"size_bytes: {bytes.Length}",
                "reader: BhaFile.Read (production reader, src/Panopticon.FileFormats.BigHugeGames)",
            };

            List<float> entryRootTimes;
            List<float> entryAllTimes;
            double firstRootSum = 0;
            double globalLongest = 0;

            if (file is not null)
            {
                var trackSums = file.Tracks.Select(TrackKeySum).ToArray();
                firstRootSum = trackSums[0];
                globalLongest = trackSums.Max();
                entryRootTimes = file.Tracks[0].Keys.Select(key => key.Time).ToList();
                entryAllTimes = file.Tracks.SelectMany(track => track.Keys).Select(key => key.Time).ToList();

                var reasons = file.Diagnostics
                    .Select(diagnostic => diagnostic.Reason)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                status = reasons.Length > 0 ? ExternalImportStatus.ImportedWithDiagnostics : ExternalImportStatus.Imported;
                reason = string.Join(";", reasons);

                evidence.Add($"outcome: {status}");
                evidence.Add(reason.Length > 0 ? $"reason: {reason}" : "reason: (none)");
                evidence.Add(Invariant($"duration_s: {file.Duration:R}"));
                evidence.Add($"tracks: {file.Tracks.Count}");
                evidence.Add($"root_keys: {entryRootTimes.Count}");
                evidence.Add(Invariant($"root_key_sum_s: {firstRootSum:R}"));
                evidence.Add(Invariant($"longest_track_sum_s: {globalLongest:R}"));
                evidence.Add(Invariant($"timeline_delta_s: {Math.Abs(firstRootSum - globalLongest):R}"));
                evidence.Add($"root_key_grids_30_20_15: {GridCounts(entryRootTimes)}");
                if (file.Diagnostics.Count > 0)
                {
                    evidence.Add($"diagnostics: {file.Diagnostics.Count}");
                    foreach (var diagnostic in file.Diagnostics)
                    {
                        evidence.Add($"  {diagnostic.Reason} {diagnostic.ChunkPath} {diagnostic.Message}");
                    }
                }

                perTreeChecked++;
                perTreeHeld += CountTimelineHeld(firstRootSum, globalLongest, ref maxTimelineDelta);
            }
            else if (classified is not null)
            {
                (status, reason) = classified switch
                {
                    BigHugeGamesUnsupportedException => (ExternalImportStatus.Unsupported, classified.Reason),
                    _ => (ExternalImportStatus.Failed, classified.Reason),
                };
                exceptionMessage = classified.Message;

                evidence.Add($"outcome: {status}");
                evidence.Add($"reason: {reason}");
                evidence.Add($"exception: {classified.Message}");

                // The reader rejected the clip before exposing any key data; the survey walks
                // the production chunk reader to measure what the classification refused. It
                // records evidence only and never classifies.
                survey = TrySurvey(bytes, path);
                AppendSurveyEvidence(evidence, survey);
                if (survey.Error is null)
                {
                    entryRootTimes = survey.FirstRootKeyTimes.ToList();
                    entryAllTimes = survey.AllKeyTimes.ToList();
                    firstRootSum = survey.FirstRootSum;
                    globalLongest = survey.GlobalLongestSum;
                    foreach (var tree in survey.Trees)
                    {
                        perTreeChecked++;
                        perTreeHeld += CountTimelineHeld(tree.RootKeySum, tree.LongestTrackSum, ref maxTimelineDelta);
                    }
                }
                else
                {
                    entryRootTimes = [];
                    entryAllTimes = [];
                }
            }
            else
            {
                status = ExternalImportStatus.Failed;
                reason = "unclassified_exception";
                evidence.Add("outcome: Failed");
                evidence.Add("reason: unclassified_exception");
                entryRootTimes = [];
                entryAllTimes = [];
            }

            if (file is not null || (survey is not null && survey.Error is null))
            {
                timelineChecked++;
                timelineHeld += CountTimelineHeld(firstRootSum, globalLongest, ref maxTimelineDelta);
            }

            if (index % SampleStride == 0)
            {
                sampleTimes.AddRange(entryRootTimes);
            }

            rootTimes.AddRange(entryRootTimes);
            allTimes.AddRange(entryAllTimes);

            entries.Add(new CensusEntry(
                path,
                bytes.Length,
                status,
                reason,
                exceptionMessage,
                file?.Diagnostics ?? [],
                survey,
                string.Join("\n", evidence) + "\n"));
        }

        var duration = new DurationEvidence(
            sampleTimes.Count,
            CountOnGrid(sampleTimes, 30),
            CountOnGrid(sampleTimes, 20),
            CountOnGrid(sampleTimes, 15),
            rootTimes.Count,
            CountOnGrid(rootTimes, 30),
            CountOnGrid(rootTimes, 20),
            CountOnGrid(rootTimes, 15),
            allTimes.Count,
            CountOnGrid(allTimes, 30),
            CountOnGrid(allTimes, 20),
            CountOnGrid(allTimes, 15),
            timelineChecked,
            timelineHeld,
            perTreeChecked,
            perTreeHeld,
            maxTimelineDelta);

        var version = ReadInstallVersion(fileSystem);
        return new CensusResult(
            installRoot,
            version,
            string.Equals(version, DocumentedVersion, StringComparison.Ordinal),
            paths,
            entries,
            anomalies,
            duration);
    }

    /// <summary>
    /// Independent survey of a clip the production reader rejected: walks the strict production
    /// chunk reader over the same bytes with a BHA-permissive payload resolver, and measures the
    /// per-root track trees and chunk 10 record counts the reader refuses to expose. Any
    /// structural deviation is reported as a survey error, never as a classification.
    /// </summary>
    private static SurveyResult TrySurvey(byte[] data, string path)
    {
        try
        {
            return SurveyClip(data, path);
        }
        catch (Exception exception)
            when (exception is BigHugeGamesChunkException or InvalidOperationException or OverflowException)
        {
            return new SurveyResult(
                [],
                [],
                [],
                0,
                0,
                [],
                [],
                $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private static SurveyResult SurveyClip(byte[] data, string path)
    {
        var root = BigHugeGamesChunk.ReadTree(data, SurveyPayloadLength, path, diagnostics: null);

        var trees = new List<SurveyTree>();
        var chunk10RecordCounts = new List<int>();
        var allTimes = new List<float>();
        var allSums = new List<double>();
        float[] firstRootKeyTimes = [];

        foreach (var child in root.Children)
        {
            if (child.Skipped)
            {
                continue;
            }

            if (child.Id == TrackChunkId)
            {
                var trackTimes = new List<float[]>();
                CollectSurveyTracks(child, data, trackTimes, path);
                var sums = trackTimes.Select(times => SumKeys(times)).ToArray();
                if (trees.Count == 0)
                {
                    firstRootKeyTimes = trackTimes[0];
                }

                allTimes.AddRange(trackTimes.SelectMany(times => times));
                allSums.AddRange(sums);
                trees.Add(new SurveyTree(trackTimes.Count, trackTimes[0].Length, sums[0], sums.Max()));
            }
            else if (child.Id == RecordsChunkId)
            {
                chunk10RecordCounts.Add(
                    (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(child.Offset + BigHugeGamesChunk.HeaderSize)));
            }
        }

        return new SurveyResult(
            root.Children
                .Select(child => child.Skipped
                    ? $"{child.Id} (skipped)"
                    : child.Id.ToString(CultureInfo.InvariantCulture))
                .ToArray(),
            trees,
            chunk10RecordCounts,
            trees.Count > 0 ? trees[0].RootKeySum : 0,
            allSums.Count > 0 ? allSums.Max() : 0,
            firstRootKeyTimes,
            allTimes.ToArray(),
            Error: null);
    }

    private static void CollectSurveyTracks(BigHugeGamesChunk track, byte[] data, List<float[]> trackTimes, string path)
    {
        var children = track.Children.Where(child => !child.Skipped).ToList();
        if (children.Count == 0 || children[0].Id != KeysChunkId)
        {
            throw new InvalidOperationException(
                $"Survey of '{path}': track {track.ChunkPath} does not start with a keys chunk (ids {DescribeIds(track.Children)}).");
        }

        trackTimes.Add(SurveyKeyTimes(data, children[0], path));
        for (var i = 1; i < children.Count; i++)
        {
            if (children[i].Id != TrackChunkId)
            {
                throw new InvalidOperationException(
                    $"Survey of '{path}': track child {i} of {track.ChunkPath} has id {children[i].Id}; only keys ({KeysChunkId}) first and child tracks ({TrackChunkId}) are measured.");
            }

            CollectSurveyTracks(children[i], data, trackTimes, path);
        }
    }

    private static float[] SurveyKeyTimes(byte[] data, BigHugeGamesChunk keysChunk, string path)
    {
        var payloadStart = keysChunk.Offset + BigHugeGamesChunk.HeaderSize;
        var keyCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(payloadStart));
        if (keyCount < 0)
        {
            throw new InvalidOperationException(
                $"Survey of '{path}': keys chunk {keysChunk.ChunkPath} declares a negative key count {keyCount}.");
        }

        var times = new float[keyCount];
        for (var i = 0; i < keyCount; i++)
        {
            times[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(payloadStart + 4 + i * KeyRecordSize));
        }

        return times;
    }

    /// <summary>
    /// Payload length resolver of the survey walk: the same framing rules the production reader
    /// applies to known chunk ids, extended to measure a clip that carries the root-level
    /// structures the reader refuses (extra roots, chunk 10). Unknown ids are skipped as blocks.
    /// </summary>
    private static int SurveyPayloadLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
        => context.Id switch
        {
            RootChunkId or TrackChunkId => 0,
            KeysChunkId => payload.Length,
            RecordsChunkId => SurveyRecordsLength(payload, context),
            _ => -1,
        };

    private static int SurveyRecordsLength(ReadOnlySpan<byte> payload, BigHugeGamesChunkContext context)
    {
        if (payload.Length < 4)
        {
            throw new BigHugeGamesMalformedException(
                "count_truncated",
                $"Chunk {RecordsChunkId} payload of {payload.Length} bytes is too small for the u32 record count.",
                context.FilePath,
                context.Id,
                context.Offset,
                context.Size,
                context.ChunkPath);
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        var needed = 4 + (long)count * RecordBlockSize;
        if (needed > payload.Length)
        {
            throw new BigHugeGamesMalformedException(
                "count_overruns_payload",
                $"Chunk {RecordsChunkId} record count {count} needs {needed} bytes but the chunk payload is {payload.Length} bytes.",
                context.FilePath,
                context.Id,
                context.Offset,
                context.Size,
                context.ChunkPath);
        }

        return (int)needed;
    }

    private static void AppendSurveyEvidence(List<string> evidence, SurveyResult survey)
    {
        if (survey.Error is { } error)
        {
            evidence.Add($"survey_error: {error}");
            return;
        }

        evidence.Add($"survey_root_children: {string.Join(", ", survey.RootChildIds)}");
        for (var i = 0; i < survey.Trees.Count; i++)
        {
            var tree = survey.Trees[i];
            evidence.Add(Invariant(
                $"survey_tree[{i}]: tracks={tree.TrackCount} root_keys={tree.RootKeyCount} root_sum_s={tree.RootKeySum:R} longest_track_sum_s={tree.LongestTrackSum:R}"));
        }

        if (survey.Chunk10RecordCounts.Count > 0)
        {
            evidence.Add($"survey_chunk10_records: {string.Join(", ", survey.Chunk10RecordCounts)}");
        }

        evidence.Add(Invariant(
            $"survey_first_root_sum_eq_global_longest: {Math.Abs(survey.FirstRootSum - survey.GlobalLongestSum) < TimelineEqualityTolerance} (delta {Math.Abs(survey.FirstRootSum - survey.GlobalLongestSum):R})"));
    }

    private static double TrackKeySum(BhaTrack track)
    {
        double sum = 0;
        foreach (var key in track.Keys)
        {
            sum += key.Time;
        }

        return sum;
    }

    private static double SumKeys(float[] times)
    {
        double sum = 0;
        foreach (var time in times)
        {
            sum += time;
        }

        return sum;
    }

    private static int CountTimelineHeld(double firstRootSum, double longestSum, ref double maxTimelineDelta)
    {
        var delta = Math.Abs(firstRootSum - longestSum);
        maxTimelineDelta = Math.Max(maxTimelineDelta, delta);
        return delta < TimelineEqualityTolerance ? 1 : 0;
    }

    private static int CountOnGrid(IReadOnlyList<float> times, double divisions)
    {
        var count = 0;
        foreach (var time in times)
        {
            var value = (double)time;
            if (Math.Abs(value - Math.Round(value * divisions) / divisions) < GridTolerance)
            {
                count++;
            }
        }

        return count;
    }

    private static string GridCounts(IReadOnlyList<float> times)
        => Invariant($"{CountOnGrid(times, 30)}/{times.Count} {CountOnGrid(times, 20)}/{times.Count} {CountOnGrid(times, 15)}/{times.Count}");

    private static byte[] ReadBytes(DiskFileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path);
        Assert.NotNull(entry);
        using var stream = entry!.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        return buffered.ToArray();
    }

    private static string? ReadInstallVersion(FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(RonDefinition.VersionMarkerPath);
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        return System.Xml.Linq.XElement.Load(stream).Element("VERSION")?.Attribute("current_version")?.Value;
    }

    private static string DescribeIds(IReadOnlyList<BigHugeGamesChunk> chunks)
        => string.Join(", ", chunks.Select(child => child.Skipped ? $"{child.Id} (skipped)" : child.Id.ToString()));

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Creates and returns a unique run directory under <paramref name="parent"/>. A candidate
    /// name from the local timestamp and a random suffix is retried while it exists; no existing
    /// directory or file is ever removed, renamed, or opened for writing.
    /// </summary>
    private static DirectoryInfo CreateRunDirectory(string parent)
    {
        Directory.CreateDirectory(parent);
        while (true)
        {
            var name = Invariant(
                $"c14c-bha-run-{DateTime.Now:yyyyMMdd'T'HHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}");
            var path = Path.Combine(parent, name);
            if (Directory.Exists(path))
            {
                continue;
            }

            return Directory.CreateDirectory(path);
        }
    }

    private static string EvidenceDirectory
        => Environment.GetEnvironmentVariable(EvidenceDirectoryEnvironmentVariable) is { Length: > 0 } configured
            ? configured
            : DefaultEvidenceDirectory;

    /// <summary>
    /// Creates a fresh run directory inside <paramref name="parent"/>: a name built from the
    /// local timestamp and a random suffix is used only if it does not exist yet, so the run
    /// directory is always newly created. Nothing pre-existing is removed, and file writes use
    /// create-new semantics, so repeated and concurrent runs never modify prior evidence.
    /// </summary>
    private static string WritePerFileEvidence(CensusResult census)
    {
        var runDirectory = CreateRunDirectory(EvidenceDirectory);
        for (var i = 0; i < census.Entries.Count; i++)
        {
            var entry = census.Entries[i];
            var name = $"{EvidenceFilePrefix}{i:0000}-{entry.Path.Replace('/', '_')}.txt";
            WriteNewText(Path.Combine(runDirectory.FullName, name), entry.EvidenceText);
        }

        return runDirectory.FullName;
    }

    private static string WriteSummaryEvidence(CensusResult census, string runDirectory, int evidenceFileCount)
    {
        var statusCounts = census.Entries
            .GroupBy(entry => entry.Status)
            .ToDictionary(group => group.Key, group => group.Count());
        var reasonCounts = census.Entries
            .Where(entry => entry.Reason.Length > 0)
            .GroupBy(entry => entry.Reason, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var duration = census.Duration;

        var lines = new List<string>
        {
            "c14c BHA census summary",
            $"install_root: {census.InstallRoot}",
            $"version: {census.Version ?? "<missing>"}",
            $"documented_corpus: {census.CorpusIsDocumented}",
            $"enumerated: {census.Paths.Count} .bha files (case-insensitive, recursive, ordinal path order)",
            "production_reader: BhaFile.Read (src/Panopticon.FileFormats.BigHugeGames)",
            $"outcomes: Imported={statusCounts.GetValueOrDefault(ExternalImportStatus.Imported)}, ImportedWithDiagnostics={statusCounts.GetValueOrDefault(ExternalImportStatus.ImportedWithDiagnostics)}, Unsupported={statusCounts.GetValueOrDefault(ExternalImportStatus.Unsupported)}, Failed={statusCounts.GetValueOrDefault(ExternalImportStatus.Failed)}",
            $"anomalies: {census.Anomalies.Count}",
            "reason_counts:",
        };

        foreach (var (reason, count) in reasonCounts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            lines.Add($"  {reason}: {count}");
        }

        var multiRoot = census.Entries
            .Where(entry => entry.Status == ExternalImportStatus.Unsupported && entry.Reason == MultiRootReason)
            .ToList();
        lines.Add($"multi_root_files ({multiRoot.Count}):");
        foreach (var entry in multiRoot)
        {
            var trees = entry.Survey is null
                ? "(no survey)"
                : string.Join(
                    ", ",
                    entry.Survey.Trees.Select(tree => Invariant($"tracks={tree.TrackCount} root_sum={tree.RootKeySum:R}")));
            lines.Add($"  {entry.Path} trees={entry.Survey?.Trees.Count ?? 0} per_root: {trees}");
        }

        var chunk10 = census.Entries
            .Where(entry => entry.Status == ExternalImportStatus.Unsupported && entry.Reason == Chunk10Reason)
            .ToList();
        lines.Add($"chunk10_files ({chunk10.Count}):");
        foreach (var entry in chunk10)
        {
            lines.Add(
                $"  {entry.Path} records={string.Join(", ", entry.Survey?.Chunk10RecordCounts ?? [])}");
        }

        var diagnosticsEntries = census.Entries
            .Where(entry => entry.Status == ExternalImportStatus.ImportedWithDiagnostics)
            .ToList();
        lines.Add(
            $"records_past_key_count_files ({diagnosticsEntries.Count} files, {diagnosticsEntries.Sum(entry => entry.Diagnostics.Count)} extra key chunks):");
        foreach (var entry in diagnosticsEntries)
        {
            lines.Add($"  {entry.Path} extra_key_chunks={entry.Diagnostics.Count}");
        }

        var failed = census.Entries.Where(entry => entry.Status == ExternalImportStatus.Failed).ToList();
        lines.Add($"failed_files ({failed.Count}):");
        foreach (var entry in failed)
        {
            lines.Add($"  {entry.Path} reason={entry.Reason} {entry.ExceptionMessage ?? "(no exception detail)"}");
        }

        lines.Add(
            Invariant($"timeline_support: first-root key sum equals longest track sum in {duration.TimelineHeld} of {duration.TimelineChecked} measured files, per-tree {duration.PerTreeHeld} of {duration.PerTreeChecked}, max delta {duration.MaxTimelineDelta:R} s (criterion < {TimelineEqualityTolerance}; the reader classifies its own tolerance violations Failed with timeline_sum_mismatch)"));
        lines.Add(
            "grid_support: |t - round(t * G) / G| < 5e-4 (OP #1257 probe criterion); the grid match alone does not separate durations from absolute times");
        lines.Add(
            Invariant($"  probe sample (every {SampleStride}th file, ordinal order): values={duration.SampleValueCount} grid30={duration.SampleGrid30} ({Percent(duration.SampleGrid30, duration.SampleValueCount)}) grid20={duration.SampleGrid20} ({Percent(duration.SampleGrid20, duration.SampleValueCount)}) grid15={duration.SampleGrid15} ({Percent(duration.SampleGrid15, duration.SampleValueCount)})"));
        lines.Add(
            Invariant($"  full corpus first-root keys: values={duration.RootKeyValueCount} grid30={duration.RootKeyGrid30} ({Percent(duration.RootKeyGrid30, duration.RootKeyValueCount)}) grid20={duration.RootKeyGrid20} ({Percent(duration.RootKeyGrid20, duration.RootKeyValueCount)}) grid15={duration.RootKeyGrid15} ({Percent(duration.RootKeyGrid15, duration.RootKeyValueCount)})"));
        lines.Add(
            Invariant($"  full corpus all track keys: values={duration.AllKeyValueCount} grid30={duration.AllKeyGrid30} ({Percent(duration.AllKeyGrid30, duration.AllKeyValueCount)}) grid20={duration.AllKeyGrid20} ({Percent(duration.AllKeyGrid20, duration.AllKeyValueCount)}) grid15={duration.AllKeyGrid15} ({Percent(duration.AllKeyGrid15, duration.AllKeyValueCount)})"));
        lines.Add("duration_interpretation: inferred, not proven (deep dive section 2.5); grid and structural evidence only");
        lines.Add("topology_binding: not performed by this census; no missing-target count is claimed");
        lines.Add(
            "unsupported_evidence: independent survey over the production chunk reader measured per-root track trees and chunk 10 record counts for every reader-rejected clip");
        lines.Add($"run_directory: {runDirectory}");
        lines.Add($"evidence_files: {evidenceFileCount} per-file entries in {runDirectory}");

        var summaryPath = Path.Combine(runDirectory, SummaryEvidenceName);
        WriteNewText(summaryPath, string.Join("\n", lines) + "\n");
        return summaryPath;
    }

    private static string Percent(int part, int total)
        => total == 0 ? "n/a" : Invariant($"{100.0 * part / total:F2}%");

    /// <summary>
    /// Writes with create-new semantics: an existing path throws instead of being overwritten,
    /// so no run can ever replace another run's evidence.
    /// </summary>
    private static void WriteNewText(string path, string contents)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream);
        writer.Write(contents);
    }

    private sealed record CensusEntry(
        string Path,
        long SizeBytes,
        ExternalImportStatus Status,
        string Reason,
        string? ExceptionMessage,
        IReadOnlyList<BigHugeGamesDiagnostic> Diagnostics,
        SurveyResult? Survey,
        string EvidenceText);

    private sealed record CensusResult(
        string InstallRoot,
        string? Version,
        bool CorpusIsDocumented,
        IReadOnlyList<string> Paths,
        IReadOnlyList<CensusEntry> Entries,
        IReadOnlyList<string> Anomalies,
        DurationEvidence Duration);

    /// <summary>
    /// Corpus-wide duration-interpretation measurements. Sample* covers the probe's scope (every
    /// fourth file in ordinal order, first-root-track keys only); RootKey* covers every file's
    /// first-root-track keys; AllKey* covers every key of every track including the extra roots
    /// of the multi-root files. Grid* counts times within the 5e-4 tolerance of a 1/30, 1/20, or
    /// 1/15 s multiple.
    /// </summary>
    private sealed record DurationEvidence(
        int SampleValueCount,
        int SampleGrid30,
        int SampleGrid20,
        int SampleGrid15,
        int RootKeyValueCount,
        int RootKeyGrid30,
        int RootKeyGrid20,
        int RootKeyGrid15,
        int AllKeyValueCount,
        int AllKeyGrid30,
        int AllKeyGrid20,
        int AllKeyGrid15,
        int TimelineChecked,
        int TimelineHeld,
        int PerTreeChecked,
        int PerTreeHeld,
        double MaxTimelineDelta);

    /// <summary>One root track tree measured by the survey of a reader-rejected clip.</summary>
    private sealed record SurveyTree(int TrackCount, int RootKeyCount, double RootKeySum, double LongestTrackSum);

    /// <summary>
    /// Survey measurement of one reader-rejected clip: root child ids, per-root track trees,
    /// chunk 10 record counts, and the key times the reader refused to expose. Error is set when
    /// the survey could not measure the clip; it never carries a classification.
    /// </summary>
    private sealed record SurveyResult(
        IReadOnlyList<string> RootChildIds,
        IReadOnlyList<SurveyTree> Trees,
        IReadOnlyList<int> Chunk10RecordCounts,
        double FirstRootSum,
        double GlobalLongestSum,
        IReadOnlyList<float> FirstRootKeyTimes,
        IReadOnlyList<float> AllKeyTimes,
        string? Error);

    private sealed record ExpectedMultiRoot(string Path, int[] RootTrackCounts);

    private sealed record ExpectedChunk10(string Path, int Records);
}
