using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// JSON receipt of one import benchmark run. The record holds only values the caller supplies; serialization
/// writes camelCase, indented JSON with enum names as strings.
/// </summary>
public sealed record SedanImportBenchmarkReceipt
{
    /// <summary>File name written by <see cref="WriteTo(SedanImportBenchmarkReceipt, string)"/>.</summary>
    public const string FileName = "sedan-import-benchmark-receipt.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Proof scope: the host-local operator run or the synthetic dry run.</summary>
    public required string Scope { get; init; }

    /// <summary>Run time as ISO 8601 with the local offset.</summary>
    public required string TimestampLocal { get; init; }

    /// <summary>Commit of the code under test, or null when not recorded.</summary>
    public string? Commit { get; init; }

    /// <summary>Operator root and installation availability, with the reasons for anything not checked.</summary>
    public required ProofAvailability Availability { get; init; }

    /// <summary>Pin checks of the operator sources; empty for a synthetic run.</summary>
    public required IReadOnlyList<SedanPackageProofPinCheck> Pins { get; init; }

    /// <summary>Frozen selection digest the run was pinned to.</summary>
    public required string FrozenSelectionDigest { get; init; }

    /// <summary>Operator root used by the run, or null for a synthetic run.</summary>
    public string? ProofRoot { get; init; }

    /// <summary>Number of files inventoried under the operator root, or null for a synthetic run.</summary>
    public int? OperatorRootFileCount { get; init; }

    /// <summary>Whether the operator root inventory stayed unchanged, or null for a synthetic run.</summary>
    public bool? OperatorRootUnchanged { get; init; }

    /// <summary>Manifest identity and the import options forwarded to every repeat.</summary>
    public required ProofPlan Plan { get; init; }

    /// <summary>
    /// The bounds in force and whether one of them cancelled the run: the run bound in seconds from the start of the
    /// first repeat, and the stage bound in seconds per import stage.
    /// </summary>
    public required ProofBounds Bounds { get; init; }

    /// <summary>Adapter outcome, publication of the stage summaries, and the total elapsed time.</summary>
    public required ProofOutcome Outcome { get; init; }

    /// <summary>Per-repeat observations in repeat order.</summary>
    public required IReadOnlyList<ProofRepeat> Repeats { get; init; }

    /// <summary>Per-stage mean and sample variance; empty unless every repeat succeeded.</summary>
    public required IReadOnlyList<ProofSummary> Summaries { get; init; }

    /// <summary>Process-lifetime high-water mark of the working set.</summary>
    public required ProofProcessPeak ProcessPeakWorkingSet { get; init; }

    /// <summary>What each counter measures.</summary>
    public required ProofScopes Scopes { get; init; }

    /// <summary>Host context of the run.</summary>
    public required ProofEnvironment Environment { get; init; }

    /// <summary>Device and file-system type of the mounts holding the manifest and the temporary directory.</summary>
    public required IReadOnlyList<ProofStorageNote> StorageNotes { get; init; }

    /// <summary>Checks that were not evaluated in this run, with the reason.</summary>
    public required IReadOnlyList<string> NotEvaluated { get; init; }

    /// <summary>Stated limits of the measurements in this run.</summary>
    public required IReadOnlyList<string> Limitations { get; init; }

    /// <summary>Checks that failed, one line each.</summary>
    public required IReadOnlyList<string> FailedChecks { get; init; }

    /// <summary>True only when no check failed.</summary>
    public required bool AllPassed { get; init; }

    /// <summary>Serializes the receipt as camelCase, indented JSON.</summary>
    public static string Serialize(SedanImportBenchmarkReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        return JsonSerializer.Serialize(receipt, Options);
    }

    /// <summary>
    /// Writes the receipt to <see cref="FileName"/> in <paramref name="directory"/>, creating the directory when
    /// missing and overwriting an existing file of that name. Nothing else is deleted or modified.
    /// </summary>
    public static string WriteTo(SedanImportBenchmarkReceipt receipt, string directory)
    {
        return WriteTo(receipt, directory, FileName);
    }

    /// <summary>Writes the receipt to <paramref name="fileName"/> in <paramref name="directory"/>; see <see cref="WriteTo(SedanImportBenchmarkReceipt, string)"/>.</summary>
    public static string WriteTo(SedanImportBenchmarkReceipt receipt, string directory, string fileName)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        Directory.CreateDirectory(directory);

        var path = Path.GetFullPath(Path.Combine(directory, fileName));
        File.WriteAllText(path, Serialize(receipt) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return path;
    }

    /// <summary>Operator availability: whether the root and the installation were present, and notes on what was skipped.</summary>
    public sealed record ProofAvailability(bool? OperatorRootPresent, bool? InstallationFound, IReadOnlyList<string> Notes);

    /// <summary>The manifest identity, the map name, the repeat count, and the skirmish slots (none).</summary>
    public sealed record ProofPlan(string ManifestSha256, string? MapName, int Repeats, string SkirmishSlots);

    /// <summary>
    /// The bounds in seconds and the trigger (none, stage, or run) with its stage and time. The run bound is in
    /// seconds from the start of the first repeat, across all repeats. The stage bound is in seconds per import stage.
    /// The triggered-after time is in seconds from the start of the first repeat.
    /// </summary>
    public sealed record ProofBounds(double StageBoundSeconds, double RunBoundSeconds, string Trigger, string? TriggeredStage, double? TriggeredAfterSeconds);

    /// <summary>The adapter outcome, whether the stage summaries were published, and the total elapsed time.</summary>
    public sealed record ProofOutcome(string AdapterOutcome, bool SuccessSummaryPublished, double TotalElapsedMs);

    /// <summary>One repeat: its outcome, its end-to-end bracket, its document counts, and its stage spans.</summary>
    public sealed record ProofRepeat(
        int Index,
        bool Succeeded,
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
        IReadOnlyList<ProofStageSpan> StageSpans);

    /// <summary>One named stage span; the last span of a succeeded repeat includes temporary-directory cleanup.</summary>
    public sealed record ProofStageSpan(string Name, double WallMs, long AllocBytesCurrentThread, int Gc0Delta, int Gc1Delta, int Gc2Delta, bool IncludesCleanup);

    /// <summary>Mean and sample variance of one measured quantity.</summary>
    public sealed record ProofStat(double Mean, double SampleVariance);

    /// <summary>Per-stage statistics over the repeats.</summary>
    public sealed record ProofSummary(string Stage, int Repeats, ProofStat WallMs, ProofStat AllocBytesCurrentThread, ProofStat Gc0, ProofStat Gc1, ProofStat Gc2);

    /// <summary>Process-lifetime high-water mark with its scope text.</summary>
    public sealed record ProofProcessPeak(long Bytes, string Scope);

    /// <summary>Scope text of each counter, and whether the last span of each succeeded repeat includes cleanup.</summary>
    public sealed record ProofScopes(string AllocBytes, string Gc, string ProcessPeakWorkingSet, bool LastSpanIncludesCleanup);

    /// <summary>Host context of the run.</summary>
    public sealed record ProofEnvironment(string Os, string Runtime, string GcMode, string Arch, string Cpu, int LogicalProcessors, long TotalPhysicalBytes);

    /// <summary>Device and file-system type of the mount holding a path; null when not readable.</summary>
    public sealed record ProofStorageNote(string For, string? Device, string? FileSystem);
}
