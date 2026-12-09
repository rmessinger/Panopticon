using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Geospatial.Projection;
using Panopticon.Logic.Map;
using Panopticon.Terrain;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>A site to verify: its game position, optional frozen truth, and optional UTM position for the frame cross-check.</summary>
internal sealed record SedanPackageProofSite(string Id, string? Sector, double? TruthMeters, double? UtmX, double? UtmY, double GameX, double GameY);

/// <summary>An imagery control. When longitude and latitude are present the flow resolves the game position from them.</summary>
internal sealed record SedanPackageProofImageryControl(string Name, double? Longitude, double? Latitude, double GameX, double GameY, int R, int G, int B, int ToleranceBytes);

/// <summary>The one recorded edit: a mound stroke and one placed object.</summary>
internal sealed record SedanPackageProofEdit(float BrushGameX, float BrushGameY, int BrushRadiusCells, float BrushStrength, int BrushHeightDelta, string ObjectTypeName, float ObjectGameX, float ObjectGameY);

/// <summary>Verification facts of one stage of the flow.</summary>
internal sealed record SedanPackageProofStage(
    string Name,
    IReadOnlyList<SedanPackageProofGridSample> Samples,
    IReadOnlyList<SedanPackageProofBudgetA> BudgetA,
    IReadOnlyList<SedanPackageProofBudgetB> BudgetB,
    IReadOnlyList<ImagerySample> Imagery,
    IReadOnlyList<ImagerySample> PackageImagery,
    GeneratedFieldsFingerprint Fingerprint,
    IReadOnlyList<ObjectFact> Objects,
    bool GridEqualsEditedGrid,
    bool EditObjectPresent,
    int CentreHeightUnits);

/// <summary>Georeferencing and grid geometry of the standalone payload and the imported package.</summary>
internal sealed record SedanPackageProofTransformFacts(
    double MetersPerGameUnit,
    double VerticalOriginMeters,
    double VerticalExaggeration,
    double OriginEastingMeters,
    double OriginNorthingMeters,
    int GridWidth,
    int GridHeight,
    int BorderWidth,
    int? ImageryPixelsPerSample);

/// <summary>Standalone payload height at one site, its frame cross-check deltas, and its Budget A when truth exists.</summary>
internal sealed record SedanPackageProofPayloadSample(string SiteId, double GameX, double GameY, double PayloadGameZ, double CrossDeltaX, double CrossDeltaY, SedanPackageProofBudgetA? PayloadBudgetA);

/// <summary>An imagery control with its game position, its payload sample, and its expected colour.</summary>
internal sealed record SedanPackageProofResolvedImagery(string Name, double GameX, double GameY, RgbaValue Payload, int ExpectedR, int ExpectedG, int ExpectedB, int ToleranceBytes);

/// <summary>Edit outcome: the brush footprint, the cell-level comparison, and the placed object facts.</summary>
internal sealed record SedanPackageProofEditFacts(
    string Brush,
    bool Applied,
    int FootprintCellCount,
    int ChangedCellCount,
    int MaxDeltaUnits,
    int ProtectedCellCount,
    int OutsideFootprintCount,
    int InsideProtectedCount,
    IReadOnlyList<ObjectFact> ObjectFacts);

/// <summary>One stored SidesList form: its copied member's length and hash, its player and team counts, and per-team entry lines.</summary>
internal sealed record SedanPackageProofSidesForm(string Form, long ByteLength, string Sha256, int PlayerCount, int TeamCount, IReadOnlyList<string> TeamLines);

/// <summary>One transition of the two proven transitions: the permitted removal keys, the team proof, and the package-level checks.</summary>
internal sealed record SedanPackageProofTransitionProof(
    string Name,
    IReadOnlyList<string> PermittedRemovalKeys,
    TeamEntryTransition? Sides,
    bool ManifestEquivalentExceptSidesListEntry,
    bool Passed,
    IReadOnlyList<string> Failures);

/// <summary>The SidesList proof: the stored forms and the two transitions. The third resave is checked byte for byte.</summary>
internal sealed record SedanPackageProofTeamEntryProof(
    IReadOnlyList<SedanPackageProofSidesForm> Forms,
    SedanPackageProofTransitionProof FirstTransition,
    SedanPackageProofTransitionProof SecondTransition,
    bool ThirdResaveByteIdentical);

/// <summary>Result of the determinism repeat: an independent pass with identical inputs, compared at each save.</summary>
internal sealed record SedanPackageProofDeterminism(bool RepeatIdentical, bool RepeatFirstSaveEqual, bool RepeatResaveEqual, bool RepeatSecondResaveEqual, bool RepeatThirdResaveEqual);

/// <summary>Member changes of the first resave, and the changes of the second and third no-edit resaves.</summary>
internal sealed record SedanPackageProofResave(IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Changed, IReadOnlyList<string> SecondChanged, IReadOnlyList<string> ThirdChanged);

/// <summary>Inputs of one flow run. Defaults follow the frozen Sedan proof protocol.</summary>
internal sealed class SedanPackageProofInputs
{
    public required string Scope { get; init; }

    public required string ManifestPath { get; init; }

    public required PreviewTextureMap TextureMap { get; init; }

    public required string MapName { get; init; }

    public required IReadOnlyList<SedanPackageProofSite> Sites { get; init; }

    public required IReadOnlyList<SedanPackageProofImageryControl> ImageryControls { get; init; }

    public required SedanPackageProofEdit Edit { get; init; }

    public int ProtectedRadiusCells { get; init; } = 3;

    public double SiteBudgetALimitMeters { get; init; } = SedanProofBudgets.EngineeringLimitMeters;

    public double FrameCrossCheckToleranceGameUnits { get; init; } = 0.005d;
}

/// <summary>Everything one flow run observed. Failed expectations are listed in <see cref="FailedChecks"/>, not thrown.</summary>
internal sealed class SedanPackageProofFlowResult
{
    public required string Scope { get; init; }

    public required SedanPackageProofTransformFacts Transform { get; init; }

    public required IReadOnlyList<SedanPackageProofSite> Sites { get; init; }

    public required IReadOnlyList<SedanPackageProofPayloadSample> PayloadSamples { get; init; }

    public required IReadOnlyList<SedanPackageProofReceipt.ProofCheck> ImportReportChecks { get; init; }

    public required IReadOnlyList<SedanPackageProofResolvedImagery> ImageryControls { get; init; }

    public required SedanPackageProofEditFacts EditFacts { get; init; }

    public required IReadOnlyList<SedanPackageProofStage> Stages { get; init; }

    public required IReadOnlyDictionary<string, string> FirstSaveInventory { get; init; }

    public required IReadOnlyDictionary<string, string> ResaveInventory { get; init; }

    public required MemberChanges ResaveChanges { get; init; }

    public required bool ParityIdentical { get; init; }

    public required int ParityKeyCount { get; init; }

    public required bool RetentionEngagedOnOrdinaryOpen { get; init; }

    public required IReadOnlyList<string> NotEvaluated { get; init; }

    public required IReadOnlyList<string> Limitations { get; init; }

    public required IReadOnlyList<string> FailedChecks { get; init; }

    public required bool AllPassed { get; init; }

    public required string FirstSaveDirectory { get; init; }

    public required string EvidenceDirectory { get; init; }

    public required SedanPackageProofTeamEntryProof TeamEntry { get; init; }

    public required SedanPackageProofDeterminism Determinism { get; init; }

    public required SedanPackageProofResave Resave { get; init; }
}

