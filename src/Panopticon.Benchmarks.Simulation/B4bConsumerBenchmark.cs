using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// B4b consumer measurements for the WorldBuilder geospatial import pipeline. Each repeat runs
/// one synchronous end-to-end <see cref="IB4bImportRuntime.Run"/> (including temporary-directory
/// cleanup) as one B1 tick bracket and one end-to-end system span, deriving named stage spans
/// from synchronous inline progress. The last span of each repeat includes cleanup, because the
/// importer posts its terminal notification only after removing its temporary root. Stage
/// summaries are withheld unless every repeat succeeded. The peak working set is a
/// process-lifetime high-water mark: not import-attributed, not per stage, and not per repeat.
/// Allocation counters are current-thread (<c>GC.GetAllocatedBytesForCurrentThread</c>) deltas;
/// GC counters are process-wide (<c>GC.CollectionCount</c>) deltas. No install is required.
/// </summary>
public static class B4bConsumerBenchmark
{
    /// <summary>The B1 scenario id recorded on the run record.</summary>
    public const string ScenarioId = "b1.b4b-import";
    /// <summary>The system-span name for the ReadSources import stage.</summary>
    public const string ReadSourcesStage = "b4b.import.readSources";
    /// <summary>The system-span name for the GenerateChunks import stage.</summary>
    public const string GenerateChunksStage = "b4b.import.generateChunks";
    /// <summary>The system-span name for the WritePayload import stage.</summary>
    public const string WritePayloadStage = "b4b.import.writePayload";
    /// <summary>The system-span name for the Convert import stage.</summary>
    public const string ConvertStage = "b4b.import.convert";
    /// <summary>The system-span name for the OpenPackage import stage.</summary>
    public const string OpenPackageStage = "b4b.import.openPackage";
    /// <summary>The end-to-end bracket name: one B1 tick and one system span per repeat, including temporary-directory cleanup.</summary>
    public const string EndToEndStage = "b4b.import.endToEnd";
    /// <summary>Appended to the stage name of the span closed by the terminal notification (or at return when none was posted); that span includes temporary-directory cleanup.</summary>
    public const string IncludingCleanupSuffix = "IncludingCleanup";

    private const uint Seed = 1;

    /// <summary>
    /// Runs the plan's import repeats and builds the B1 run record over the succeeded repeats.
    /// Statistics are recorded only when at least one repeat succeeded; stage summaries only
    /// when every repeat succeeded. An exception thrown by the runtime propagates; no partial
    /// record is returned.
    /// </summary>
    /// <param name="plan">The consumer plan; its manifest path must not be blank and repeats must be at least 2.</param>
    /// <param name="import">The import runtime invoked once per repeat.</param>
    /// <param name="stageStarting">Optional callback invoked with the end-to-end bracket name and each stage name as it starts.</param>
    /// <returns>The consumer run: B1 record, stage summaries, raw observations, and the process peak working set.</returns>
    public static B4bConsumerRun Run(B4bConsumerPlan plan, IB4bImportRuntime import, Action<string>? stageStarting = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(import);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.ManifestPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(plan.Repeats, 2);

        using var meter = new B4aStageMeter { StageStarting = stageStarting };
        var observations = new List<B4bRepeatObservation>(plan.Repeats);

        for (var repeat = 0; repeat < plan.Repeats; repeat++)
        {
            var gc0Before = GC.CollectionCount(0);
            var gc1Before = GC.CollectionCount(1);
            var gc2Before = GC.CollectionCount(2);
            var inlineProgress = new InlineProgress(stageStarting);
            var result = meter.Measure(EndToEndStage, () => import.Run(new WorldBuilderGeospatialImportOptions(plan.ManifestPath, plan.MapName, plan.TextureMap, plan.SkirmishSlots), CancellationToken.None, inlineProgress));
            inlineProgress.CloseAtReturn();

            var tick = meter.TickSamples[repeat];

            observations.Add(new B4bRepeatObservation(
                repeat,
                result.Success,
                result.Cancelled,
                result.CancelledAt,
                result.TempDirectoriesRemoved,
                inlineProgress.TerminalKind,
                tick.WallMs,
                tick.AllocBytes,
                tick.Gc0 - gc0Before,
                tick.Gc1 - gc1Before,
                tick.Gc2 - gc2Before,
                result.Document?.MapFile.HeightMapData.Elevations.Length ?? 0,
                result.Document?.MapFile.ObjectsList.Objects.Length ?? 0,
                inlineProgress.Spans));
        }

        var tickSamples = new List<TickMetricSample>();
        var systemSamples = new List<SystemMetricSample>();

        for (var repeat = 0; repeat < observations.Count; repeat++)
        {
            if (!observations[repeat].Succeeded)
            {
                continue;
            }

            tickSamples.Add(meter.TickSamples[repeat]);
            systemSamples.Add(meter.SystemSamples[repeat]);

            foreach (var span in observations[repeat].StageSpans)
            {
                systemSamples.Add(new SystemMetricSample((uint)repeat, span.Name, span.WallMs));
            }
        }

        var record = new BenchmarkRunRecord(
            ScenarioId,
            Seed,
            warmupFrames: 0,
            measuredFrames: plan.Repeats,
            framesCompleted: observations.Count(o => o.Succeeded),
            stopPredicateTriggered: false,
            measuredWallMs: meter.TickSamples.Sum(t => t.WallMs))
        {
            TickSamples = tickSamples,
            SystemSamples = systemSamples,
            Environment = EnvironmentRecord.Capture(),
        };

        if (record.TickSamples.Count > 0)
        {
            record.Statistics.AddRange(SimulationBenchmarkRunner.BuildStatistics(record, Seed, baseline: null));
        }

        var stageSummaries = new List<B4aStageSummary>();

        if (observations.All(o => o.Succeeded))
        {
            stageSummaries.Add(meter.Summaries().First(s => s.Stage == EndToEndStage));

            var spanNames = new List<string>();

            foreach (var observation in observations)
            {
                foreach (var span in observation.StageSpans)
                {
                    if (!spanNames.Contains(span.Name))
                    {
                        spanNames.Add(span.Name);
                    }
                }
            }

            foreach (var name in spanNames)
            {
                var repeats = new List<B4aStageRepeat>();

                foreach (var observation in observations)
                {
                    var span = observation.StageSpans.First(s => s.Name == name);
                    repeats.Add(new B4aStageRepeat(span.WallMs, span.AllocBytesCurrentThread, span.Gc0Delta, span.Gc1Delta, span.Gc2Delta));
                }

                stageSummaries.Add(B4aStageSummary.FromRepeats(name, repeats));
            }
        }

        using var process = Process.GetCurrentProcess();

        return new B4bConsumerRun(record, stageSummaries, observations, process.PeakWorkingSet64);
    }

