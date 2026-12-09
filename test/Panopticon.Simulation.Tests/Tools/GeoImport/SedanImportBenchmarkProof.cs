using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Panopticon.Benchmarks.Simulation;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Runs the B4b consumer adapter over one import manifest for a fixed number of import-only repeats under
/// finite bounds. Artifacts are written before any check is evaluated, and a violated check is a string in
/// <see cref="SedanImportBenchmarkProofResult.FailedChecks"/>, never an exception. Bounds are enforced by
/// cancelling the import through the runtime seam; the adapter itself is unchanged.
/// </summary>
internal static class SedanImportBenchmarkProof
{
    private const int ExpectedStageSummaryCount = 6;
    private const string StageSummaryFileName = "stage-summary.json";
    private const string RunRecordFileName = "b1-run-record.json";
    private const string SucceededOutcome = "succeeded";
    private const string MountsPath = "/proc/mounts";

    /// <summary>Runs the adapter, writes the stage summary and the B1 run record, and evaluates the checks.</summary>
    public static SedanImportBenchmarkProofResult Run(SedanImportBenchmarkInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputs.Scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputs.ManifestPath);
        ArgumentNullException.ThrowIfNull(inputs.TextureMap);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputs.MapName);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputs.ArtifactsDirectory);
        ArgumentOutOfRangeException.ThrowIfLessThan(inputs.Repeats, 2);

        if (inputs.StageBound <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(inputs), inputs.StageBound, "The stage bound must be positive.");
        }

        if (inputs.RunBound <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(inputs), inputs.RunBound, "The run bound must be positive.");
        }

        Directory.CreateDirectory(inputs.ArtifactsDirectory);
        var total = Stopwatch.StartNew();
        var plan = new B4bConsumerPlan(inputs.ManifestPath, MapName: inputs.MapName, TextureMap: inputs.TextureMap, SkirmishSlots: null, Repeats: inputs.Repeats);
        var runtime = new BoundImportRuntime(inputs.StageBound, inputs.RunBound);
        B4bConsumerRun run;

        try
        {
            run = B4bConsumerBenchmark.Run(plan, runtime, runtime.StageStarting);
        }
        finally
        {
            runtime.Dispose();
        }

        var boundFacts = runtime.Facts();
        var stageSummaryPath = Path.Combine(inputs.ArtifactsDirectory, StageSummaryFileName);
        var runRecordPath = Path.Combine(inputs.ArtifactsDirectory, RunRecordFileName);
        B4bConsumerRunJson.WriteTo(run, plan, stageSummaryPath);
        BenchmarkReportWriter.WriteJson(run.Record, runRecordPath);

        var outcome = AdapterOutcome(run.Observations);
        var storageNotes = new[]
        {
            ReadStorageNote("manifest directory", Path.GetDirectoryName(Path.GetFullPath(inputs.ManifestPath))!),
            ReadStorageNote("temporary directory", Path.GetTempPath()),
        };
        var failedChecks = EvaluateChecks(run, outcome, boundFacts);

        return new SedanImportBenchmarkProofResult
        {
            Scope = inputs.Scope,
            ArtifactsDirectory = inputs.ArtifactsDirectory,
            StageSummaryPath = stageSummaryPath,
            RunRecordPath = runRecordPath,
            Repeats = inputs.Repeats,
            Outcome = outcome,
            SuccessSummaryPublished = run.AllRepeatsSucceeded,
            Observations = run.Observations,
            StageSummaries = run.StageSummaries,
            ProcessPeakWorkingSetBytes = run.ProcessPeakWorkingSetBytes,
            BoundFacts = boundFacts,
            TotalElapsedMs = total.Elapsed.TotalMilliseconds,
            Environment = run.Record.Environment ?? throw new InvalidOperationException("The adapter run record carries no environment."),
            StorageNotes = storageNotes,
            FailedChecks = failedChecks,
            AllPassed = failedChecks.Count == 0,
        };
    }

    /// <summary>Outcome as <see cref="B4bConsumerRunJson"/> names it: succeeded, cancelled, failed, or mixed.</summary>
    private static string AdapterOutcome(IReadOnlyList<B4bRepeatObservation> observations)
    {
        if (observations.All(o => o.Succeeded))
        {
            return SucceededOutcome;
        }

        if (observations.All(o => !o.Succeeded))
        {
            return observations.Any(o => o.Cancelled) ? "cancelled" : "failed";
        }

        return "mixed";
    }

    private static IReadOnlyList<string> EvaluateChecks(B4bConsumerRun run, string outcome, SedanImportBenchmarkBoundFacts bounds)
    {
        var failed = new List<string>();

        if (outcome != SucceededOutcome)
        {
            failed.Add($"adapter outcome is {outcome}, not {SucceededOutcome}");
        }

        if (!run.AllRepeatsSucceeded)
        {
            failed.Add("not every repeat succeeded");
        }

        foreach (var observation in run.Observations)
        {
            if (observation.Cancelled)
            {
                failed.Add($"repeat {observation.Repeat} cancelled at {observation.CancelledAt?.ToString() ?? "an unrecorded stage"}");
            }

            if (!observation.TempDirectoriesRemoved)
            {
                failed.Add($"repeat {observation.Repeat} left temporary directories behind");
            }
        }

        var succeeded = run.Observations.Where(o => o.Succeeded).ToList();

        if (succeeded.Count > 1)
        {
            if (succeeded.Any(o => o.DocumentHeightNodeCount != succeeded[0].DocumentHeightNodeCount))
            {
                failed.Add("document height node count differs across succeeded repeats");
            }

            if (succeeded.Any(o => o.DocumentObjectCount != succeeded[0].DocumentObjectCount))
            {
                failed.Add("document object count differs across succeeded repeats");
            }
        }

        if (run.AllRepeatsSucceeded && run.StageSummaries.Count != ExpectedStageSummaryCount)
        {
            failed.Add($"stage summary count is {run.StageSummaries.Count}, expected {ExpectedStageSummaryCount}");
        }

        switch (bounds.Trigger)
        {
            case SedanImportBenchmarkBoundTrigger.Stage:
                failed.Add($"stage bound fired in {bounds.TriggeredStage} after {bounds.TriggeredAfterSeconds:F3} s");
                break;
            case SedanImportBenchmarkBoundTrigger.Run:
                failed.Add($"run bound fired after {bounds.TriggeredAfterSeconds:F3} s");
                break;
        }

        return failed;
    }

    /// <summary>Best-effort device and file-system type of the mount that holds <paramref name="path"/>; null outside Linux.</summary>
    private static SedanImportBenchmarkStorageNote ReadStorageNote(string name, string path)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(MountsPath))
        {
            return new SedanImportBenchmarkStorageNote(name, null, null);
        }

        try
        {
            var full = Path.GetFullPath(path);
            string? device = null;
            string? fileSystem = null;
            var bestLength = -1;

            foreach (var line in File.ReadLines(MountsPath))
            {
                var fields = line.Split(' ');
                if (fields.Length < 3)
                {
                    continue;
                }

                // Mount points escape spaces as \040; the root mount trims to the empty prefix.
                var mount = fields[1].Replace(@"\040", " ", StringComparison.Ordinal).TrimEnd('/');
                var matches = full == mount || full.StartsWith(mount + "/", StringComparison.Ordinal);
                if (!matches || mount.Length <= bestLength)
                {
                    continue;
                }

                bestLength = mount.Length;
                device = fields[0];
                fileSystem = fields[2];
            }

            return new SedanImportBenchmarkStorageNote(name, device, fileSystem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SedanImportBenchmarkStorageNote(name, null, null);
        }
    }

    /// <summary>
    /// Bound enforcement seam. The run bound limits the time from the start of the first repeat across all repeats;
    /// the stage bound limits any single import stage. Each stage start arms a one-shot timer; the first bound to
    /// fire cancels the import and is recorded with its time from the first repeat's start. Every trigger is written
    /// under the gate, so a late callback cannot overwrite it.
    /// </summary>
    private sealed class BoundImportRuntime : IB4bImportRuntime, IDisposable
    {
        private readonly object _gate = new();
        private readonly TimeSpan _stageBound;
        private readonly TimeSpan _runBound;
        private readonly CancellationTokenSource _source = new();
        private CancellationTokenRegistration _registration;
        private StageArm? _armed;
        private Timer? _armedTimer;
        private long _runStart;
        private bool _started;
        private SedanImportBenchmarkBoundTrigger _trigger;
        private string? _triggeredStage;
        private double? _triggeredAfterSeconds;
        private bool _disposed;

        public BoundImportRuntime(TimeSpan stageBound, TimeSpan runBound)
        {
            _stageBound = stageBound;
            _runBound = runBound;
        }

        /// <summary>
        /// Runs one repeat. The run clock starts with the first repeat; each repeat re-arms the run bound for the
        /// time remaining on that clock, so the bound limits the whole run rather than each repeat.
        /// </summary>
        public WorldBuilderGeospatialImportResult Run(WorldBuilderGeospatialImportOptions options, CancellationToken cancellationToken, IProgress<GeospatialImportProgress> progress)
        {
            if (!_started)
            {
                _runStart = Stopwatch.GetTimestamp();
                _started = true;
            }

            var remaining = _runBound - Stopwatch.GetElapsedTime(_runStart);
            _registration.Dispose();
            _registration = _source.Token.Register(OnCancelled);

            if (remaining > TimeSpan.Zero)
            {
                _source.CancelAfter(remaining);
            }
            else
            {
                _source.Cancel();
            }

            return WorldBuilderGeospatialImporter.Run(options, _source.Token, progress);
        }

        /// <summary>Arms the stage bound for <paramref name="name"/>; the end-to-end bracket is not a stage.</summary>
        public void StageStarting(string name)
        {
            if (name == B4bConsumerBenchmark.EndToEndStage)
            {
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _armedTimer?.Dispose();
                var arm = new StageArm(name);
                _armed = arm;
                _armedTimer = new Timer(OnStageBound, arm, _stageBound, Timeout.InfiniteTimeSpan);
            }
        }

        public SedanImportBenchmarkBoundFacts Facts()
        {
            lock (_gate)
            {
                return new SedanImportBenchmarkBoundFacts(_trigger, _triggeredStage, _triggeredAfterSeconds);
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _armedTimer?.Dispose();
                _armedTimer = null;
            }

            // Outside the gate: disposing the registration waits for a running OnCancelled, which takes the gate.
            _registration.Dispose();
            _source.Dispose();
        }

        private void OnStageBound(object? state)
        {
            lock (_gate)
            {
                // A timer superseded by a later stage start must not record a trigger for the wrong stage.
                if (_disposed || _trigger != SedanImportBenchmarkBoundTrigger.None || state is not StageArm arm || !ReferenceEquals(arm, _armed))
                {
                    return;
                }

                Record(SedanImportBenchmarkBoundTrigger.Stage, arm.Name);
                _source.Cancel();
            }
        }

        private void OnCancelled()
        {
            lock (_gate)
            {
                if (_trigger == SedanImportBenchmarkBoundTrigger.None)
                {
                    Record(SedanImportBenchmarkBoundTrigger.Run, null);
                }
            }
        }

        private void Record(SedanImportBenchmarkBoundTrigger trigger, string? stage)
        {
            _trigger = trigger;
            _triggeredStage = stage;
            _triggeredAfterSeconds = Stopwatch.GetElapsedTime(_runStart).TotalSeconds;
        }

        private sealed record StageArm(string Name);
    }
}

