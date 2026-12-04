using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// JSON receipt of one Sedan package proof run. The record holds only values the caller supplies; serialization
/// writes camelCase, indented JSON with enum names as strings.
/// </summary>
public sealed record SedanPackageProofReceipt
{
    /// <summary>File name written by <see cref="WriteTo"/>.</summary>
    public const string FileName = "sedan-package-proof-receipt.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Proof scope, for example the host-local operator run or the synthetic dry run.</summary>
    public required string Scope { get; init; }

    /// <summary>Run time as ISO 8601 with the local offset.</summary>
    public required string TimestampLocal { get; init; }

    /// <summary>Commit of the code under test, or null when not recorded.</summary>
    public string? Commit { get; init; }

    /// <summary>Operator proof root whose pinned sources were read.</summary>
    public required string ProofRoot { get; init; }

    /// <summary>Count of files under the operator root before the run.</summary>
    public required int OperatorRootFileCount { get; init; }

    /// <summary>Whether the operator root was unchanged by the run; null when not checked.</summary>
    public bool? OperatorRootUnchanged { get; init; }

    /// <summary>Pin checks of the six operator sources.</summary>
    public required IReadOnlyList<SedanPackageProofPinCheck> Pins { get; init; }

    /// <summary>Frozen selection digest the run was pinned to.</summary>
    public required string FrozenSelectionDigest { get; init; }

    /// <summary>Method by which the frozen digest is derived.</summary>
    public required string DigestMethod { get; init; }

    /// <summary>Frozen primary site IDs.</summary>
    public required IReadOnlyList<string> Primaries { get; init; }

    /// <summary>Frozen alternate site IDs.</summary>
    public required IReadOnlyList<string> Alternates { get; init; }

    /// <summary>Georeferencing and grid geometry used to map sites into the package.</summary>
    public required ProofTransform Transform { get; init; }

    /// <summary>Per-site positions, samples, and stage budgets.</summary>
    public required IReadOnlyList<ProofSite> Sites { get; init; }

    /// <summary>Checks of the import report.</summary>
    public required IReadOnlyList<ProofCheck> ImportReportChecks { get; init; }

    /// <summary>Imagery samples per stage.</summary>
    public required IReadOnlyList<ProofImagery> Imagery { get; init; }

    /// <summary>Edit footprint and its cell-level comparison.</summary>
    public required ProofEdit Edit { get; init; }

    /// <summary>Stage names in run order.</summary>
    public required IReadOnlyList<string> Stages { get; init; }

    /// <summary>Member changes between consecutive stage pairs.</summary>
    public required IReadOnlyList<ProofMemberChanges> MemberChanges { get; init; }

    /// <summary>Generated-field fingerprints per stage.</summary>
    public required IReadOnlyList<ProofFingerprint> Fingerprints { get; init; }

    /// <summary>Object counts per stage.</summary>
    public required IReadOnlyList<ProofObjectCount> ObjectCounts { get; init; }

    /// <summary>Checks that were not evaluated in this run, with the reason.</summary>
    public required IReadOnlyList<string> NotEvaluated { get; init; }

    /// <summary>Stated limits of the measurements in this run.</summary>
    public required IReadOnlyList<string> Limitations { get; init; }

    /// <summary>Names of the checks that failed.</summary>
    public required IReadOnlyList<string> FailedChecks { get; init; }

    /// <summary>True only when every evaluated check passed and none is listed in <see cref="FailedChecks"/>.</summary>
    public required bool AllPassed { get; init; }

    /// <summary>The SidesList team-entry proof: the stored forms, the two transitions, and the third resave; null when not recorded.</summary>
    public ProofTeamEntryProof? TeamEntryProof { get; init; }

    /// <summary>Determinism repeat result; null when not recorded.</summary>
    public ProofDeterminism? Determinism { get; init; }

    /// <summary>Member changes of the resaves and the decision note; null when not recorded.</summary>
    public ProofResave? Resave { get; init; }

    /// <summary>Serializes the receipt as camelCase, indented JSON.</summary>
    public static string Serialize(SedanPackageProofReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        return JsonSerializer.Serialize(receipt, Options);
    }

    /// <summary>
    /// Writes the receipt to <c>sedan-package-proof-receipt.json</c> in <paramref name="directory"/>, creating the
    /// directory when missing and overwriting an existing file of that name. Nothing else is deleted or modified.
    /// </summary>
    public static string WriteTo(SedanPackageProofReceipt receipt, string directory)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        Directory.CreateDirectory(directory);

        var path = Path.GetFullPath(Path.Combine(directory, FileName));
        File.WriteAllText(path, Serialize(receipt) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return path;
    }

    /// <summary>Georeferencing and grid geometry of the package.</summary>
    public sealed record ProofTransform(
        double MetersPerGameUnit,
        double VerticalOriginMeters,
        double VerticalExaggeration,
        double OriginEastingMeters,
        double OriginNorthingMeters,
        int GridWidth,
        int GridHeight,
        int BorderWidth,
        double NodeSpacingGameUnits,
        double HeightQuantumGameUnits,
        double CropMinimumGameUnits,
        int? ImageryPixelsPerSample = null);

    /// <summary>Grid sample description of one site, with the seam and edge flags.</summary>
    public sealed record ProofSample(
        double GridX,
        double GridY,
        int ChunkX,
        int ChunkY,
        int I0,
        int J0,
        int I1,
        int J1,
        double FractionX,
        double FractionY,
        double GameZ,
        bool CrossesChunkSeam,
        bool TouchesMapEdge);

