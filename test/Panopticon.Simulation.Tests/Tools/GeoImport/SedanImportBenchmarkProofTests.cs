using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Panopticon.Benchmarks.Simulation;
using Panopticon.Content;
using Panopticon.Data;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Preview;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Benchmarks;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Import benchmark proof of the pinned Sedan area. The synthetic facts run the B4b consumer adapter on the Card24
/// fixture with no operator data; the pinned-root fact runs host-local on the operator root and skips when it is not
/// mounted. Every run writes its receipt before it asserts on the result.
/// </summary>
public sealed class SedanImportBenchmarkProofTests(ITestOutputHelper output)
{
    private const string SyntheticScope = "Sedan import benchmark: synthetic Card24 dry run (no operator data)";
    private const string OperatorScope = "Sedan import benchmark: pinned Sedan area (host-local operator root)";
    private const string ReceiptDirVariable = "PANOPTICON_SEDAN_IMPORT_BENCHMARK_ARTIFACT_DIR";
    private const string CommitVariable = "PANOPTICON_GEO_PROOF_COMMIT";
    private const string RepeatsVariable = "PANOPTICON_SEDAN_IMPORT_BENCHMARK_REPEATS";
    private const string StageBoundVariable = "PANOPTICON_SEDAN_IMPORT_BENCHMARK_STAGE_BOUND_MINUTES";
    private const string RunBoundVariable = "PANOPTICON_SEDAN_IMPORT_BENCHMARK_RUN_BOUND_MINUTES";
    private const string SyntheticReceiptFileName = "sedan-import-benchmark-synthetic-receipt.json";
    private const string SyntheticMapName = "sedanimportbenchsynth";
    private const string OperatorMapName = "sedanimportbenchmark";
    private const string SucceededOutcome = "succeeded";
    private const string ScenarioId = "b1.b4b-import";
    private const int DefaultRepeats = 3;
    private const int MinimumRepeats = 2;

    private static readonly string[] NotEvaluatedItems =
    [
        "Editor latency: not measured.",
        "Streaming time as a separate figure: not measured; the adapter reports importer stages only.",
        "Per-repeat memory peak: not measured; only the process-lifetime high-water mark is read.",
        "Standalone payload import and the GeoImport CLI path: not measured.",
        "Save, editor, and play: outside this proof; see WP1054 and WP1061.",
        "A performance threshold: none is defined.",
    ];

    private static readonly string[] LimitationItems =
    [
        "File-cache state is not controlled: the first repeat reads with whatever cache the host has and later repeats follow immediately, so raw per-repeat values are reported and no cold or warm claim is made for the mean.",
        "One machine, one run: the numbers are machine-specific and are not a baseline.",
        "Allocation counts the current thread only; GC counts are process-wide; the peak working set is a process-lifetime high-water mark, not import-attributed.",
        "The stage span closed by the terminal notification includes temporary-directory cleanup, which the importer does not time separately.",
    ];

