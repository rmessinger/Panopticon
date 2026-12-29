using System;
using System.Collections.Generic;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>JSON record written by `--soldier-cost --json`; every value matches a console line.</summary>
public sealed class SoldierCostProbeReport
{
    public DateTimeOffset StartedAt { get; set; }

    public int ProcessId { get; set; }

    public int Count { get; set; }

    public float Range { get; set; }

    public float Extent { get; set; }

    public uint Seed { get; set; }

    public int WarmupFrames { get; set; }

    public int MeasuredFrames { get; set; }

    public int ScanSamples { get; set; }

    public bool AttackMove { get; set; }

    public double HoldSeconds { get; set; }

    public double BootMs { get; set; }

    public long BootPeakBytes { get; set; }

    public double SpawnMs { get; set; }

    public long SpawnPeakBytes { get; set; }

    public int DistinctTemplates { get; set; }

    public int SleepyModuleCount { get; set; }

    public uint? AttackMoveAtFrame { get; set; }

    public int? QuadtreeSpawnEntries { get; set; }

    public int? QuadtreeSpawnDistinct { get; set; }

    public int? QuadtreeSpawnObjects { get; set; }

    public int? QuadtreeFramesEntries { get; set; }

    public int? QuadtreeFramesDistinct { get; set; }

    public int? QuadtreeFramesObjects { get; set; }

    public int? QuadtreeMovedEntries { get; set; }

    public int? QuadtreeMovedDistinct { get; set; }

    public int? QuadtreeMovedObjects { get; set; }

    public Dictionary<string, long> BootHeap { get; set; } = [];

    public Dictionary<string, long> SpawnHeap { get; set; } = [];

    public int FrameCount { get; set; }

    public double FrameMeanMs { get; set; }

    public double FrameSdMs { get; set; }

    public double FrameMinMs { get; set; }

    public double FrameMaxMs { get; set; }

    public double FrameMedianMs { get; set; }

    public double FrameP95Ms { get; set; }

    public Dictionary<string, double> SystemMeanMs { get; set; } = [];

    public double[] FrameMs { get; set; } = [];

    public long BootAllocBytes { get; set; }

    public long SpawnAllocBytes { get; set; }

    public long WarmupAllocBytes { get; set; }

    public long FrameAllocBytes { get; set; }

    public double FrameAllocBytesPerFrame { get; set; }

    public int FrameGen0 { get; set; }

    public int FrameGen1 { get; set; }

    public int FrameGen2 { get; set; }

    public double FramePauseMs { get; set; }

    public double StartupPauseMs { get; set; }

    public int StartupGen0 { get; set; }

    public int StartupGen1 { get; set; }

    public int StartupGen2 { get; set; }

    public int ForcedGc { get; set; }

    public long PeakBytes { get; set; }

    public long WorkingSetBytes { get; set; }

    public double RetainedPerSoldierBytes { get; set; }

    // Save fields are null unless --save is set. A failed save leaves the numeric fields null and sets SaveError.

    /// <summary>Size of the full save on disk.</summary>
    public long? SaveBytes { get; set; }

    /// <summary>Time to persist and flush the full save, in milliseconds.</summary>
    public double? SaveMs { get; set; }

    /// <summary>Save size divided by live soldiers at the save; null when none are alive.</summary>
    public double? SaveBytesPerSoldier { get; set; }

    /// <summary>Process peak working set sampled after the save.</summary>
    public long? SavePeakBytes { get; set; }

    /// <summary>Exception type and message when the save failed.</summary>
    public string? SaveError { get; set; }

    // Outcome fields are null unless --outcomes is set. Captured after the last measured frame and before forced scans.

    /// <summary>Measured frames stepped before the outcome capture.</summary>
    public int? OutcomeMeasuredFrames { get; set; }

    /// <summary>Host frame at the outcome capture.</summary>
    public uint? OutcomeHostFrame { get; set; }

    /// <summary>Logic frame at the outcome capture.</summary>
    public uint? OutcomeLogicFrame { get; set; }

    /// <summary>Initial soldiers neither effectively dead nor destroyed at the capture.</summary>
    public int? OutcomeSurvivors { get; set; }

    /// <summary>Initial soldiers effectively dead or destroyed at the capture.</summary>
    public int? OutcomeCasualties { get; set; }

    /// <summary>Living initial soldiers whose current weapon reports a valid target in range.</summary>
    public int? OutcomeEngagedSurvivors { get; set; }

    /// <summary>Initial soldier ObjectIds, sorted ascending. Aligned index-wise with <see cref="OutcomeTargetIds"/>.</summary>
    public uint[]? OutcomeUnitIds { get; set; }

    /// <summary>Raw current weapon target ObjectId per unit in <see cref="OutcomeUnitIds"/>; 0 for none or a non-object target.</summary>
    public uint[]? OutcomeTargetIds { get; set; }

    public int ScanN { get; set; }

    public double? ScanMeanMs { get; set; }

    public double? ScanMedianMs { get; set; }

    public double? ScanMaxMs { get; set; }

    public int ScanHits { get; set; }

    public double? VisitedMean { get; set; }

    public double? PassedMean { get; set; }

    public double? ReturnedMean { get; set; }

    public int[] ScanUnitIndex { get; set; } = [];

    public double[] ScanMs { get; set; } = [];

    public bool[] ScanHit { get; set; } = [];

    public int[] ScanVisited { get; set; } = [];

    public int[] ScanPassed { get; set; } = [];

    public int[] ScanReturned { get; set; } = [];

    // Attack-grid fields are per measured frame: counter deltas over the measured frames divided by MeasuredFrames.

    public float AwarenessCellSize { get; set; }

    public bool AwarenessTiming { get; set; }

    public double? AttackGridSpotterPerFrame { get; set; }

    public double? AttackGridSoloPerFrame { get; set; }

    public double? AttackGridMemberPerFrame { get; set; }

    public double? AttackGridContactPerFrame { get; set; }

    public double? AttackGridQuadtreeFallbacksPerFrame { get; set; }

    /// <summary>Mean entries whose Translation was read, per search over the measured frames.</summary>
    public double? AttackGridEntriesReadPerSearch { get; set; }

    /// <summary>Mean unbounded entries whose Translation was read, per search over the measured frames.</summary>
    public double? AttackGridUnboundedReadsPerSearch { get; set; }

    /// <summary>Mean cells whose entries were scanned, per search over the measured frames.</summary>
    public double? AttackGridCellsVisitedPerSearch { get; set; }

    public double? AttackGridSearchMsPerFrame { get; set; }

    public double? AttackGridMaintenanceCallsPerFrame { get; set; }

    public double? AttackGridMaintenanceMsPerFrame { get; set; }
}