/// <summary>Inputs of one import benchmark run. Repeats must be at least 2; bounds must be positive.</summary>
internal sealed record SedanImportBenchmarkInputs
{
    /// <summary>Proof scope, recorded on the receipt.</summary>
    public required string Scope { get; init; }

    /// <summary>Import manifest; the adapter runs on this file.</summary>
    public required string ManifestPath { get; init; }

    /// <summary>Texture map forwarded to every import.</summary>
    public required PreviewTextureMap TextureMap { get; init; }

    /// <summary>Map name forwarded to every import.</summary>
    public required string MapName { get; init; }

    /// <summary>Directory receiving stage-summary.json and b1-run-record.json; created when missing.</summary>
    public required string ArtifactsDirectory { get; init; }

    /// <summary>Import-only repeats; at least 2 so the stage summaries carry a sample variance.</summary>
    public int Repeats { get; init; } = 3;

    /// <summary>Longest time any single import stage may run before the import is cancelled.</summary>
    public TimeSpan StageBound { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Longest time from the start of the first repeat until the run is cancelled, counted across all repeats.</summary>
    public TimeSpan RunBound { get; init; } = TimeSpan.FromMinutes(90);
}

/// <summary>Which bound, if any, cancelled the run.</summary>
internal enum SedanImportBenchmarkBoundTrigger
{
    /// <summary>No bound fired.</summary>
    None,

