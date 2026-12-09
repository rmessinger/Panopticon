using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Panopticon.Benchmarks.Simulation;
using Panopticon.Tools.WorldBuilder.GeospatialImport;
using Xunit;

namespace Panopticon.Tests.Benchmarks;

public sealed class B4bConsumerRunJsonTests
{
    private static readonly string[] StageNames =
    [
        B4bConsumerBenchmark.EndToEndStage,
        B4bConsumerBenchmark.ReadSourcesStage,
        B4bConsumerBenchmark.GenerateChunksStage,
        B4bConsumerBenchmark.WritePayloadStage,
        B4bConsumerBenchmark.ConvertStage,
        B4bConsumerBenchmark.OpenPackageStage + B4bConsumerBenchmark.IncludingCleanupSuffix,
    ];

    [Fact]
    public void Serialize_RecordsScenarioSeedPlanOutcomeAndStageOrder()
    {
        using var project = B4bImportTestProject.Create();
        var plan = project.Plan();
        var run = B4bConsumerBenchmark.Run(plan, new B4bWorldBuilderImportRuntime());
        using var document = JsonDocument.Parse(B4bConsumerRunJson.Serialize(run, plan));
        var root = document.RootElement;

        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("b1.b4b-import", root.GetProperty("scenarioId").GetString());
        Assert.Equal(1L, root.GetProperty("seed").GetInt64());

        var planJson = root.GetProperty("plan");
        Assert.Equal("b4b-smoke", planJson.GetProperty("mapName").GetString());
        Assert.Equal(3, planJson.GetProperty("repeats").GetInt32());

        Assert.Equal(3, root.GetProperty("repeatCount").GetInt32());
        Assert.Equal("succeeded", root.GetProperty("outcome").GetString());
        Assert.True(root.GetProperty("successSummaryPublished").GetBoolean());
        Assert.Equal(3, root.GetProperty("repeats").GetArrayLength());

        var stages = root.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(StageNames, stages.Select(s => s.GetProperty("stage").GetString()));
        Assert.All(stages, s => Assert.Equal(3, s.GetProperty("samples").GetInt32()));
    }

    [Fact]
    public void Serialize_StageMeansAndSampleVariancesMatchObservations()
    {
        using var project = B4bImportTestProject.Create();
        var plan = project.Plan();
        var run = B4bConsumerBenchmark.Run(plan, new B4bWorldBuilderImportRuntime());
        using var document = JsonDocument.Parse(B4bConsumerRunJson.Serialize(run, plan));
        var stages = document.RootElement.GetProperty("stages").EnumerateArray().ToArray();

        Assert.Equal(StageNames.Length, stages.Length);
        foreach (var stage in stages)
        {
            var name = stage.GetProperty("stage").GetString()!;
            var wall = Values(run, name, o => o.EndToEndWallMs, s => s.WallMs);
            var alloc = Values(run, name, o => o.EndToEndAllocBytesCurrentThread, s => s.AllocBytesCurrentThread);
            var gc0 = Values(run, name, o => o.EndToEndGc0Delta, s => s.Gc0Delta);

            AssertClose(Mean(wall), stage.GetProperty("wallMs").GetProperty("mean").GetDouble());
            AssertClose(SampleVariance(wall), stage.GetProperty("wallMs").GetProperty("sampleVariance").GetDouble());
            AssertClose(Mean(alloc), stage.GetProperty("allocBytesCurrentThread").GetProperty("mean").GetDouble());
            AssertClose(SampleVariance(alloc), stage.GetProperty("allocBytesCurrentThread").GetProperty("sampleVariance").GetDouble());
            AssertClose(Mean(gc0), stage.GetProperty("gc0").GetProperty("mean").GetDouble());
        }
    }

    [Fact]
    public void Serialize_LabelsCounterAndPeakScopesAndLastSpanCleanup()
    {
        using var project = B4bImportTestProject.Create();
        var plan = project.Plan();
        var run = B4bConsumerBenchmark.Run(plan, new B4bWorldBuilderImportRuntime());
        using var document = JsonDocument.Parse(B4bConsumerRunJson.Serialize(run, plan));
        var root = document.RootElement;

        Assert.Contains("current thread", root.GetProperty("allocBytesScope").GetString());
        Assert.Contains("process-wide", root.GetProperty("gcScope").GetString());

        var peak = root.GetProperty("processPeakWorkingSet");
        Assert.Contains("process lifetime", peak.GetProperty("scope").GetString());
        Assert.Equal(run.ProcessPeakWorkingSetBytes, peak.GetProperty("bytes").GetInt64());

        Assert.True(root.GetProperty("lastSpanIncludesCleanup").GetBoolean());
        Assert.Contains("cleanup", root.GetProperty("lastSpanScope").GetString());

        var verification = root.GetProperty("verification").EnumerateObject().ToArray();
        Assert.Equal(3, verification.Length);
        Assert.All(verification, v => Assert.True(v.Value.GetBoolean(), v.Name));
    }

