namespace Panopticon.Benchmarks.Simulation;

/// <summary>Parsed `--soldier-cost` options; defaults match the #883 stationary-soldier probe.</summary>
public sealed record SoldierCostProbeOptions
{
    public int Count { get; init; } = 10000;

    public float Range { get; init; } = 1200f;

    public float Extent { get; init; } = 1f;

    public uint Seed { get; init; } = 1;

    public int WarmupFrames { get; init; } = 5;

    public int MeasuredFrames { get; init; } = 30;

    public int ScanSamples { get; init; } = 64;

    public bool AttackMove { get; init; }

    public double HoldSeconds { get; init; }

    public string? JsonPath { get; init; }

    /// <summary>Destination of one full save written after the measured frames; null leaves the save off.</summary>
    public string? SavePath { get; init; }

    public int AttackMoveAt { get; init; } = -1;

    public string? StateHashPath { get; init; }

    public bool MoveProbe { get; init; }

    /// <summary>Captures per-unit survival and raw weapon targets after the measured frames.</summary>
    public bool Outcomes { get; init; }

    public string? StateDumpPath { get; init; }

    public (uint First, uint Last)? DumpFrames { get; init; }

    /// <summary>Overrides <c>AttackAwarenessGrid.DefaultCellSize</c> before the game is created; null leaves the default.</summary>
    public float? AwarenessCellSize { get; init; }

    /// <summary>Enables grid search and maintenance timing for the measured frames.</summary>
    public bool AwarenessTiming { get; init; }
}