    [Fact]
    public void SedanImportBenchmark_SyntheticCard24_ThreeRepeatsSucceedUnderBounds()
    {
        using var project = B4bImportTestProject.Create();
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "sedan-import-benchmark-synthetic", Guid.NewGuid().ToString("N"));
        var inputs = SyntheticInputs(project, scratch, repeats: 3, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15));

        try
        {
            var (receipt, result) = RunAndRecord(inputs, proofRoot: null, before: null, pins: Array.Empty<SedanPackageProofPinCheck>(), SyntheticReceiptFileName, ReceiptCopyDirectory());

            Assert.True(receipt.AllPassed, "Failed checks: " + string.Join("; ", receipt.FailedChecks));
            Assert.Equal(SucceededOutcome, result.Outcome);
            Assert.Equal(3, result.Observations.Count);
            Assert.All(result.Observations, observation => Assert.True(observation.Succeeded));
            Assert.All(result.Observations, observation => Assert.True(observation.TempDirectoriesRemoved));
            Assert.Equal(6, result.StageSummaries.Count);

            var height = result.Observations[0].DocumentHeightNodeCount;
            Assert.True(height > 0, "The imported document has no height nodes.");
            Assert.All(result.Observations, observation => Assert.Equal(height, observation.DocumentHeightNodeCount));

            Assert.True(File.Exists(result.StageSummaryPath), "stage-summary.json was not written.");
            Assert.True(File.Exists(result.RunRecordPath), "b1-run-record.json was not written.");

            using var stageSummary = JsonDocument.Parse(File.ReadAllText(result.StageSummaryPath));
            Assert.Equal(SucceededOutcome, stageSummary.RootElement.GetProperty("outcome").GetString());
            Assert.Equal(1, stageSummary.RootElement.GetProperty("schemaVersion").GetInt32());

            using var runRecord = JsonDocument.Parse(File.ReadAllText(result.RunRecordPath));
            Assert.Equal(ScenarioId, runRecord.RootElement.GetProperty("scenarioId").GetString());
        }
        finally
        {
            CleanScratch(scratch);
        }
    }

    [Fact]
    public void SedanImportBenchmark_SyntheticCard24_StageBoundCancelsAndIsRecorded()
    {
        using var project = B4bImportTestProject.Create();
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "sedan-import-benchmark-synthetic", Guid.NewGuid().ToString("N"));
        var inputs = SyntheticInputs(project, scratch, repeats: 2, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(5));

        try
        {
            var (receipt, result) = RunAndRecord(inputs, proofRoot: null, before: null, pins: Array.Empty<SedanPackageProofPinCheck>(), SyntheticReceiptFileName, ReceiptCopyDirectory());

            Assert.NotEqual(SucceededOutcome, result.Outcome);
            Assert.False(result.SuccessSummaryPublished);
            Assert.Contains(result.Observations, observation => observation.Cancelled);
            Assert.Equal(SedanImportBenchmarkBoundTrigger.Stage, result.BoundFacts.Trigger);
            Assert.NotNull(result.BoundFacts.TriggeredStage);
            Assert.False(receipt.AllPassed);
            Assert.Contains(receipt.FailedChecks, check => check.Contains("cancelled", StringComparison.Ordinal));
        }
        finally
        {
            CleanScratch(scratch);
        }
    }

    [SedanImportBenchmarkOperatorFact]
    [Trait("Category", "Interactive")]
    public void SedanImportBenchmarkProof_PinnedSedanRoot_ThreeRepeats()
    {
        var root = Environment.GetEnvironmentVariable(SedanProofRootFactAttribute.ProofRootVariable)!;
        var before = InventoryOperatorRoot(root);
        using var loadout = SedanProofArtifacts.Load(root, SedanPackageProofPins.ExpectedFreeze);
        var pins = SedanPackageProofPins.Verify(root);
        Assert.True(SedanPackageProofPins.AllMatched(pins), "A pinned operator source does not match: " + string.Join("; ", pins.Where(pin => pin.Status != SedanPackageProofPinStatus.Matched)));

        var catalog = new NamedTerrainTextureCatalog(TerrainTextureCatalog.LoadNames(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals)));
        var textureMap = PreviewTextureMap.FromJson(File.ReadAllText(loadout.PreviewTexturesPath, Encoding.UTF8), catalog, new GeoDiagnosticBag());
        Assert.NotNull(textureMap);

        var artifacts = Environment.GetEnvironmentVariable(ReceiptDirVariable);
        if (string.IsNullOrWhiteSpace(artifacts))
        {
            artifacts = Path.Combine(Path.GetTempPath(), "opencode", "sedan-import-benchmark", Guid.NewGuid().ToString("N"));
        }

        output.WriteLine($"artifacts directory (never deleted): {artifacts}");

        var inputs = new SedanImportBenchmarkInputs
        {
            Scope = OperatorScope,
            ManifestPath = loadout.PreparedManifestPath,
            TextureMap = textureMap!,
            MapName = OperatorMapName,
            ArtifactsDirectory = artifacts,
            Repeats = ReadRepeats(),
            StageBound = TimeSpan.FromMinutes(ReadMinutes(StageBoundVariable, 30)),
            RunBound = TimeSpan.FromMinutes(ReadMinutes(RunBoundVariable, 90)),
        };

        var (receipt, result) = RunAndRecord(inputs, root, before, pins, SedanImportBenchmarkReceipt.FileName, receiptCopyDirectory: null);

        Assert.True(receipt.AllPassed, "Failed checks: " + string.Join("; ", receipt.FailedChecks));
        Assert.Equal(SucceededOutcome, result.Outcome);
        Assert.All(result.Observations, observation => Assert.True(observation.Succeeded));
        Assert.True(result.SuccessSummaryPublished, "The stage summaries were withheld.");
        Assert.True(receipt.OperatorRootUnchanged, "The operator root changed during the run.");
    }

    private static SedanImportBenchmarkInputs SyntheticInputs(B4bImportTestProject project, string scratch, int repeats, TimeSpan stageBound, TimeSpan runBound)
    {
        return new SedanImportBenchmarkInputs
        {
            Scope = SyntheticScope,
            ManifestPath = project.ManifestPath,
            TextureMap = project.TextureMap,
            MapName = SyntheticMapName,
            ArtifactsDirectory = scratch,
            Repeats = repeats,
            StageBound = stageBound,
            RunBound = runBound,
        };
    }

    private static string? ReceiptCopyDirectory()
    {
        var directory = Environment.GetEnvironmentVariable(ReceiptDirVariable);
        return string.IsNullOrWhiteSpace(directory) ? null : directory;
    }

    private static void CleanScratch(string scratch)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ReceiptDirVariable)) && Directory.Exists(scratch))
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    /// <summary>
    /// Runs the adapter flow, builds the receipt, and writes it before any assertion. The receipt goes to the
    /// artifacts directory under <paramref name="receiptFileName"/>, and to <paramref name="receiptCopyDirectory"/>
    /// when given. The operator root inventory is compared after the run when <paramref name="proofRoot"/> is set.
    /// </summary>
    private (SedanImportBenchmarkReceipt Receipt, SedanImportBenchmarkProofResult Result) RunAndRecord(
        SedanImportBenchmarkInputs inputs,
        string? proofRoot,
        IReadOnlyDictionary<string, string>? before,
        IReadOnlyList<SedanPackageProofPinCheck> pins,
        string receiptFileName,
        string? receiptCopyDirectory)
    {
        var result = SedanImportBenchmarkProof.Run(inputs);
        var operatorRootUnchanged = proofRoot is not null && before is not null
            ? (bool?)SameInventory(before, InventoryOperatorRoot(proofRoot))
            : null;

        var receipt = new SedanImportBenchmarkReceipt
        {
            Scope = inputs.Scope,
            TimestampLocal = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Commit = Environment.GetEnvironmentVariable(CommitVariable),
            Availability = proofRoot is null
                ? new SedanImportBenchmarkReceipt.ProofAvailability(null, null, ["synthetic run: no operator root"])
                : new SedanImportBenchmarkReceipt.ProofAvailability(true, true, []),
            Pins = pins,
            FrozenSelectionDigest = SedanPackageProofPins.FrozenSelectionDigest,
            ProofRoot = proofRoot,
            OperatorRootFileCount = before?.Count,
            OperatorRootUnchanged = operatorRootUnchanged,
            Plan = new SedanImportBenchmarkReceipt.ProofPlan(SedanProofHashing.Sha256FileHex(inputs.ManifestPath), inputs.MapName, inputs.Repeats, "none"),
            Bounds = new SedanImportBenchmarkReceipt.ProofBounds(
                inputs.StageBound.TotalSeconds,
                inputs.RunBound.TotalSeconds,
                result.BoundFacts.Trigger.ToString().ToLowerInvariant(),
                result.BoundFacts.TriggeredStage,
                result.BoundFacts.TriggeredAfterSeconds),
            Outcome = new SedanImportBenchmarkReceipt.ProofOutcome(result.Outcome, result.SuccessSummaryPublished, result.TotalElapsedMs),
            Repeats = result.Observations.Select(MapRepeat).ToArray(),
            Summaries = result.StageSummaries.Select(MapSummary).ToArray(),
            ProcessPeakWorkingSet = new SedanImportBenchmarkReceipt.ProofProcessPeak(result.ProcessPeakWorkingSetBytes, B4bConsumerRunJson.ProcessPeakWorkingSetScope),
            Scopes = new SedanImportBenchmarkReceipt.ProofScopes(
                B4bConsumerRunJson.AllocBytesScope,
                B4bConsumerRunJson.GcScope,
                B4bConsumerRunJson.ProcessPeakWorkingSetScope,
                LastSpanIncludesCleanup(result.Observations)),
            Environment = new SedanImportBenchmarkReceipt.ProofEnvironment(
                result.Environment.Os,
                result.Environment.Runtime,
                result.Environment.GcMode,
                result.Environment.Arch,
                result.Environment.Cpu,
                result.Environment.LogicalProcessors,
                result.Environment.TotalPhysicalBytes),
            StorageNotes = result.StorageNotes.Select(note => new SedanImportBenchmarkReceipt.ProofStorageNote(note.For, note.Device, note.FileSystem)).ToArray(),
            NotEvaluated = NotEvaluatedItems,
            Limitations = LimitationItems,
            FailedChecks = result.FailedChecks,
            AllPassed = result.AllPassed,
        };

        var receiptPath = SedanImportBenchmarkReceipt.WriteTo(receipt, inputs.ArtifactsDirectory, receiptFileName);
        output.WriteLine($"receipt: {receiptPath}");

        if (!string.IsNullOrWhiteSpace(receiptCopyDirectory))
        {
            var copyPath = SedanImportBenchmarkReceipt.WriteTo(receipt, receiptCopyDirectory, receiptFileName);
            output.WriteLine($"receipt copy: {copyPath}");
        }

        output.WriteLine($"stage summary: {result.StageSummaryPath}");
        output.WriteLine($"run record: {result.RunRecordPath}");
        output.WriteLine($"outcome: {result.Outcome}; bound trigger: {result.BoundFacts.Trigger}");

        foreach (var check in result.FailedChecks)
        {
            output.WriteLine($"failed check: {check}");
        }

        return (receipt, result);
    }

    private static SedanImportBenchmarkReceipt.ProofRepeat MapRepeat(B4bRepeatObservation observation)
    {
        return new SedanImportBenchmarkReceipt.ProofRepeat(
            observation.Repeat,
            observation.Succeeded,
            observation.ImportSucceeded,
            observation.Cancelled,
            observation.CancelledAt,
            observation.TempDirectoriesRemoved,
            observation.TerminalKind,
            observation.EndToEndWallMs,
            observation.EndToEndAllocBytesCurrentThread,
            observation.EndToEndGc0Delta,
            observation.EndToEndGc1Delta,
            observation.EndToEndGc2Delta,
            observation.DocumentHeightNodeCount,
            observation.DocumentObjectCount,
            observation.StageSpans.Select(span => new SedanImportBenchmarkReceipt.ProofStageSpan(
                span.Name,
                span.WallMs,
                span.AllocBytesCurrentThread,
                span.Gc0Delta,
                span.Gc1Delta,
                span.Gc2Delta,
                span.IncludesCleanup)).ToArray());
    }

    private static SedanImportBenchmarkReceipt.ProofSummary MapSummary(B4aStageSummary summary)
    {
        return new SedanImportBenchmarkReceipt.ProofSummary(
            summary.Stage,
            summary.Repeats,
            new SedanImportBenchmarkReceipt.ProofStat(summary.WallMsMean, summary.WallMsVariance),
            new SedanImportBenchmarkReceipt.ProofStat(summary.AllocBytesMean, summary.AllocBytesVariance),
            new SedanImportBenchmarkReceipt.ProofStat(summary.Gc0Mean, summary.Gc0Variance),
            new SedanImportBenchmarkReceipt.ProofStat(summary.Gc1Mean, summary.Gc1Variance),
            new SedanImportBenchmarkReceipt.ProofStat(summary.Gc2Mean, summary.Gc2Variance));
    }

    /// <summary>Whether every succeeded repeat ends with a span that includes cleanup; false when none succeeded.</summary>
    private static bool LastSpanIncludesCleanup(IReadOnlyList<B4bRepeatObservation> observations)
    {
        var succeeded = observations.Where(o => o.Succeeded).ToList();
        return succeeded.Count > 0 && succeeded.All(o => o.StageSpans.Count > 0 && o.StageSpans[^1].IncludesCleanup);
    }

    private static int ReadRepeats()
    {
        var raw = Environment.GetEnvironmentVariable(RepeatsVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultRepeats;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var repeats))
        {
            throw new InvalidOperationException($"{RepeatsVariable} must be an integer.");
        }

        return Math.Max(MinimumRepeats, repeats);
    }

    private static double ReadMinutes(string variable, double fallback)
    {
        var raw = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) || minutes <= 0)
        {
            throw new InvalidOperationException($"{variable} must be a positive number of minutes.");
        }

        return minutes;
    }

    private static IReadOnlyDictionary<string, string> InventoryOperatorRoot(string root)
    {
        var inventory = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var hashed = !relative.Contains('/') || relative.StartsWith("prepared/", StringComparison.Ordinal) || relative.StartsWith("freeze/", StringComparison.Ordinal);
            if (hashed)
            {
                inventory[relative] = SedanProofHashing.Sha256FileHex(file);
                continue;
            }

            var info = new FileInfo(file);
            inventory[relative] = info.Length.ToString(CultureInfo.InvariantCulture) + "|" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        return inventory;
    }

    private static bool SameInventory(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        return before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal));
    }

    private sealed class NamedTerrainTextureCatalog(IReadOnlyCollection<string> names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames { get; } = names;
    }
}