    /// <summary>A stage ran longer than the stage bound.</summary>
    Stage,

    /// <summary>The run ran longer than the run bound.</summary>
    Run,
}

/// <summary>
/// The bound trigger, the stage it fired in (for a stage trigger), and seconds from the start of the first repeat.
/// The run bound limits that elapsed time across all repeats; the stage bound limits a single import stage.
/// </summary>
internal sealed record SedanImportBenchmarkBoundFacts(SedanImportBenchmarkBoundTrigger Trigger, string? TriggeredStage, double? TriggeredAfterSeconds);

/// <summary>Device and file-system type of the mount holding a path; both null when not readable.</summary>
public sealed record SedanImportBenchmarkStorageNote(string For, string? Device, string? FileSystem);

/// <summary>Result of one import benchmark run, with the artifact paths and every failed check.</summary>
internal sealed record SedanImportBenchmarkProofResult
{
    public required string Scope { get; init; }

    public required string ArtifactsDirectory { get; init; }

    public required string StageSummaryPath { get; init; }

    public required string RunRecordPath { get; init; }

    public required int Repeats { get; init; }

    /// <summary>Adapter outcome: succeeded, cancelled, failed, or mixed.</summary>
    public required string Outcome { get; init; }

    public required bool SuccessSummaryPublished { get; init; }

    public required IReadOnlyList<B4bRepeatObservation> Observations { get; init; }

    public required IReadOnlyList<B4aStageSummary> StageSummaries { get; init; }

    public required long ProcessPeakWorkingSetBytes { get; init; }

    public required SedanImportBenchmarkBoundFacts BoundFacts { get; init; }

    public required double TotalElapsedMs { get; init; }

    public required EnvironmentRecord Environment { get; init; }

    public required IReadOnlyList<SedanImportBenchmarkStorageNote> StorageNotes { get; init; }

    public required IReadOnlyList<string> FailedChecks { get; init; }

    public required bool AllPassed { get; init; }
}