    private static string StageName(GeospatialImportProgressStage stage)
    {
        return stage switch
        {
            GeospatialImportProgressStage.ReadSources => ReadSourcesStage,
            GeospatialImportProgressStage.GenerateChunks => GenerateChunksStage,
            GeospatialImportProgressStage.WritePayload => WritePayloadStage,
            GeospatialImportProgressStage.Convert => ConvertStage,
            GeospatialImportProgressStage.OpenPackage => OpenPackageStage,
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Undefined import stage."),
        };
    }

    /// <summary>
    /// Synchronous inline progress sink: derives named stage spans from the importer's
    /// notifications on the calling thread. Never <see cref="Progress{T}"/>: no captured
    /// context, no queued callback.
    /// </summary>
    private sealed class InlineProgress(Action<string>? stageStarting) : IProgress<GeospatialImportProgress>
    {
        private readonly List<B4bStageSpan> _spans = [];
        private bool _hasOpenSpan;
        private GeospatialImportProgressStage _openStage;
        private long _openTimestamp;
        private long _openAlloc;
        private int _openGc0;
        private int _openGc1;
        private int _openGc2;

        public IReadOnlyList<B4bStageSpan> Spans => _spans;

        public GeospatialImportProgressKind? TerminalKind { get; private set; }

        public void Report(GeospatialImportProgress value)
        {
            var timestamp = Stopwatch.GetTimestamp();
            var alloc = GC.GetAllocatedBytesForCurrentThread();
            var gc0 = GC.CollectionCount(0);
            var gc1 = GC.CollectionCount(1);
            var gc2 = GC.CollectionCount(2);

            if (value.Kind == GeospatialImportProgressKind.StageStarted)
            {
                if (value.Stage is null)
                {
                    return;
                }

                if (_hasOpenSpan)
                {
                    CloseSpan(timestamp, alloc, gc0, gc1, gc2, includesCleanup: false);
                }

                _hasOpenSpan = true;
                _openStage = value.Stage.Value;
                _openTimestamp = timestamp;
                _openAlloc = alloc;
                _openGc0 = gc0;
                _openGc1 = gc1;
                _openGc2 = gc2;
                stageStarting?.Invoke(StageName(value.Stage.Value));

                return;
            }

            if (value.Kind is GeospatialImportProgressKind.Completed or GeospatialImportProgressKind.Cancelled)
            {
                if (_hasOpenSpan)
                {
                    CloseSpan(timestamp, alloc, gc0, gc1, gc2, includesCleanup: true);
                }

                TerminalKind = value.Kind;
            }
        }

        public void CloseAtReturn()
        {
            if (!_hasOpenSpan)
            {
                return;
            }

            CloseSpan(
                Stopwatch.GetTimestamp(),
                GC.GetAllocatedBytesForCurrentThread(),
                GC.CollectionCount(0),
                GC.CollectionCount(1),
                GC.CollectionCount(2),
                includesCleanup: true);
        }

        private void CloseSpan(long timestamp, long alloc, int gc0, int gc1, int gc2, bool includesCleanup)
        {
            var name = StageName(_openStage);

            if (includesCleanup)
            {
                name += IncludingCleanupSuffix;
            }

            _spans.Add(new B4bStageSpan(
                name,
                _openStage,
                Stopwatch.GetElapsedTime(_openTimestamp, timestamp).TotalMilliseconds,
                alloc - _openAlloc,
                gc0 - _openGc0,
                gc1 - _openGc1,
                gc2 - _openGc2,
                includesCleanup));
            _hasOpenSpan = false;
        }
    }
}