/// <summary>
/// One shared flow over the Sedan package proof: standalone payload, WorldBuilder import, one recorded edit, first
/// save, ordinary reopen with in-place resave, fresh reload, and the no-edit resaves. Verifiers come from the Sedan package proof files.
/// </summary>
internal static class SedanPackageProofFlow
{
    /// <summary>Stage names in run order.</summary>
    public const string ImportDocumentStage = "import-document";

    public const string FirstSaveStage = "first-save";

    public const string FreshReloadStage = "fresh-reload";

    /// <summary>Bytes allowed between the package sample and the payload sample of one channel.</summary>
    private const int PackageVersusPayloadToleranceBytes = 1;

    private const string ControlPointCategory = "control-point";

    private const string AbsoluteVerticalSuffix = "absolute-vertical";

    private const string ResaveLabel = "resave";

    private const string SecondResaveLabel = "second-resave";

    private const string ThirdResaveLabel = "third-resave";

    private const string SidesListMember = "retained/SidesList.bin";

    private const string EvidenceDirectoryName = "evidence";

    private const string Absent = "absent";

    private const double ObjectPositionToleranceGameUnits = 1e-3d;

    private const string FirstTransitionName = "first transition (first-save -> resave)";

    private const string SecondTransitionName = "second transition (resave -> second-resave)";

    private static readonly string[] ImageryChannels = ["red", "green", "blue"];

    /// <summary>
    /// Removed keys of the first transition, per team: five empty strings. The names come from the writer's name table for the
    /// in-memory first-save model (the reader's positional names map these entries to unit-slot names instead).
    /// </summary>
    private static readonly string[] FirstTransitionKeys = ["teamAllClearScript", "teamDescription", "teamProductionCondition", "teamTransport", "teamReinforcementOrigin"];

    /// <summary>Removed keys of the second transition, per team: two empty script strings.</summary>
    private static readonly string[] SecondTransitionKeys = ["teamOnDestroyedScript", "teamEnemySightedScript"];

    private static readonly string[] NotEvaluatedChecks =
    [
        "horizontal accuracy: no claim",
        "in-engine bilinear sampling and play: R5 group 3",
        "B1 timing: R5 group 4",
    ];

    private static readonly string[] Limitations =
    [
        "The package imagery sampler clamps only the lower outer boundary (global index 0); the upper boundary is not clamped.",
        "Parity with converter output is a consistency check, not an accuracy check.",
        "The grid sample interpolates stored 16-bit heights only.",
    ];

    private const string ResaveDecision = "The first two saves of this import-authored package are NOT byte-stable in retained/SidesList.bin (379, 319, then 295 bytes). Tracked by WP1055. This proof verifies only the exact per-team entry removals of those two transitions on this fixture (five empty team strings, then two empty team strings, becoming absent); it is not a general equivalence and it changes no control-point or imagery tolerance.";

