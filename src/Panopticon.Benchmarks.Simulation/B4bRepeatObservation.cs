using System.Collections.Generic;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// Raw observation of one import repeat: the import outcome, the end-to-end bracket, and the
/// named stage spans in notification order. End-to-end wall time and allocation come from the
/// repeat's B1 tick sample; allocation counters are current-thread
/// (<c>GC.GetAllocatedBytesForCurrentThread</c>) deltas and GC counters are process-wide
/// (<c>GC.CollectionCount</c>) deltas. Document counts are read after the bracket, outside timing.
/// </summary>
/// <param name="Repeat">The zero-based repeat index.</param>
/// <param name="ImportSucceeded">Whether the import produced a document.</param>
/// <param name="Cancelled">Whether the run was cancelled.</param>
/// <param name="CancelledAt">The stage where cancellation was observed, if any.</param>
/// <param name="TempDirectoriesRemoved">Whether the temporary directories were removed.</param>
/// <param name="TerminalKind">The terminal notification kind, when one was posted.</param>
/// <param name="EndToEndWallMs">End-to-end bracket wall time, in milliseconds.</param>
/// <param name="EndToEndAllocBytesCurrentThread">End-to-end current-thread allocation delta.</param>
/// <param name="EndToEndGc0Delta">End-to-end process-wide generation-0 collection-count delta.</param>
/// <param name="EndToEndGc1Delta">End-to-end process-wide generation-1 collection-count delta.</param>
/// <param name="EndToEndGc2Delta">End-to-end process-wide generation-2 collection-count delta.</param>
/// <param name="DocumentHeightNodeCount">Height node count of the imported document; 0 without a document.</param>
/// <param name="DocumentObjectCount">Object count of the imported document; 0 without a document.</param>
/// <param name="StageSpans">The named stage spans in notification order.</param>
public sealed record B4bRepeatObservation(
    int Repeat,
    bool ImportSucceeded,
    bool Cancelled,
    GeospatialImportProgressStage? CancelledAt,
    bool TempDirectoriesRemoved,
    GeospatialImportProgressKind? TerminalKind,
    double EndToEndWallMs,
    long EndToEndAllocBytesCurrentThread,
    int EndToEndGc0Delta,
    int EndToEndGc1Delta,
    int EndToEndGc2Delta,
    int DocumentHeightNodeCount,
    int DocumentObjectCount,
    IReadOnlyList<B4bStageSpan> StageSpans)
{
    /// <summary>
    /// Whether the repeat succeeded: the import succeeded, was not cancelled, and removed
    /// its temporary directories.
    /// </summary>
    public bool Succeeded => ImportSucceeded && !Cancelled && TempDirectoriesRemoved;
}
