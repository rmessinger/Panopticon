using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// JSON receipt of one skirmish package proof run. The record holds only values the caller supplies; serialization
/// writes camelCase, indented JSON with enum names as strings.
/// </summary>
public sealed record SedanSkirmishProofReceipt
{
    /// <summary>File name written by <see cref="WriteTo"/>.</summary>
    public const string FileName = "sedan-skirmish-proof-receipt.json";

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

    /// <summary>Operator root and installation availability, with the reasons for anything not checked.</summary>
    public required ProofAvailability Availability { get; init; }

    /// <summary>Slots, move order, and run length as declared.</summary>
    public required ProofInputs Inputs { get; init; }

    /// <summary>Pin checks of the operator sources.</summary>
    public required IReadOnlyList<SedanPackageProofPinCheck> Pins { get; init; }

    /// <summary>Frozen selection digest the run was pinned to.</summary>
    public required string FrozenSelectionDigest { get; init; }

    /// <summary>Per-site Budget A on this package, with the grid sample.</summary>
    public required IReadOnlyList<ProofSite> Sites { get; init; }

    /// <summary>Imagery control samples on the reopened package.</summary>
    public required IReadOnlyList<ProofImagery> Imagery { get; init; }

    /// <summary>Operator root used by the run, or null for a synthetic run.</summary>
    public string? ProofRoot { get; init; }

    /// <summary>Number of files inventoried under the operator root, or null for a synthetic run.</summary>
    public int? OperatorRootFileCount { get; init; }

    /// <summary>Whether the operator root inventory stayed unchanged, or null for a synthetic run.</summary>
    public bool? OperatorRootUnchanged { get; init; }

    /// <summary>Checks of the import report.</summary>
    public required IReadOnlyList<SedanPackageProofReceipt.ProofCheck> ImportReportChecks { get; init; }

    /// <summary>Null when the package flow did not complete.</summary>
    public required ProofPackage? Package { get; init; }

    /// <summary>Null when the package flow did not complete.</summary>
    public required ProofTerrain? Terrain { get; init; }

    /// <summary>Installed play: scene facts, the move proof, and the per-sample passability.</summary>
    /// <summary>Null when the installed play did not run.</summary>
    public required ProofPlay? Play { get; init; }

    /// <summary>Null when the package flow did not complete.</summary>
    public required ProofCapture? Capture { get; init; }

    /// <summary>Checks that were not evaluated in this run, with the reason.</summary>
    public required IReadOnlyList<string> NotEvaluated { get; init; }

    /// <summary>Stated limits of the measurements in this run.</summary>
    public required IReadOnlyList<string> Limitations { get; init; }

    /// <summary>Names of the checks that failed.</summary>
    public required IReadOnlyList<string> FailedChecks { get; init; }

    /// <summary>True only when every evaluated check passed and none is listed in <see cref="FailedChecks"/>.</summary>
    public required bool AllPassed { get; init; }

    /// <summary>Serializes the receipt as camelCase, indented JSON.</summary>
    public static string Serialize(SedanSkirmishProofReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);