    /// <summary>Runs the whole flow. Only unrecoverable failures throw; every violated expectation is a failed check.</summary>
    public static SedanPackageProofFlowResult Run(SedanPackageProofInputs inputs, string scratchRoot)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchRoot);

        var failed = new List<string>();
        var payloadDiagnostics = new GeoDiagnosticBag();

        // Step 1: standalone payload, frame cross-check, payload heights and imagery.
        var payloadImport = GeospatialImporter.Run(inputs.ManifestPath, Path.Combine(scratchRoot, "payload"));

        if (!payloadImport.Success || payloadImport.PayloadPath is null)
        {
            throw new InvalidOperationException($"The standalone payload import failed: {Describe(payloadImport.Diagnostics.Select(diagnostic => diagnostic.Message))}");
        }

        using var reader = GeneratedMapPayloadReader.Open(payloadImport.PayloadPath, payloadDiagnostics)
            ?? throw new InvalidOperationException($"The payload reader would not open {payloadImport.PayloadPath}: {Describe(payloadDiagnostics.Items.Select(diagnostic => diagnostic.Message))}");

        var grid = reader.Metadata.Grid;
        var transform = grid.Transform;
        var expectedWidth = (grid.ChunksX * ChunkLayout.IntervalsPerChunk) + 1;
        var expectedHeight = (grid.ChunksY * ChunkLayout.IntervalsPerChunk) + 1;
        var chunkCount = grid.ChunksX * grid.ChunksY;
        var pixelsPerSample = grid.ImageryPixelsPerSample;
        var manifestDeclaresControlPoints = ManifestDeclaresControlPoints(inputs.ManifestPath);

        if (expectedWidth <= 0 || expectedHeight <= 0)
        {
            throw new InvalidOperationException("The payload grid is empty.");
        }

        var payloadSamples = new List<SedanPackageProofPayloadSample>(inputs.Sites.Count);
        var payloadZById = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var site in inputs.Sites)
        {
            var deltaX = 0d;
            var deltaY = 0d;

            if (site.UtmX is { } utmX && site.UtmY is { } utmY)
            {
                deltaX = site.GameX - SedanProofBudgets.SiteGameX(utmX, transform.OriginEastingNorthing.X, transform.MetersPerGameUnit);
                deltaY = site.GameY - SedanProofBudgets.SiteGameY(utmY, transform.OriginEastingNorthing.Y, transform.MetersPerGameUnit);
            }

            if (Math.Abs(deltaX) > inputs.FrameCrossCheckToleranceGameUnits || Math.Abs(deltaY) > inputs.FrameCrossCheckToleranceGameUnits)
            {
                failed.Add($"frame cross-check at {site.Id}: deltas {deltaX} and {deltaY} exceed {inputs.FrameCrossCheckToleranceGameUnits} game units");
            }

            if (!reader.TrySampleHeight(site.GameX, site.GameY, out var payloadZ, payloadDiagnostics))
            {
                failed.Add($"payload height sample failed at {site.Id}");
                payloadSamples.Add(new SedanPackageProofPayloadSample(site.Id, site.GameX, site.GameY, 0d, deltaX, deltaY, null));
                continue;
            }

            payloadZById[site.Id] = payloadZ;

            var payloadBudgetA = site.TruthMeters is { } truth
                ? AtLimit(SedanPackageProofGrid.BudgetA(site.Id, truth, payloadZ, transform.VerticalOriginMeters, transform.MetersPerGameUnit, transform.VerticalExaggeration), inputs.SiteBudgetALimitMeters)
                : null;

            if (site.TruthMeters is null)
            {
                failed.Add($"site {site.Id} has no frozen truth, so Budget A cannot be evaluated");
            }

            payloadSamples.Add(new SedanPackageProofPayloadSample(site.Id, site.GameX, site.GameY, payloadZ, deltaX, deltaY, payloadBudgetA));
        }

        var resolvedImagery = ResolveImagery(inputs, reader, transform, payloadDiagnostics, failed);

        // Step 2: the WorldBuilder import, with the control-point checks it reports.
        var import = WorldBuilderGeospatialImporter.Run(new WorldBuilderGeospatialImportOptions(inputs.ManifestPath, inputs.MapName, inputs.TextureMap, null));

        if (!import.Success || import.Document is null)
        {
            throw new InvalidOperationException($"The WorldBuilder import failed: {Describe(import.Diagnostics.Select(diagnostic => diagnostic.Message))}");
        }

        if (!import.TempDirectoriesRemoved)
        {
            failed.Add("the WorldBuilder import left its temporary directories behind");
        }

        var controlChecks = (import.Report?.ValidationChecks ?? Array.Empty<PayloadValidationCheck>())
            .Where(check => check.Category == ControlPointCategory)
            .ToList();

        foreach (var check in controlChecks.Where(check => check.Status == PayloadValidationStatus.Failed))
        {
            failed.Add($"control-point check {check.Name} failed");
        }

        foreach (var control in inputs.ImageryControls)
        {
            foreach (var channel in ImageryChannels)
            {
                RequirePassed(controlChecks, $"{control.Name}/{channel}", failed);
            }
        }

        if (manifestDeclaresControlPoints)
        {
            foreach (var site in inputs.Sites.Where(site => site.TruthMeters is not null))
            {
                RequirePassed(controlChecks, $"{site.Id}/{AbsoluteVerticalSuffix}", failed);
            }
        }

        var reportChecks = controlChecks
            .Select(check => new SedanPackageProofReceipt.ProofCheck(
                check.Name,
                check.Status.ToString(),
                Text(check.Expected),
                Text(check.Actual),
                Text(check.Tolerance),
                check.Units))
            .ToList();

        // Step 3: the imported document, cloned as the pre-edit grid.
        var document = import.Document;
        var border = (int)document.MapFile.HeightMapData.BorderWidth;
        var preGrid = (ushort[,])document.MapFile.HeightMapData.Elevations.Clone();

        if (preGrid.GetLength(0) != expectedWidth || preGrid.GetLength(1) != expectedHeight)
        {
            failed.Add($"the imported grid is {preGrid.GetLength(0)} by {preGrid.GetLength(1)}, expected {expectedWidth} by {expectedHeight}");
        }

        // The package-side fingerprint and objects of the import come from the converter reference: the import's own
        // temporary package is removed when the import returns.
        var referenceRoot = Path.Combine(scratchRoot, "reference-package");
        var reference = GeneratedMapPackageConverter.Convert(reader, inputs.MapName, referenceRoot, inputs.TextureMap, null);

        if (!reference.Success || reference.PackageRoot is null)
        {
            throw new InvalidOperationException($"The converter reference package failed: {Describe(reference.Diagnostics)}");
        }

        var referenceInterchange = new PackageReader(reference.PackageRoot).Read();
        var referenceInventory = SedanPackageProofPackage.HashMembers(reference.PackageRoot);
        var referenceImagery = SampleControls(resolvedImagery, pixelsPerSample, grid.ChunksX, grid.ChunksY, BuildImageryLookup(referenceInterchange), "reference package", failed);

        // Step 4: one recorded edit, skipped if its footprint touches a protected cell.
        var edit = inputs.Edit;
        var anchors = inputs.Sites.Select(site => (site.GameX, site.GameY))
            .Concat(resolvedImagery.Select(control => (control.GameX, control.GameY)))
            .ToList();
        var protectedCells = SedanPackageProofGrid.ProtectedCells(anchors, border, inputs.ProtectedRadiusCells, preGrid.GetLength(0), preGrid.GetLength(1));
        var brushCentre = SedanPackageProofGrid.CellOf(edit.BrushGameX, edit.BrushGameY, border);
        var footprint = SedanPackageProofGrid.Footprint(brushCentre, edit.BrushRadiusCells, preGrid.GetLength(0), preGrid.GetLength(1));
        var overlapCount = footprint.Count(cell => protectedCells.Contains(cell));
        var applied = overlapCount == 0;

        if (applied)
        {
            ApplyMound(document, edit, brushCentre, border);
            PlaceObject(document, edit);
        }
        else
        {
            failed.Add($"the edit footprint overlaps {overlapCount} protected cells; the edit was skipped");
        }

        var postGrid = (ushort[,])document.MapFile.HeightMapData.Elevations.Clone();
        var diff = SedanPackageProofGrid.Diff(preGrid, postGrid, footprint, protectedCells);

        if (diff.ChangedCellCount <= 0)
        {
            failed.Add("the brush edit changed no cell");
        }

        if (diff.OutsideFootprint.Count > 0)
        {
            failed.Add($"{diff.OutsideFootprint.Count} changed cells lie outside the edit footprint");
        }

        if (diff.InsideProtected.Count > 0)
        {
            failed.Add($"{diff.InsideProtected.Count} changed cells lie inside the protected set");
        }

        var importStage = BuildStage(
            ImportDocumentStage,
            preGrid,
            postGrid,
            border,
            inputs,
            edit,
            transform,
            payloadZById,
            referenceImagery,
            Array.Empty<ImagerySample>(),
            SedanPackageProofPackage.Fingerprint(referenceInterchange),
            SedanPackageProofPackage.ObjectFacts(referenceInterchange));

        // Step 5: first save, parity against the converter reference, and the first-save stage. The in-memory SidesList
        // model is captured before the save: it is the first transition's earlier model and must reproduce the stored member.
        var firstSaveModel = document.MapFile.SidesList;
        var packageRoot = Path.Combine(scratchRoot, "package");
        document.SaveAsPackage(packageRoot);
        var firstInventory = SedanPackageProofPackage.HashMembers(packageRoot);

        var firstStoredSides = File.ReadAllBytes(Path.Combine(packageRoot, SidesListMember));
        var firstReplayDifferences = SedanPackageProofSidesList.DescribeDifferences(SedanPackageProofSidesList.RetainLikeSave(firstSaveModel), firstStoredSides);

        if (firstReplayDifferences.Length > 0)
        {
            failed.Add($"first-save: the in-memory SidesList model does not reproduce the stored member ({firstReplayDifferences})");
        }

        RequireMemberCount(firstInventory, "layers/materials_", chunkCount, "material", failed);
        RequireMemberCount(firstInventory, "layers/masks_", chunkCount, "mask", failed);
        RequireMemberCount(firstInventory, "layers/imagery_", resolvedImagery.Count > 0 ? chunkCount : 0, "imagery", failed);

        var referenceKeys = SedanPackageProofPackage.KeysWithPrefix(referenceInventory, SedanPackageProofPackage.GeneratedOnlyPrefixes);
        var firstKeys = SedanPackageProofPackage.KeysWithPrefix(firstInventory, SedanPackageProofPackage.GeneratedOnlyPrefixes);
        var parityIdentical = referenceKeys.SequenceEqual(firstKeys, StringComparer.Ordinal)
            && referenceKeys.All(key => string.Equals(referenceInventory[key], firstInventory[key], StringComparison.Ordinal));

        if (!parityIdentical)
        {
            failed.Add("the generated-only members of the first save differ from the converter reference");
        }

        var firstDocument = EditorMap.OpenPackage(packageRoot);
        var firstInterchange = new PackageReader(packageRoot).Read();
        var firstObjects = SedanPackageProofPackage.ObjectFacts(firstInterchange);
        var firstFingerprint = SedanPackageProofPackage.Fingerprint(firstInterchange);
        var firstPackageImagery = SampleControls(resolvedImagery, pixelsPerSample, grid.ChunksX, grid.ChunksY, BuildImageryLookup(firstInterchange), FirstSaveStage, failed);
        var firstStage = BuildStage(
            FirstSaveStage,
            firstDocument.MapFile.HeightMapData.Elevations,
            postGrid,
            border,
            inputs,
            edit,
            transform,
            payloadZById,
            referenceImagery,
            firstPackageImagery,
            firstFingerprint,
            firstObjects);

        var evidenceRoot = Path.Combine(scratchRoot, EvidenceDirectoryName);
        var firstSidesFile = CopyEvidence(packageRoot, Path.Combine(evidenceRoot, FirstSaveStage));
        var manifestFirst = File.ReadAllText(Path.Combine(packageRoot, SedanPackageProofPackage.ManifestMember));

        // Step 6: ordinary reopen, then the first in-place resave.
        var reopened = EditorMap.OpenPackage(packageRoot);
        var retentionEngaged = reopened.PackageContext?.Generated is not null;

        if (!retentionEngaged)
        {
            failed.Add("the ordinary reopen did not engage retained-content retention");
        }

        if (!GridsEqual(reopened.MapFile.HeightMapData.Elevations, postGrid))
        {
            failed.Add("the ordinary reopen grid differs from the post-edit grid");
        }

        reopened.Save();
        var resaveInventory = SedanPackageProofPackage.HashMembers(packageRoot);
        var resaveChanges = SedanPackageProofPackage.Classify(firstInventory, resaveInventory);
        var resaveSidesFile = CopyEvidence(packageRoot, Path.Combine(evidenceRoot, ResaveLabel));
        var manifestResave = File.ReadAllText(Path.Combine(packageRoot, SedanPackageProofPackage.ManifestMember));

        // Step 7: fresh reload, compared with the post-resave inventory and the first-save fingerprint.
        var freshDocument = EditorMap.OpenPackage(packageRoot);
        var freshInterchange = new PackageReader(packageRoot).Read();
        var freshFingerprint = SedanPackageProofPackage.Fingerprint(freshInterchange);
        var freshStage = BuildStage(
            FreshReloadStage,
            freshDocument.MapFile.HeightMapData.Elevations,
            postGrid,
            border,
            inputs,
            edit,
            transform,
            payloadZById,
            referenceImagery,
            SampleControls(resolvedImagery, pixelsPerSample, grid.ChunksX, grid.ChunksY, BuildImageryLookup(freshInterchange), FreshReloadStage, failed),
            freshFingerprint,
            SedanPackageProofPackage.ObjectFacts(freshInterchange));

        if (freshFingerprint != firstFingerprint)
        {
            failed.Add("the fresh-reload fingerprint differs from the first-save fingerprint");
        }

        var freshChanges = SedanPackageProofPackage.Classify(resaveInventory, SedanPackageProofPackage.HashMembers(packageRoot));

        if (freshChanges.Added.Count + freshChanges.Removed.Count + freshChanges.Changed.Count > 0)
        {
            failed.Add("the fresh reload inventory differs from the post-resave inventory");
        }

        // Second and third no-edit resaves. The second may still change the first resave's bytes (proven below); the third must not.
        EditorMap.OpenPackage(packageRoot).Save();
        var secondInventory = SedanPackageProofPackage.HashMembers(packageRoot);
        var secondChanges = SedanPackageProofPackage.Classify(resaveInventory, secondInventory);
        var secondSidesFile = CopyEvidence(packageRoot, Path.Combine(evidenceRoot, SecondResaveLabel));
        var manifestSecond = File.ReadAllText(Path.Combine(packageRoot, SedanPackageProofPackage.ManifestMember));

        EditorMap.OpenPackage(packageRoot).Save();
        var thirdInventory = SedanPackageProofPackage.HashMembers(packageRoot);
        var thirdChanges = SedanPackageProofPackage.Classify(secondInventory, thirdInventory);
        var thirdSidesFile = CopyEvidence(packageRoot, Path.Combine(evidenceRoot, ThirdResaveLabel));
        var thirdByteIdentical = thirdChanges.Added.Count + thirdChanges.Removed.Count + thirdChanges.Changed.Count == 0;

        if (!thirdByteIdentical)
        {
            failed.Add($"the third no-edit resave changed the package: added [{string.Join(", ", thirdChanges.Added)}], removed [{string.Join(", ", thirdChanges.Removed)}], changed [{string.Join(", ", thirdChanges.Changed)}]");
        }

        // The SidesList proof: two transitions, each decoded from the stored bytes and compared with its models.
        var firstBytes = File.ReadAllBytes(firstSidesFile);
        var resaveBytes = File.ReadAllBytes(resaveSidesFile);
        var secondBytes = File.ReadAllBytes(secondSidesFile);
        var thirdBytes = File.ReadAllBytes(thirdSidesFile);

        // Each later model is the earlier model with the transition's permitted keys set to null; the repository reader is
        // not used for the proof, because its positional names do not reproduce the resave members (recorded in the notes).
        // ProveTransition confirms each member is the writer's output for its model, byte for byte.
        var resaveModel = SedanPackageProofSidesList.WithoutTeamKeys(firstSaveModel, FirstTransitionKeys);
        var secondModel = SedanPackageProofSidesList.WithoutTeamKeys(resaveModel, SecondTransitionKeys);

        var firstTransition = ProveTransition(
            FirstTransitionName,
            firstBytes,
            resaveBytes,
            firstSaveModel,
            resaveModel,
            FirstTransitionKeys,
            manifestFirst,
            manifestResave,
            firstInventory,
            resaveInventory,
            failed);

        var secondTransition = ProveTransition(
            SecondTransitionName,
            resaveBytes,
            secondBytes,
            resaveModel,
            secondModel,
            SecondTransitionKeys,
            manifestResave,
            manifestSecond,
            resaveInventory,
            secondInventory,
            failed);

        var forms = new[]
        {
            FormOf(FirstSaveStage, firstSidesFile, firstBytes, firstSaveModel, failed),
            FormOf(ResaveLabel, resaveSidesFile, resaveBytes, resaveModel, failed),
            FormOf(SecondResaveLabel, secondSidesFile, secondBytes, secondModel, failed),
            FormOf(ThirdResaveLabel, thirdSidesFile, thirdBytes, secondModel, failed),
        };

        // Determinism: an independent pass with identical inputs repeats every save and must reproduce each inventory.
        var repeatFirstEqual = false;
        var repeatResaveEqual = false;
        var repeatSecondEqual = false;
        var repeatThirdEqual = false;
        var repeatImport = WorldBuilderGeospatialImporter.Run(new WorldBuilderGeospatialImportOptions(inputs.ManifestPath, inputs.MapName, inputs.TextureMap, null));

        if (!repeatImport.Success || repeatImport.Document is null)
        {
            failed.Add($"the repeat import failed: {Describe(repeatImport.Diagnostics.Select(diagnostic => diagnostic.Message))}");
        }
        else
        {
            var repeatDocument = repeatImport.Document;

            if (applied)
            {
                ApplyMound(repeatDocument, edit, brushCentre, border);
                PlaceObject(repeatDocument, edit);
            }

            var repeatRoot = Path.Combine(scratchRoot, "package-repeat");
            repeatDocument.SaveAsPackage(repeatRoot);
            var repeatFirst = SedanPackageProofPackage.HashMembers(repeatRoot);
            EditorMap.OpenPackage(repeatRoot).Save();
            var repeatResave = SedanPackageProofPackage.HashMembers(repeatRoot);
            EditorMap.OpenPackage(repeatRoot).Save();
            var repeatSecond = SedanPackageProofPackage.HashMembers(repeatRoot);
            EditorMap.OpenPackage(repeatRoot).Save();
            var repeatThird = SedanPackageProofPackage.HashMembers(repeatRoot);

            repeatFirstEqual = InventoriesEqual(firstInventory, repeatFirst);
            repeatResaveEqual = InventoriesEqual(resaveInventory, repeatResave);
            repeatSecondEqual = InventoriesEqual(secondInventory, repeatSecond);
            repeatThirdEqual = InventoriesEqual(thirdInventory, repeatThird);
        }

        var repeatIdentical = repeatFirstEqual && repeatResaveEqual && repeatSecondEqual && repeatThirdEqual;

        if (!repeatIdentical)
        {
            failed.Add($"the determinism repeat differs: first save {repeatFirstEqual}, resave {repeatResaveEqual}, second resave {repeatSecondEqual}, third resave {repeatThirdEqual}");
        }

        var stages = new[] { importStage, firstStage, freshStage };

        foreach (var stage in stages)
        {
            RecordBudgetFailures(stage, failed);
        }

        foreach (var stage in new[] { firstStage, freshStage })
        {
            if (!stage.GridEqualsEditedGrid)
            {
                failed.Add($"{stage.Name}: the grid differs from the post-edit grid");
            }

            if (applied && !stage.EditObjectPresent)
            {
                failed.Add($"{stage.Name}: the edit object is absent");
            }
        }

        var editObjects = SedanPackageProofPackage.ObjectsOfType(firstObjects, edit.ObjectTypeName);

        return new SedanPackageProofFlowResult
        {
            Scope = inputs.Scope,
            Transform = new SedanPackageProofTransformFacts(
                transform.MetersPerGameUnit,
                transform.VerticalOriginMeters,
                transform.VerticalExaggeration,
                transform.OriginEastingNorthing.X,
                transform.OriginEastingNorthing.Y,
                expectedWidth,
                expectedHeight,
                border,
                pixelsPerSample),
            Sites = inputs.Sites,
            PayloadSamples = payloadSamples,
            ImportReportChecks = reportChecks,
            ImageryControls = resolvedImagery,
            EditFacts = new SedanPackageProofEditFacts(
                string.Create(CultureInfo.InvariantCulture, $"mound radius {edit.BrushRadiusCells} strength {edit.BrushStrength} delta {edit.BrushHeightDelta} at ({edit.BrushGameX}, {edit.BrushGameY})"),
                applied,
                footprint.Count,
                diff.ChangedCellCount,
                diff.MaxDeltaUnits,
                protectedCells.Count,
                diff.OutsideFootprint.Count,
                diff.InsideProtected.Count,
                editObjects),
            Stages = stages,
            FirstSaveInventory = firstInventory,
            ResaveInventory = resaveInventory,
            ResaveChanges = resaveChanges,
            ParityIdentical = parityIdentical,
            ParityKeyCount = referenceKeys.Count,
            RetentionEngagedOnOrdinaryOpen = retentionEngaged,
            NotEvaluated = NotEvaluatedChecks,
            Limitations = BuildLimitations(firstFingerprint, manifestDeclaresControlPoints),
            FailedChecks = failed,
            AllPassed = failed.Count == 0,
            FirstSaveDirectory = packageRoot,
            EvidenceDirectory = evidenceRoot,
            TeamEntry = new SedanPackageProofTeamEntryProof(forms, firstTransition, secondTransition, thirdByteIdentical),
            Determinism = new SedanPackageProofDeterminism(repeatIdentical, repeatFirstEqual, repeatResaveEqual, repeatSecondEqual, repeatThirdEqual),
            Resave = new SedanPackageProofResave(
                resaveChanges.Added,
                resaveChanges.Removed,
                resaveChanges.Changed,
                secondChanges.Changed,
                thirdChanges.Changed),
        };
    }

    /// <summary>Builds the receipt with every property filled; operator-only properties take neutral values.</summary>
    public static SedanPackageProofReceipt BuildReceipt(SedanPackageProofFlowResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var importStage = result.Stages.Single(stage => stage.Name == ImportDocumentStage);

        var sites = result.Sites.Select(site =>
        {
            var payload = result.PayloadSamples.FirstOrDefault(sample => sample.SiteId == site.Id);
            var importSample = importStage.Samples.Single(sample => sample.SiteId == site.Id);
            var budgets = result.Stages.Select(stage =>
            {
                var budgetA = stage.BudgetA.FirstOrDefault(candidate => candidate.SiteId == site.Id);
                var budgetB = stage.BudgetB.FirstOrDefault(candidate => candidate.SiteId == site.Id);
                var stageSample = stage.Samples.Single(candidate => candidate.SiteId == site.Id);

                return new SedanPackageProofReceipt.ProofStageBudgets(
                    stage.Name,
                    stageSample.GameZ,
                    budgetA?.RestoredMeters ?? 0d,
                    budgetA?.ResidualMeters ?? 0d,
                    budgetA?.Passed ?? false,
                    budgetB?.ResidualGameUnits ?? 0d,
                    budgetB?.Passed ?? false);
            }).ToArray();

            return new SedanPackageProofReceipt.ProofSite(
                site.Id,
                site.TruthMeters ?? 0d,
                site.UtmX ?? 0d,
                site.UtmY ?? 0d,
                site.GameX,
                site.GameY,
                payload?.PayloadGameZ ?? 0d,
                payload?.PayloadBudgetA?.ResidualMeters ?? 0d,
                ToProofSample(importSample),
                budgets,
                site.Sector,
                payload?.CrossDeltaX ?? 0d,
                payload?.CrossDeltaY ?? 0d);
        }).ToArray();

        return new SedanPackageProofReceipt
        {
            Scope = result.Scope,
            TimestampLocal = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Commit = null,
            ProofRoot = string.Empty,
            OperatorRootFileCount = 0,
            OperatorRootUnchanged = null,
            Pins = Array.Empty<SedanPackageProofPinCheck>(),
            FrozenSelectionDigest = SedanPackageProofPins.FrozenSelectionDigest,
            DigestMethod = SedanPackageProofPins.DigestMethod,
            Primaries = result.Sites.Select(site => site.Id).ToArray(),
            Alternates = Array.Empty<string>(),
            Transform = new SedanPackageProofReceipt.ProofTransform(
                result.Transform.MetersPerGameUnit,
                result.Transform.VerticalOriginMeters,
                result.Transform.VerticalExaggeration,
                result.Transform.OriginEastingMeters,
                result.Transform.OriginNorthingMeters,
                result.Transform.GridWidth,
                result.Transform.GridHeight,
                result.Transform.BorderWidth,
                SedanPackageProofGrid.NodeSpacingGameUnits,
                SedanPackageProofGrid.HeightQuantumGameUnits,
                0d,
                result.Transform.ImageryPixelsPerSample),
            Sites = sites,
            ImportReportChecks = result.ImportReportChecks,
            Imagery = result.Stages
                .SelectMany(stage => stage.PackageImagery.Select(sample => new SedanPackageProofReceipt.ProofImagery(
                    stage.Name,
                    sample.Name,
                    sample.GlobalColumn,
                    sample.GlobalRowFromSouth,
                    sample.ChunkX,
                    sample.ChunkY,
                    sample.R,
                    sample.G,
                    sample.B,
                    sample.ExpectedR,
                    sample.ExpectedG,
                    sample.ExpectedB,
                    sample.DeltaR,
                    sample.DeltaG,
                    sample.DeltaB,
                    sample.Passed)))
                .ToArray(),
            Edit = new SedanPackageProofReceipt.ProofEdit(
                result.EditFacts.Brush,
                result.EditFacts.ObjectFacts,
                result.EditFacts.FootprintCellCount,
                result.EditFacts.ChangedCellCount,
                result.EditFacts.MaxDeltaUnits,
                result.EditFacts.ProtectedCellCount,
                result.EditFacts.OutsideFootprintCount,
                result.EditFacts.InsideProtectedCount),
            Stages = result.Stages.Select(stage => stage.Name).ToArray(),
            MemberChanges = new[]
            {
                new SedanPackageProofReceipt.ProofMemberChanges(
                    FirstSaveStage,
                    ResaveLabel,
                    result.ResaveChanges.Added.Count,
                    result.ResaveChanges.Removed.Count,
                    result.ResaveChanges.Changed.Count,
                    result.ResaveChanges.ChangedGeneratedOnly.Count,
                    result.ResaveChanges.ChangedRetained.Count,
                    result.ResaveChanges.ChangedHeights.Count,
                    result.ResaveChanges.ChangedOther.Count,
                    result.ResaveChanges.ChangedGeneratedOnly,
                    result.ResaveChanges.ChangedRetained,
                    result.ResaveChanges.ChangedHeights,
                    result.ResaveChanges.ChangedOther),
            },
            Fingerprints = result.Stages
                .Select(stage => new SedanPackageProofReceipt.ProofFingerprint(stage.Name, stage.Fingerprint))
                .ToArray(),
            ObjectCounts = result.Stages
                .Select(stage => new SedanPackageProofReceipt.ProofObjectCount(
                    stage.Name,
                    stage.Objects.Count,
                    stage.Objects
                        .GroupBy(placed => placed.TypeName, StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal)))
                .ToArray(),
            NotEvaluated = result.NotEvaluated,
            Limitations = result.Limitations,
            FailedChecks = result.FailedChecks,
            AllPassed = result.AllPassed,
            TeamEntryProof = new SedanPackageProofReceipt.ProofTeamEntryProof(
                result.TeamEntry.Forms
                    .Select(form => new SedanPackageProofReceipt.ProofForm(form.Form, form.ByteLength, form.Sha256, form.PlayerCount, form.TeamCount, form.TeamLines))
                    .ToArray(),
                ToProofTransition(result.TeamEntry.FirstTransition),
                ToProofTransition(result.TeamEntry.SecondTransition),
                result.TeamEntry.ThirdResaveByteIdentical),
            Determinism = new SedanPackageProofReceipt.ProofDeterminism(
                result.Determinism.RepeatIdentical,
                result.Determinism.RepeatFirstSaveEqual,
                result.Determinism.RepeatResaveEqual,
                result.Determinism.RepeatSecondResaveEqual,
                result.Determinism.RepeatThirdResaveEqual),
            Resave = new SedanPackageProofReceipt.ProofResave(
                result.Resave.Added,
                result.Resave.Removed,
                result.Resave.Changed,
                result.Resave.SecondChanged,
                result.Resave.ThirdChanged,
                ResaveDecision),
        };
    }

    private static SedanPackageProofReceipt.ProofTransition ToProofTransition(SedanPackageProofTransitionProof transition)
    {
        var sides = transition.Sides;

        var removed = sides is null
            ? Array.Empty<SedanPackageProofReceipt.ProofRemovedEntry>()
            : sides.Teams
                .SelectMany(team => team.Removed.Select(entry => new SedanPackageProofReceipt.ProofRemovedEntry(
                    team.TeamIndex,
                    entry.KeyName,
                    entry.Type.ToString(),
                    entry.ValueText,
                    Convert.ToHexString(entry.RawBytes))))
                .ToArray();

        return new SedanPackageProofReceipt.ProofTransition(
            transition.Name,
            transition.PermittedRemovalKeys,
            removed,
            sides is null ? Array.Empty<string>() : sides.Teams.SelectMany(team => team.Added.Select(entry => $"team {team.TeamIndex}: {entry.KeyName}({entry.Type})={entry.ValueText}")).ToArray(),
            sides is null ? Array.Empty<string>() : sides.Teams.SelectMany(team => team.Changed.Select(change => $"team {team.TeamIndex}: {change}")).ToArray(),
            sides?.HeaderAndPlayersIdentical ?? false,
            sides?.TeamCountAndOrderMatch ?? false,
            sides?.ReplayFaithfulEarlier ?? false,
            sides?.ReplayFaithfulLater ?? false,
            sides?.ByteOffsetDifferences ?? Array.Empty<string>(),
            sides?.ModelDifferences ?? Array.Empty<string>(),
            transition.ManifestEquivalentExceptSidesListEntry,
            transition.Passed,
            transition.Failures);
    }

    private static SedanPackageProofSidesForm FormOf(string form, string copiedFile, byte[] member, SidesList? namesModel, List<string> failed)
    {
        var length = new FileInfo(copiedFile).Length;
        var hash = SedanProofHashing.Sha256FileHex(copiedFile);
        var decoded = TryDecode(member, namesModel, form, failed);

        if (decoded is null)
        {
            return new SedanPackageProofSidesForm(form, length, hash, 0, 0, new[] { "undecoded" });
        }

        var lines = SedanPackageProofSidesList.Describe(decoded)
            .Split('\n')
            .Where(line => !line.StartsWith("bytes=", StringComparison.Ordinal))
            .ToArray();

        return new SedanPackageProofSidesForm(form, length, hash, BitConverter.ToInt32(decoded.PlayersRegion, 0), decoded.Teams.Count, lines);
    }

    /// <summary>
    /// Proves one transition: the team entries (removed, added, changed) and the models through
    /// <see cref="SedanPackageProofSidesList.Compare"/>, the package members, and the manifest. Every violation is a failed check.
    /// </summary>
    private static SedanPackageProofTransitionProof ProveTransition(
        string name,
        byte[] earlierBytes,
        byte[] laterBytes,
        SidesList? earlierModel,
        SidesList? laterModel,
        IReadOnlyCollection<string> permittedRemovalKeys,
        string earlierManifest,
        string laterManifest,
        IReadOnlyDictionary<string, string> earlierInventory,
        IReadOnlyDictionary<string, string> laterInventory,
        List<string> failed)
    {
        var permitted = permittedRemovalKeys.ToHashSet(StringComparer.Ordinal);
        var failures = new List<string>();
        var packageChanges = SedanPackageProofPackage.Classify(earlierInventory, laterInventory);

        if (packageChanges.Added.Count > 0)
        {
            failures.Add($"{name}: added members [{string.Join(", ", packageChanges.Added)}]");
        }

        if (packageChanges.Removed.Count > 0)
        {
            failures.Add($"{name}: removed members [{string.Join(", ", packageChanges.Removed)}]");
        }

        foreach (var changed in packageChanges.Changed.Where(key => key != SedanPackageProofPackage.ManifestMember && key != SidesListMember))
        {
            failures.Add($"{name}: {changed} changed, outside manifest.json and retained/SidesList.bin");
        }

        var manifestEquivalent = ManifestEquivalentExceptSidesListEntry(earlierManifest, laterManifest);

        if (!manifestEquivalent)
        {
            failures.Add($"{name}: manifest.json differs beyond the retained/SidesList.bin entry's byteLength and sha256");
        }

        TeamEntryTransition? sides = null;

        if (earlierModel is null || laterModel is null)
        {
            failures.Add($"{name}: a SidesList model could not be read, so the team entries are not evaluated");
        }
        else
        {
            var earlierForm = TryDecode(earlierBytes, earlierModel, $"{name}, earlier", failures);
            var laterForm = TryDecode(laterBytes, laterModel, $"{name}, later", failures);

            if (earlierForm is not null && laterForm is not null)
            {
                sides = SedanPackageProofSidesList.Compare(earlierForm, laterForm, earlierModel, laterModel, permitted);
                failures.AddRange(sides.Failures.Select(failure => $"{name}: {failure}"));
            }
        }

        failed.AddRange(failures);

        return new SedanPackageProofTransitionProof(
            name,
            permittedRemovalKeys.OrderBy(key => key, StringComparer.Ordinal).ToArray(),
            sides,
            manifestEquivalent,
            failures.Count == 0 && sides is not null && sides.Passed,
            failures);
    }

    private static SidesListRawForm? TryDecode(byte[] member, SidesList? namesModel, string label, List<string> failures)
    {
        if (namesModel is null)
        {
            failures.Add($"{label}: no model is available to name the stored entries");
            return null;
        }

        try
        {
            return SedanPackageProofSidesList.Decode(member, namesModel);
        }
        catch (InvalidDataException exception)
        {
            failures.Add($"{label}: the stored member could not be decoded: {exception.Message}");
            return null;
        }
    }

    private static SedanPackageProofStage BuildStage(
        string name,
        ushort[,] grid,
        ushort[,] editedGrid,
        int border,
        SedanPackageProofInputs inputs,
        SedanPackageProofEdit edit,
        GeospatialMapTransform transform,
        IReadOnlyDictionary<string, double> payloadZById,
        IReadOnlyList<ImagerySample> imagery,
        IReadOnlyList<ImagerySample> packageImagery,
        GeneratedFieldsFingerprint fingerprint,
        IReadOnlyList<ObjectFact> objects)
    {
        var samples = new List<SedanPackageProofGridSample>(inputs.Sites.Count);
        var budgetA = new List<SedanPackageProofBudgetA>(inputs.Sites.Count);
        var budgetB = new List<SedanPackageProofBudgetB>(inputs.Sites.Count);

        foreach (var site in inputs.Sites)
        {
            var sample = SedanPackageProofGrid.SampleBilinear(grid, border, site.Id, site.GameX, site.GameY);
            samples.Add(sample);

            if (site.TruthMeters is { } truth)
            {
                budgetA.Add(AtLimit(
                    SedanPackageProofGrid.BudgetA(site.Id, truth, sample.GameZ, transform.VerticalOriginMeters, transform.MetersPerGameUnit, transform.VerticalExaggeration),
                    inputs.SiteBudgetALimitMeters));
            }

            if (payloadZById.TryGetValue(site.Id, out var payloadZ))
            {
                budgetB.Add(SedanPackageProofGrid.BudgetB(site.Id, payloadZ, sample.GameZ));
            }
        }

        var centre = SedanPackageProofGrid.CellOf(edit.BrushGameX, edit.BrushGameY, border);
        var centreI = Math.Clamp(centre.I, 0, grid.GetLength(0) - 1);
        var centreJ = Math.Clamp(centre.J, 0, grid.GetLength(1) - 1);

        return new SedanPackageProofStage(
            name,
            samples,
            budgetA,
            budgetB,
            imagery,
            packageImagery,
            fingerprint,
            objects,
            GridsEqual(grid, editedGrid),
            EditObjectPresent(objects, edit),
            grid[centreI, centreJ]);
    }

    private static List<SedanPackageProofResolvedImagery> ResolveImagery(
        SedanPackageProofInputs inputs,
        GeneratedMapPayloadReader reader,
        GeospatialMapTransform transform,
        GeoDiagnosticBag diagnostics,
        List<string> failed)
    {
        var resolved = new List<SedanPackageProofResolvedImagery>(inputs.ImageryControls.Count);
        var transformer = new WgsTransverseMercatorTransformer();

        foreach (var control in inputs.ImageryControls)
        {
            var gameX = control.GameX;
            var gameY = control.GameY;

            if (control.Longitude is { } longitude && control.Latitude is { } latitude)
            {
                // Mirrors ControlPointValidator.TryResolveGameXy.
                if (!transformer.TryTransform(new Vector2d(longitude, latitude), CoordinateSystemId.Wgs84, transform.ProjectedCoordinateSystem, out var projected, out var transformDiagnostic))
                {
                    failed.Add($"imagery control {control.Name}: the coordinate transform failed: {transformDiagnostic?.Message}");
                    continue;
                }

                gameX = (projected.X - transform.OriginEastingNorthing.X) / transform.MetersPerGameUnit;
                gameY = (projected.Y - transform.OriginEastingNorthing.Y) / transform.MetersPerGameUnit;
            }

            if (!reader.TrySampleImagery(gameX, gameY, out var payload, diagnostics))
            {
                failed.Add($"payload imagery sample failed at control {control.Name}");
                continue;
            }

            resolved.Add(new SedanPackageProofResolvedImagery(control.Name, gameX, gameY, payload, control.R, control.G, control.B, control.ToleranceBytes));
        }

        return resolved;
    }

    private static IReadOnlyList<ImagerySample> SampleControls(
        IReadOnlyList<SedanPackageProofResolvedImagery> controls,
        int? pixelsPerSample,
        int chunksX,
        int chunksY,
        SedanPackageProofImageryChunkLookup lookup,
        string label,
        List<string> failed)
    {
        var samples = new List<ImagerySample>(controls.Count);

        if (controls.Count == 0)
        {
            return samples;
        }

        if (pixelsPerSample is null || pixelsPerSample.Value <= 0)
        {
            failed.Add($"{label}: the payload declares no imagery layer");
            return samples;
        }

        var pixels = pixelsPerSample.Value;

        foreach (var control in controls)
        {
            if (!ImageryInsideGlobalGrid(control.GameX, control.GameY, pixels, chunksX, chunksY))
            {
                failed.Add($"{label}: imagery control {control.Name} has a surrounding pixel outside the global pixel grid");
                continue;
            }

            try
            {
                var sample = SedanPackageProofPackage.SampleImagery(lookup, control.Name, control.GameX, control.GameY, pixels, control.ExpectedR, control.ExpectedG, control.ExpectedB, control.ToleranceBytes);

                if (!sample.Passed)
                {
                    failed.Add($"{label}: imagery control {control.Name} is outside its tolerance");
                }

                var deltas = new[] { sample.R - control.Payload.R, sample.G - control.Payload.G, sample.B - control.Payload.B };

                if (deltas.Any(delta => Math.Abs(delta) > PackageVersusPayloadToleranceBytes))
                {
                    failed.Add($"{label}: imagery control {control.Name} differs from the payload sample by more than {PackageVersusPayloadToleranceBytes} byte");
                }

                samples.Add(sample);
            }
            catch (InvalidOperationException exception)
            {
                failed.Add($"{label}: imagery control {control.Name} could not be sampled: {exception.Message}");
            }
        }

        return samples;
    }

    /// <summary>True when all four pixels around the position lie inside the global pixel grid, without clamping.</summary>
    private static bool ImageryInsideGlobalGrid(double gameX, double gameY, int pixelsPerSample, int chunksX, int chunksY)
    {
        var pixelSpacing = ChunkLayout.SampleSpacingGameUnits / (double)pixelsPerSample;
        var column = (int)Math.Floor((gameX / pixelSpacing) - 0.5d);
        var row = (int)Math.Floor((gameY / pixelSpacing) - 0.5d);
        var globalWidth = chunksX * ChunkLayout.IntervalsPerChunk * pixelsPerSample;
        var globalHeight = chunksY * ChunkLayout.IntervalsPerChunk * pixelsPerSample;

        return column >= 0 && row >= 0 && column + 1 < globalWidth && row + 1 < globalHeight;
    }

    private static SedanPackageProofImageryChunkLookup BuildImageryLookup(MapInterchange package)
    {
        var layers = new Dictionary<(int Cx, int Cy), ImageryLayer>();

        foreach (var chunk in package.Layout.Chunks)
        {
            if (chunk.Imagery is not null)
            {
                layers[(chunk.Key.Cx, chunk.Key.Cy)] = chunk.Imagery;
            }
        }

        return (chunkX, chunkY) => layers.TryGetValue((chunkX, chunkY), out var layer) ? layer : null;
    }

    private static void RecordBudgetFailures(SedanPackageProofStage stage, List<string> failed)
    {
        foreach (var budget in stage.BudgetA.Where(budget => !budget.Passed))
        {
            failed.Add($"{stage.Name}: Budget A failed at {budget.SiteId} ({budget.ResidualMeters} m residual)");
        }

        foreach (var budget in stage.BudgetB.Where(budget => !budget.Passed))
        {
            failed.Add($"{stage.Name}: Budget B failed at {budget.SiteId} ({budget.ResidualGameUnits} game units residual)");
        }
    }

    private static void RequirePassed(IReadOnlyList<PayloadValidationCheck> checks, string name, List<string> failed)
    {
        var check = checks.FirstOrDefault(candidate => candidate.Name == name);

        if (check is null || check.Status != PayloadValidationStatus.Passed)
        {
            failed.Add($"control-point check {name} is missing or did not pass");
        }
    }

    private static void RequireMemberCount(IReadOnlyDictionary<string, string> inventory, string prefix, int expected, string label, List<string> failed)
    {
        var actual = SedanPackageProofPackage.KeysWithPrefix(inventory, prefix).Count;

        if (actual != expected)
        {
            failed.Add($"the first save holds {actual} {label} members, expected {expected}");
        }
    }

    private static bool ManifestDeclaresControlPoints(string manifestPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));

        return document.RootElement.TryGetProperty("controlPoints", out _);
    }

    /// <summary>Copies the resave-sensitive members into <paramref name="folder"/>; returns the copied SidesList path. Existing files are never overwritten.</summary>
    private static string CopyEvidence(string packageRoot, string folder)
    {
        foreach (var member in new[] { SidesListMember, SedanPackageProofPackage.ManifestMember })
        {
            var target = Path.Combine(folder, member);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(packageRoot, member), target, overwrite: false);
        }

        return Path.Combine(folder, SidesListMember);
    }

    private static void ApplyMound(EditorMap document, SedanPackageProofEdit edit, SedanPackageProofCell brushCentre, int border)
    {
        var brush = new HeightBrushTool { Mode = HeightBrushMode.Mound };
        brush.Brush.RadiusCells = edit.BrushRadiusCells;
        brush.Brush.Strength = edit.BrushStrength;
        brush.Brush.HeightDelta = edit.BrushHeightDelta;

        // The brush tool reads meters; the edit names a lattice cell in game units, so the stroke passes
        // that cell's centre in meters (a scaled game-unit corner would truncate one cell low).
        var world = new Vector3(
            (brushCentre.I - border + 0.5f) * HeightMap.HorizontalScale,
            (brushCentre.J - border + 0.5f) * HeightMap.HorizontalScale,
            0f);
        brush.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, world), document);
        brush.OnPointerUp(PointerEvent(ViewportPointerEventType.Up, world), document);
    }

    private static void PlaceObject(EditorMap document, SedanPackageProofEdit edit)
    {
        var placer = new PlaceObjectTool { SelectedObjectType = edit.ObjectTypeName };
        placer.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, new Vector3(
            edit.ObjectGameX * (float)UnitConversionPolicy.GeneralsFeetToMeters,
            edit.ObjectGameY * (float)UnitConversionPolicy.GeneralsFeetToMeters,
            0f)), document);
    }

    private static ViewportPointerEvent PointerEvent(ViewportPointerEventType eventType, Vector3 worldPosition) => new()
    {
        Position = new Vector2(worldPosition.X, worldPosition.Y),
        EventType = eventType,
        Button = ViewportMouseButton.Left,
        WorldPosition = worldPosition,
    };

    private static bool EditObjectPresent(IReadOnlyList<ObjectFact> objects, SedanPackageProofEdit edit)
    {
        return SedanPackageProofPackage.ObjectsOfType(objects, edit.ObjectTypeName)
            .Any(fact => Math.Abs(fact.X - edit.ObjectGameX) <= ObjectPositionToleranceGameUnits
                && Math.Abs(fact.Y - edit.ObjectGameY) <= ObjectPositionToleranceGameUnits);
    }

    private static bool GridsEqual(ushort[,] left, ushort[,] right)
    {
        if (left.GetLength(0) != right.GetLength(0) || left.GetLength(1) != right.GetLength(1))
        {
            return false;
        }

        for (var i = 0; i < left.GetLength(0); i++)
        {
            for (var j = 0; j < left.GetLength(1); j++)
            {
                if (left[i, j] != right[i, j])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool InventoriesEqual(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
    {
        return left.Count == right.Count
            && left.All(pair => right.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal));
    }

    private static SedanPackageProofBudgetA AtLimit(SedanPackageProofBudgetA budget, double limitMeters)
    {
        return budget with { Passed = budget.ResidualMeters <= limitMeters };
    }

    private static SedanPackageProofReceipt.ProofSample ToProofSample(SedanPackageProofGridSample sample)
    {
        return new SedanPackageProofReceipt.ProofSample(
            sample.GridX,
            sample.GridY,
            sample.ChunkX,
            sample.ChunkY,
            sample.I0,
            sample.J0,
            sample.I1,
            sample.J1,
            sample.FractionX,
            sample.FractionY,
            sample.GameZ,
            sample.CrossesChunkSeam,
            sample.TouchesMapEdge);
    }

    /// <summary>The manifest compared structurally with the single SidesList entry's byteLength and sha256 removed.</summary>
    private static bool ManifestEquivalentExceptSidesListEntry(string first, string other)
    {
        try
        {
            var stripped = StripSidesEntry(first);
            var rest = StripSidesEntry(other);

            return stripped is not null && rest is not null && JsonNode.DeepEquals(stripped, rest);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static JsonNode? StripSidesEntry(string manifestText)
    {
        var root = JsonNode.Parse(manifestText);

        if (root?["retainedSections"] is not JsonArray entries)
        {
            return null;
        }

        var matches = entries
            .OfType<JsonObject>()
            .Where(entry => entry["path"]?.GetValue<string>() == SidesListMember)
            .ToList();

        if (matches.Count != 1)
        {
            return null;
        }

        matches[0].Remove("byteLength");
        matches[0].Remove("sha256");

        return root;
    }

    private static IReadOnlyList<string> BuildLimitations(GeneratedFieldsFingerprint fingerprint, bool manifestDeclaresControlPoints)
    {
        var limitations = new List<string>(Limitations);

        if (!manifestDeclaresControlPoints)
        {
            limitations.Add("This manifest declares no control points; absolute-vertical checks are not applicable.");
        }

        if (fingerprint.VectorFeatureCount is null)
        {
            limitations.Add("vector features: absent in this manifest");
        }

        if (fingerprint.BuildingCount is null)
        {
            limitations.Add("buildings: absent in this manifest");
        }

        if (fingerprint.WaypointCount is null)
        {
            limitations.Add("mapped waypoints: absent in this manifest");
        }

        return limitations;
    }

    private static string? Text(double? value)
    {
        return value?.ToString("R", CultureInfo.InvariantCulture);
    }

    private static string Describe(IEnumerable<string> messages)
    {
        var text = string.Join("; ", messages);

        return text.Length == 0 ? "no diagnostics" : text;
    }
}
