using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// Serializes a B4b consumer run to stage-summary.json. The file is additive: the B1 run record is
/// still persisted by <see cref="BenchmarkReportWriter"/>. Variances are sample variances (n - 1).
/// Stage summaries are withheld unless every repeat succeeded, in which case <c>stages</c> is an
/// empty array. Allocation fields count bytes allocated on the current thread within each bracket;
/// GC fields are process-wide collection-count deltas.
/// </summary>
public static class B4bConsumerRunJson
{
    /// <summary>Describes what the per-stage allocation counters measure.</summary>
    public const string AllocBytesScope = "current thread only: GC.GetAllocatedBytesForCurrentThread delta within each bracket";

    /// <summary>Describes what the per-stage GC counters measure.</summary>
    public const string GcScope = "process-wide: GC.CollectionCount delta within each bracket, counting collections on all threads";

    /// <summary>Describes what <c>processPeakWorkingSet.bytes</c> measures.</summary>
    public const string ProcessPeakWorkingSetScope = "process lifetime high-water mark (Process.PeakWorkingSet64): not import-attributed, not per stage, not per repeat";

    /// <summary>Explains that the last stage span of a succeeded repeat includes temporary-directory cleanup.</summary>
    public const string LastSpanScope = "the span closed by the importer's terminal notification includes temporary-directory cleanup, which the importer does not time separately; that notification is posted only after the temporary root was removed";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Serializes the run and plan to the stage-summary JSON text.
    /// </summary>
    public static string Serialize(B4bConsumerRun run, B4bConsumerPlan plan)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(plan);

        var record = run.Record;
        var observations = run.Observations;
        return JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            record.ScenarioId,
            record.Seed,
            Plan = new
            {
                plan.MapName,
                plan.Repeats,
            },
            RepeatCount = observations.Count,
            Outcome = Outcome(observations),
            SuccessSummaryPublished = run.AllRepeatsSucceeded,
            Repeats = observations,
            Stages = run.StageSummaries.Select(s => new
            {
                s.Stage,
                Samples = s.Repeats,
                WallMs = new { Mean = s.WallMsMean, SampleVariance = s.WallMsVariance },
                AllocBytesCurrentThread = new { Mean = s.AllocBytesMean, SampleVariance = s.AllocBytesVariance },
                Gc0 = new { Mean = s.Gc0Mean, SampleVariance = s.Gc0Variance },
                Gc1 = new { Mean = s.Gc1Mean, SampleVariance = s.Gc1Variance },
                Gc2 = new { Mean = s.Gc2Mean, SampleVariance = s.Gc2Variance },
            }),
            LastSpanIncludesCleanup = LastSpanIncludesCleanup(observations),
            LastSpanScope = LastSpanScope,
            AllocBytesScope = AllocBytesScope,
            GcScope = GcScope,
            ProcessPeakWorkingSet = new
            {
                Bytes = run.ProcessPeakWorkingSetBytes,
                Scope = ProcessPeakWorkingSetScope,
            },
            record.Environment,
            Verification = Verification(observations),
        }, JsonOptions);
    }

    /// <summary>
    /// Writes exactly the <see cref="Serialize"/> text to <paramref name="path"/>.
    /// </summary>
    public static void WriteTo(B4bConsumerRun run, B4bConsumerPlan plan, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        File.WriteAllText(path, Serialize(run, plan));
    }

    private static string Outcome(IReadOnlyList<B4bRepeatObservation> observations)
    {
        if (observations.All(o => o.Succeeded))
        {
            return "succeeded";
        }

        if (observations.All(o => !o.Succeeded))
        {
            return observations.Any(o => o.Cancelled) ? "cancelled" : "failed";
        }

        return "mixed";
    }

    private static bool LastSpanIncludesCleanup(IReadOnlyList<B4bRepeatObservation> observations)
    {
        var succeeded = observations.Where(o => o.Succeeded).ToList();
        return succeeded.Count > 0
            && succeeded.All(o => o.StageSpans.Count > 0 && o.StageSpans[^1].IncludesCleanup);
    }

    private static object Verification(IReadOnlyList<B4bRepeatObservation> observations)
    {
        return new
        {
            AllRepeatsSucceeded = observations.All(o => o.Succeeded),
            AllTempDirectoriesRemoved = observations.All(o => o.TempDirectoriesRemoved),
            DocumentCountsStableAcrossRepeats = DocumentCountsStable(observations),
        };
    }

    private static bool DocumentCountsStable(IReadOnlyList<B4bRepeatObservation> observations)
    {
        var succeeded = observations.Where(o => o.Succeeded).ToList();
        if (succeeded.Count < 2)
        {
            return true;
        }

        return succeeded.All(o => o.DocumentHeightNodeCount == succeeded[0].DocumentHeightNodeCount
            && o.DocumentObjectCount == succeeded[0].DocumentObjectCount);
    }
}
