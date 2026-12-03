using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// Result of one B4b consumer run. <see cref="Record"/> is the standard B1 run record over the
/// succeeded repeats; <see cref="StageSummaries"/> is withheld (empty) unless every repeat
/// succeeded; <see cref="Observations"/> keeps every repeat's raw observation, and
/// <see cref="StageSummaries"/> carries the per-stage mean and sample variance over them.
/// </summary>
/// <param name="Record">The B1 run record over the succeeded repeats.</param>
/// <param name="StageSummaries">Per-stage mean and sample variance; empty unless every repeat succeeded.</param>
/// <param name="Observations">The raw per-repeat observations in repeat order.</param>
/// <param name="ProcessPeakWorkingSetBytes">Process-lifetime high-water mark (<c>Process.PeakWorkingSet64</c>) read once after all repeats; not import-attributed, not per stage, and not per repeat.</param>
public sealed record B4bConsumerRun(
    BenchmarkRunRecord Record,
    IReadOnlyList<B4aStageSummary> StageSummaries,
    IReadOnlyList<B4bRepeatObservation> Observations,
    long ProcessPeakWorkingSetBytes)
{
    /// <summary>
    /// Whether every repeat succeeded; stage summaries are published only then.
    /// </summary>
    public bool AllRepeatsSucceeded => Observations.Count > 0 && Observations.All(o => o.Succeeded);
}
