using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// One named import-stage span within a repeat: the wall time between two consecutive
/// synchronous progress notifications. The span closed by the terminal notification (or at
/// return when none was posted) carries <see cref="IncludesCleanup"/> and includes
/// temporary-directory cleanup, because the importer posts its terminal notification only after
/// removing its temporary root. Allocation is a current-thread
/// (<c>GC.GetAllocatedBytesForCurrentThread</c>) delta; the GC counters are process-wide
/// (<c>GC.CollectionCount</c>) deltas.
/// </summary>
/// <param name="Name">The system-span name: the plain stage name, or the stage name plus the cleanup suffix for the span that includes cleanup.</param>
/// <param name="Stage">The import stage this span measures.</param>
/// <param name="WallMs">Wall time between the span's open and close, in milliseconds.</param>
/// <param name="AllocBytesCurrentThread">Current-thread allocation delta between open and close.</param>
/// <param name="Gc0Delta">Process-wide generation-0 collection-count delta between open and close.</param>
/// <param name="Gc1Delta">Process-wide generation-1 collection-count delta between open and close.</param>
/// <param name="Gc2Delta">Process-wide generation-2 collection-count delta between open and close.</param>
/// <param name="IncludesCleanup">Whether this span was closed by the terminal notification or at return and therefore includes temporary-directory cleanup.</param>
public sealed record B4bStageSpan(
    string Name,
    GeospatialImportProgressStage Stage,
    double WallMs,
    long AllocBytesCurrentThread,
    int Gc0Delta,
    int Gc1Delta,
    int Gc2Delta,
    bool IncludesCleanup);