        return JsonSerializer.Serialize(receipt, Options);
    }

    /// <summary>
    /// Writes the receipt to <c>sedan-skirmish-proof-receipt.json</c> in <paramref name="directory"/>, creating the
    /// directory when missing and overwriting an existing file of that name. Nothing else is deleted or modified.
    /// </summary>
    public static string WriteTo(SedanSkirmishProofReceipt receipt, string directory)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        Directory.CreateDirectory(directory);

        var path = Path.GetFullPath(Path.Combine(directory, FileName));
        File.WriteAllText(path, Serialize(receipt) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return path;
    }

    /// <summary>Operator availability: whether the root and the installation were present, and notes on what was skipped.</summary>
    public sealed record ProofAvailability(bool? OperatorRootPresent, bool? InstallationFound, IReadOnlyList<string> Notes);

    /// <summary>One declared slot.</summary>
    public sealed record ProofSlot(int Slot, string Faction, bool IsHuman, double GameX, double GameY);

    /// <summary>The declared move order: the slot and the target in game units.</summary>
    public sealed record ProofMoveOrder(int Slot, double TargetGameX, double TargetGameY);

    /// <summary>Declared inputs of the run.</summary>
    public sealed record ProofInputs(IReadOnlyList<ProofSlot> Slots, ProofMoveOrder MoveOrder, int LogicFrames, int CaptureStride);

    /// <summary>One site: its frozen truth, its game position, its Budget A on this package, and the grid sample.</summary>
    public sealed record ProofSite(string Id, double? TruthMeters, double GameX, double GameY, double? BudgetAResidualMeters, bool? BudgetAPassed, SedanPackageProofGridSample? Sample);

    /// <summary>Generated member counts of the saved package against the chunk count.</summary>
    public sealed record ProofMemberCounts(int Materials, int Masks, int Imagery, int ChunkCount);

    /// <summary>One SidesList player read back from the reopened package.</summary>
    public sealed record ProofPlayer(string Name, string Faction);

    /// <summary>One start waypoint read back from the reopened package and whether it matches the declaration.</summary>
    public sealed record ProofStartWaypoint(string Name, double? X, double? Y, bool Matches, string? Carrier);

    /// <summary>The saved package: member counts, retention, the SidesList players, and the start waypoints.</summary>
    public sealed record ProofPackage(ProofMemberCounts MemberCounts, bool RetentionEngaged, IReadOnlyList<ProofPlayer> Players, IReadOnlyList<ProofStartWaypoint> StartWaypoints);

    /// <summary>Vertical transform: restored metres = origin + game Z * metres per game unit / exaggeration.</summary>
    public sealed record ProofTransform(double MetersPerGameUnit, double VerticalOriginMeters, double VerticalExaggeration, double OriginEastingMeters, double OriginNorthingMeters);

    /// <summary>Resolved imagery control and its package sample, null when sampling failed.</summary>
    public sealed record ProofImagery(string Name, double GameX, double GameY, ImagerySample? Sample);

    /// <summary>One terrain point: its game position, cell, passability, and restored metres.</summary>
    public sealed record ProofTerrainPoint(string Name, double GameX, double GameY, int CellX, int CellY, bool Passable, double RestoredMeters);

    /// <summary>A start or the move target with its 5 x 5 block check.</summary>
    public sealed record ProofStartTerrain(string Name, ProofTerrainPoint Point, bool Block5x5Passable);

    /// <summary>Terrain feasibility: every start, the move target, and the move line sampled every 10 game units.</summary>
    public sealed record ProofTerrain(ProofTransform Transform, IReadOnlyList<ProofStartTerrain> Starts, int MoveSlot, ProofStartTerrain MoveTarget, IReadOnlyList<ProofTerrainPoint> MoveLine, bool MoveLineAllPassable);

    /// <summary>One player of the running scene as the engine reports it.</summary>
    public sealed record ProofScenePlayer(int Index, string? Side, bool IsHuman, bool AiPlayerAttached);

    /// <summary>A scene start waypoint for one slot.</summary>
    public sealed record ProofPlayStart(int Slot, double? X, double? Y, bool Matches);

    /// <summary>The nearest structure of a slot's faction to its start.</summary>
    public sealed record ProofStartBuilding(string Faction, double? DistanceToStart);

    /// <summary>The ordered unit at the start and end of the run.</summary>
    public sealed record ProofUnit(string TypeName, string? OwnerSide, double StartX, double StartY, bool DestroyedAtStart, double EndX, double EndY, bool DestroyedAtEnd);

    /// <summary>The ordered unit at one logic frame, with its passability and restored metres.</summary>
    public sealed record ProofPlaySample(int LogicFrame, double X, double Y, bool Passable, double RestoredMeters, bool IsDestroyed);

    /// <summary>Objects owned by one slot's faction player at the start and end of the run.</summary>
    public sealed record ProofObjectCount(int Slot, string Faction, int Start, int End);

    /// <summary>The installed play: scene facts, the move proof, the samples, and the object counts.</summary>
    public sealed record ProofPlay(
        IReadOnlyList<ProofScenePlayer> ScenePlayers,
        IReadOnlyList<ProofPlayStart> StartWaypoints,
        IReadOnlyList<ProofStartBuilding> StartBuildings,
        ProofUnit? Unit,
        ProofMoveOrder MoveOrder,
        IReadOnlyList<ProofPlaySample> Samples,
        double Displacement,
        double InitialDistanceToTarget,
        double FinalDistanceToTarget,
        int StartLogicFrame,
        int LogicFramesAdvanced,
        IReadOnlyList<ProofObjectCount> ObjectCounts);

    /// <summary>Luminance of the last captured frame.</summary>
    public sealed record ProofLuminance(double BrightFraction, double Minimum, double Maximum, double Mean, int Distinct, double StandardDeviation);

    /// <summary>The captured frames: directory, file names in capture order, the overview, and the luminance of the last frame.</summary>
    public sealed record ProofCapture(
        string Directory,
        IReadOnlyList<string> FrameFiles,
        string OverviewFrame,
        ProofLuminance? Luminance,
        string? FinalOverviewFrame,
        string? HighOverviewFrame,
        ProofLuminance? FinalOverviewLuminance,
        ProofLuminance? HighOverviewLuminance);
}