    /// <summary>Budget A and Budget B results of one site at one stage.</summary>
    public sealed record ProofStageBudgets(
        string Stage,
        double GridGameZ,
        double RestoredMeters,
        double BudgetAResidualMeters,
        bool BudgetAPassed,
        double BudgetBResidualGameUnits,
        bool BudgetBPassed);

    /// <summary>One proof site with its position, sample, per-stage budgets, sector, and frame cross-check deltas.</summary>
    public sealed record ProofSite(
        string Id,
        double TruthMeters,
        double UtmX,
        double UtmY,
        double GameX,
        double GameY,
        double PayloadGameZ,
        double PayloadResidualAMeters,
        ProofSample Sample,
        IReadOnlyList<ProofStageBudgets> StageBudgets,
        string? Sector = null,
        double FrameDeltaX = 0d,
        double FrameDeltaY = 0d);

    /// <summary>One import-report check. Fields are strings so each check can carry its own units.</summary>
    public sealed record ProofCheck(string Name, string Status, string? Expected, string? Actual, string? Tolerance, string? Units);

    /// <summary>One imagery sample at one stage; deltas are sampled minus expected.</summary>
    public sealed record ProofImagery(
        string Stage,
        string Name,
        int GlobalColumn,
        int GlobalRowFromSouth,
        int ChunkX,
        int ChunkY,
        int R,
        int G,
        int B,
        int ExpectedR,
        int ExpectedG,
        int ExpectedB,
        int DeltaR,
        int DeltaG,
        int DeltaB,
        bool Passed);

    /// <summary>The edit brush, the object facts it touched, and the cell-level comparison.</summary>
    public sealed record ProofEdit(
        string Brush,
        IReadOnlyList<ObjectFact> ObjectFacts,
        int FootprintCellCount,
        int ChangedCellCount,
        int MaxDeltaUnits,
        int ProtectedCellCount,
        int OutsideFootprintCount,
        int InsideProtectedCount);

    /// <summary>Member inventory changes between two stages, with the changed key lists.</summary>
    public sealed record ProofMemberChanges(
        string FromStage,
        string ToStage,
        int AddedCount,
        int RemovedCount,
        int ChangedCount,
        int ChangedGeneratedOnlyCount,
        int ChangedRetainedCount,
        int ChangedHeightsCount,
        int ChangedOtherCount,
        IReadOnlyList<string> ChangedGeneratedOnly,
        IReadOnlyList<string> ChangedRetained,
        IReadOnlyList<string> ChangedHeights,
        IReadOnlyList<string> ChangedOther);

    /// <summary>Generated-field fingerprint of one stage.</summary>
    public sealed record ProofFingerprint(string Stage, GeneratedFieldsFingerprint Fingerprint);

    /// <summary>Placed object counts of one stage, in total and per type name.</summary>
    public sealed record ProofObjectCount(string Stage, int Total, IReadOnlyDictionary<string, int> ByType);

    /// <summary>One stored SidesList form: the copied member's length and hash, its player and team counts, and per-team entry lines.</summary>
    public sealed record ProofForm(string Form, long ByteLength, string Sha256, int PlayerCount, int TeamCount, IReadOnlyList<string> TeamLines);

    /// <summary>One removed team entry: the team, its key, type, stored value text, and raw bytes in hex.</summary>
    public sealed record ProofRemovedEntry(int Team, string Key, string Type, string ValueText, string RawHex);

    /// <summary>One SidesList transition: the permitted removals, the team differences, the replay and model checks, and the package-level manifest check.</summary>
    public sealed record ProofTransition(
        string Transition,
        IReadOnlyList<string> PermittedRemovalKeys,
        IReadOnlyList<ProofRemovedEntry> Removed,
        IReadOnlyList<string> Added,
        IReadOnlyList<string> Changed,
        bool HeaderAndPlayersIdentical,
        bool TeamCountAndOrderMatch,
        bool ReplayFaithfulEarlier,
        bool ReplayFaithfulLater,
        IReadOnlyList<string> ByteOffsetDifferences,
        IReadOnlyList<string> ModelDifferences,
        bool ManifestEquivalentExceptSidesListEntry,
        bool Passed,
        IReadOnlyList<string> Failures);

    /// <summary>The SidesList team-entry proof: the four stored forms, the two transitions, and the third-resave byte identity.</summary>
    public sealed record ProofTeamEntryProof(
        IReadOnlyList<ProofForm> Forms,
        ProofTransition FirstTransition,
        ProofTransition SecondTransition,
        bool ThirdResaveByteIdentical);

    /// <summary>Determinism repeat: identical inputs reproduce every inventory at each save.</summary>
    public sealed record ProofDeterminism(
        bool RepeatIdentical,
        bool RepeatFirstSaveEqual,
        bool RepeatResaveEqual,
        bool RepeatSecondResaveEqual,
        bool RepeatThirdResaveEqual);

    /// <summary>Member changes of the resaves and the proof decision note.</summary>
    public sealed record ProofResave(
        IReadOnlyList<string> Added,
        IReadOnlyList<string> Removed,
        IReadOnlyList<string> Changed,
        IReadOnlyList<string> SecondChanged,
        IReadOnlyList<string> ThirdChanged,
        string Decision);
}