    [Fact]
    public void Serialize_FailedRunWithholdsStagesAndReportsOutcome()
    {
        using var project = B4bImportTestProject.Create();
        var plan = project.FailedPlan();
        var run = B4bConsumerBenchmark.Run(plan, new B4bWorldBuilderImportRuntime());
        using var document = JsonDocument.Parse(B4bConsumerRunJson.Serialize(run, plan));
        var root = document.RootElement;

        Assert.Equal("failed", root.GetProperty("outcome").GetString());
        Assert.False(root.GetProperty("successSummaryPublished").GetBoolean());
        Assert.Empty(root.GetProperty("stages").EnumerateArray());
        Assert.False(root.GetProperty("lastSpanIncludesCleanup").GetBoolean());
        Assert.False(root.GetProperty("repeats")[0].GetProperty("succeeded").GetBoolean());

        var verification = root.GetProperty("verification");
        Assert.False(verification.GetProperty("allRepeatsSucceeded").GetBoolean());
        Assert.True(verification.GetProperty("allTempDirectoriesRemoved").GetBoolean());
    }

    [Fact]
    public void Serialize_CancelledAndMixedRunsWithholdStages()
    {
        using var project = B4bImportTestProject.Create();
        var plan = project.Plan();

        var cancelled = B4bConsumerBenchmark.Run(plan, new CancellingB4bImportRuntime(GeospatialImportProgressStage.Convert));
        using (var document = JsonDocument.Parse(B4bConsumerRunJson.Serialize(cancelled, plan)))
        {
            Assert.Equal("cancelled", document.RootElement.GetProperty("outcome").GetString());
            Assert.Empty(document.RootElement.GetProperty("stages").EnumerateArray());
        }

        var mixed = B4bConsumerBenchmark.Run(plan, new CancellingB4bImportRuntime(GeospatialImportProgressStage.Convert, onlyCallIndex: 1));
        using (var document = JsonDocument.Parse(B4bConsumerRunJson.Serialize(mixed, plan)))
        {
            var root = document.RootElement;
            Assert.Equal("mixed", root.GetProperty("outcome").GetString());
            Assert.Empty(root.GetProperty("stages").EnumerateArray());
            Assert.False(root.GetProperty("successSummaryPublished").GetBoolean());
        }
    }

    [Fact]
    public void WriteTo_WritesSameTextAsSerialize()
    {
        using var project = B4bImportTestProject.Create();
        var plan = project.Plan();
        var run = B4bConsumerBenchmark.Run(plan, new B4bWorldBuilderImportRuntime());
        var path = Path.Combine(Path.GetTempPath(), $"b4b-stage-summary-{Guid.NewGuid():N}.json");

        try
        {
            B4bConsumerRunJson.WriteTo(run, plan, path);

            Assert.Equal(B4bConsumerRunJson.Serialize(run, plan), File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Serialize_RejectsNullRunPlanAndBlankPath()
    {
        using var project = B4bImportTestProject.Create();
        var plan = project.Plan();
        var run = B4bConsumerBenchmark.Run(plan, new B4bWorldBuilderImportRuntime());

        Assert.Throws<ArgumentNullException>(() => B4bConsumerRunJson.Serialize(null!, plan));
        Assert.Throws<ArgumentNullException>(() => B4bConsumerRunJson.Serialize(run, null!));
        Assert.Throws<ArgumentException>(() => B4bConsumerRunJson.WriteTo(run, plan, " "));
    }

    // Values for one named stage: the end-to-end bracket, or the span with that name in each repeat.
    private static double[] Values(
        B4bConsumerRun run,
        string stage,
        Func<B4bRepeatObservation, double> endToEnd,
        Func<B4bStageSpan, double> span)
    {
        return run.Observations
            .Select(o => stage == B4bConsumerBenchmark.EndToEndStage
                ? endToEnd(o)
                : span(o.StageSpans.Single(x => x.Name == stage)))
            .ToArray();
    }

    private static double Mean(double[] values)
    {
        return values.Sum() / values.Length;
    }

    private static double SampleVariance(double[] values)
    {
        var mean = Mean(values);
        return values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1);
    }

    private static void AssertClose(double expected, double actual)
    {
        Assert.True(
            Math.Abs(expected - actual) <= 1e-9 * Math.Max(1.0, Math.Abs(expected)),
            $"expected {expected}, actual {actual}");
    }
}
