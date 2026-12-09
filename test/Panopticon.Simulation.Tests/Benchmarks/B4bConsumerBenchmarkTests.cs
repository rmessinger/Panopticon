using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Panopticon.Benchmarks.Simulation;
using Panopticon.Tools.WorldBuilder.GeospatialImport;
using Xunit;

namespace Panopticon.Tests.Benchmarks;

/// <summary>
/// B4b consumer measurements over the synthetic card 24 proof project. Every run imports through the
/// real <see cref="WorldBuilderGeospatialImporter"/>; no installation is required.
/// </summary>
public sealed class B4bConsumerBenchmarkTests
{
    private static readonly string[] SpanNames =
    [
        B4bConsumerBenchmark.ReadSourcesStage,
        B4bConsumerBenchmark.GenerateChunksStage,
        B4bConsumerBenchmark.WritePayloadStage,
        B4bConsumerBenchmark.ConvertStage,
        B4bConsumerBenchmark.OpenPackageStage + B4bConsumerBenchmark.IncludingCleanupSuffix,
    ];

    private static readonly string[] SummaryNames =
    [
        B4bConsumerBenchmark.EndToEndStage,
        B4bConsumerBenchmark.ReadSourcesStage,
        B4bConsumerBenchmark.GenerateChunksStage,
        B4bConsumerBenchmark.WritePayloadStage,
        B4bConsumerBenchmark.ConvertStage,
        B4bConsumerBenchmark.OpenPackageStage + B4bConsumerBenchmark.IncludingCleanupSuffix,
    ];

    private static readonly string[] StartedStages =
    [
        B4bConsumerBenchmark.EndToEndStage,
        B4bConsumerBenchmark.ReadSourcesStage,
        B4bConsumerBenchmark.GenerateChunksStage,
        B4bConsumerBenchmark.WritePayloadStage,
        B4bConsumerBenchmark.ConvertStage,
        B4bConsumerBenchmark.OpenPackageStage,
    ];

    [Fact]
    public void SmokeRun_EmitsEveryStageAsB1SpanWithThreeRepeats()
    {
        using var project = B4bImportTestProject.Create();
        var run = B4bConsumerBenchmark.Run(project.Plan(), new B4bWorldBuilderImportRuntime());
        var record = run.Record;

        Assert.Equal("b1.b4b-import", record.ScenarioId);
        Assert.Equal(3, record.TickSamples.Count);
        Assert.Equal(18, record.SystemSamples.Count);

        for (var repeat = 0; repeat < 3; repeat++)
        {
            var observation = run.Observations[repeat];
            var block = record.SystemSamples.Skip(repeat * 6).Take(6).ToArray();

            Assert.Equal(B4bConsumerBenchmark.EndToEndStage, block[0].System);
            Assert.Equal((uint)repeat, block[0].Frame);
            Assert.Equal(observation.EndToEndWallMs, record.TickSamples[repeat].WallMs);

            for (var index = 0; index < SpanNames.Length; index++)
            {
                var span = observation.StageSpans[index];

                Assert.Equal(SpanNames[index], span.Name);
                Assert.Equal(span.Name, block[index + 1].System);
                Assert.Equal((uint)repeat, block[index + 1].Frame);
                Assert.Equal(span.WallMs, block[index + 1].SpanMs);
            }
        }

        Assert.Equal(3, record.Statistics.Single(s => s.Metric == "tick.wallMs").Samples);
        Assert.Equal(3, record.Statistics.Single(s => s.Metric == "tick.allocBytes").Samples);
        foreach (var name in SummaryNames)
        {
            Assert.Equal(3, record.Statistics.Single(s => s.Metric == $"system.{name}.spanMs").Samples);
        }

        Assert.Equal(SummaryNames, run.StageSummaries.Select(s => s.Stage));
        Assert.All(run.StageSummaries, s => Assert.Equal(3, s.Repeats));
        Assert.True(run.AllRepeatsSucceeded);
        Assert.Equal(3, record.MeasuredFrames);
        Assert.Equal(3, record.FramesCompleted);
    }

    [Fact]
    public void SmokeRun_ReportsTheRealDocumentAndStableCountsAcrossRepeats()
    {
        using var project = B4bImportTestProject.Create();

        // Independent direct import: the oracle counts come from the importer, not from the adapter.
        var oracle = WorldBuilderGeospatialImporter.Run(project.Options, CancellationToken.None, null);
        Assert.True(oracle.Success);
        Assert.NotNull(oracle.Document);
        var expectedHeightNodes = oracle.Document.MapFile.HeightMapData.Elevations.Length;
        var expectedObjects = oracle.Document.MapFile.ObjectsList.Objects.Length;
        Assert.True(expectedHeightNodes > 0);

        var run = B4bConsumerBenchmark.Run(project.Plan(), new B4bWorldBuilderImportRuntime());

        Assert.All(run.Observations, o =>
        {
            Assert.True(o.ImportSucceeded);
            Assert.True(o.TempDirectoriesRemoved);
            Assert.False(o.Cancelled);
            Assert.Equal(GeospatialImportProgressKind.Completed, o.TerminalKind);
            Assert.True(o.DocumentHeightNodeCount > 0);
            Assert.Equal(expectedHeightNodes, o.DocumentHeightNodeCount);
            Assert.Equal(expectedObjects, o.DocumentObjectCount);
        });
    }

    [Fact]
    public void SmokeRun_LastSpanIncludesCleanupAndSpansPartitionTheBracket()
    {
        using var project = B4bImportTestProject.Create();
        var run = B4bConsumerBenchmark.Run(project.Plan(), new B4bWorldBuilderImportRuntime());

        Assert.All(run.Observations, o =>
        {
            Assert.Equal(SpanNames, o.StageSpans.Select(s => s.Name));
            Assert.Equal(new[] { false, false, false, false, true }, o.StageSpans.Select(s => s.IncludesCleanup));
            Assert.All(o.StageSpans, s =>
            {
                Assert.True(double.IsFinite(s.WallMs));
                Assert.True(s.WallMs >= 0);
            });
            Assert.True(o.StageSpans.Sum(s => s.WallMs) <= o.EndToEndWallMs + 1.0);
            Assert.True(o.EndToEndWallMs > 0);
        });
    }

    [Fact]
    public void SmokeRun_CountersAreNonNegativeAndPeakIsProcessLifetime()
    {
        using var project = B4bImportTestProject.Create();
        var run = B4bConsumerBenchmark.Run(project.Plan(), new B4bWorldBuilderImportRuntime());

        Assert.All(run.Observations, o =>
        {
            Assert.True(o.EndToEndAllocBytesCurrentThread > 0);
            Assert.True(o.EndToEndGc0Delta >= 0 && o.EndToEndGc1Delta >= 0 && o.EndToEndGc2Delta >= 0);
            Assert.All(o.StageSpans, s =>
            {
                Assert.True(s.AllocBytesCurrentThread >= 0);
                Assert.True(s.Gc0Delta >= 0 && s.Gc1Delta >= 0 && s.Gc2Delta >= 0);
            });
        });

        Assert.True(run.ProcessPeakWorkingSetBytes > 0);
        Assert.True(run.ProcessPeakWorkingSetBytes >= run.Record.Environment!.PeakWorkingSetBytes);
    }

    [Fact]
    public void SmokeRun_StageStartingReceivesEndToEndAndEveryStagePerRepeat()
    {
        using var project = B4bImportTestProject.Create();
        var names = new List<string>();

        B4bConsumerBenchmark.Run(project.Plan(), new B4bWorldBuilderImportRuntime(), name => names.Add(name));

        string[] expected = [.. StartedStages, .. StartedStages, .. StartedStages];
        Assert.Equal(expected, names);
    }

    [Fact]
    public void SmokeRun_B1RecordRoundTripsAndCsvCarriesStageRows()
    {
        using var project = B4bImportTestProject.Create();
        var run = B4bConsumerBenchmark.Run(project.Plan(), new B4bWorldBuilderImportRuntime());

        var reloaded = BenchmarkReportWriter.FromJson(BenchmarkReportWriter.ToJson(run.Record));

        Assert.Equal("b1.b4b-import", reloaded.ScenarioId);
        Assert.Equal(run.Record.Seed, reloaded.Seed);
        Assert.Equal(run.Record.TickSamples.Count, reloaded.TickSamples.Count);
        Assert.Equal(run.Record.Statistics.Count, reloaded.Statistics.Count);
        foreach (var original in run.Record.Statistics)
        {
            var roundTripped = reloaded.Statistics.Single(s => s.Metric == original.Metric);
            Assert.Equal(original.Median, roundTripped.Median);
            Assert.Equal(original.ConfidenceLow, roundTripped.ConfidenceLow);
            Assert.Equal(original.ConfidenceHigh, roundTripped.ConfidenceHigh);
        }

        var path = Path.Combine(Path.GetTempPath(), $"b4b-consumer-{Guid.NewGuid():N}.csv");
        try
        {
            BenchmarkReportWriter.WriteCsv(run.Record, path);
            var csv = File.ReadAllText(path);

            Assert.Contains(",system.b4b.import.readSources.meanMs,", csv);
            Assert.Contains(",system.b4b.import.openPackageIncludingCleanup.meanMs,", csv);
            Assert.Contains(",stat.tick.wallMs.median,", csv);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FailedImport_PublishesNoSuccessSummaryAndCleansUp()
    {
        using var project = B4bImportTestProject.Create();
        var run = B4bConsumerBenchmark.Run(project.FailedPlan(), new B4bWorldBuilderImportRuntime());

        Assert.False(run.AllRepeatsSucceeded);
        Assert.Empty(run.StageSummaries);
        Assert.Empty(run.Record.TickSamples);
        Assert.Empty(run.Record.SystemSamples);
        Assert.Empty(run.Record.Statistics);
        Assert.Equal(0, run.Record.FramesCompleted);
        Assert.Equal(3, run.Record.MeasuredFrames);
        Assert.Equal(3, run.Observations.Count);

        Assert.All(run.Observations, o =>
        {
            Assert.False(o.ImportSucceeded);
            Assert.False(o.Cancelled);
            Assert.Equal(0, o.DocumentHeightNodeCount);
            Assert.Equal(0, o.DocumentObjectCount);
            Assert.True(o.TempDirectoriesRemoved);
            Assert.False(o.Succeeded);

            // The progress kind alone is not success: a failed import also ends with Completed.
            Assert.Equal(GeospatialImportProgressKind.Completed, o.TerminalKind);
        });
    }

    [Fact]
    public void CancelledImport_PublishesNoSuccessSummaryAndCleansUp()
    {
        using var project = B4bImportTestProject.Create();
        var run = B4bConsumerBenchmark.Run(
            project.Plan(),
            new CancellingB4bImportRuntime(GeospatialImportProgressStage.Convert));
        string[] cancelledSpanNames =
        [
            B4bConsumerBenchmark.ReadSourcesStage,
            B4bConsumerBenchmark.GenerateChunksStage,
            B4bConsumerBenchmark.WritePayloadStage,
            B4bConsumerBenchmark.ConvertStage + B4bConsumerBenchmark.IncludingCleanupSuffix,
        ];

        Assert.Equal(3, run.Observations.Count);
        Assert.All(run.Observations, o =>
        {
            Assert.True(o.Cancelled);
            Assert.Equal(GeospatialImportProgressStage.Convert, o.CancelledAt);
            Assert.False(o.ImportSucceeded);
            Assert.Equal(GeospatialImportProgressKind.Cancelled, o.TerminalKind);
            Assert.True(o.TempDirectoriesRemoved);
            Assert.Equal(cancelledSpanNames, o.StageSpans.Select(s => s.Name));
            Assert.Equal(new[] { false, false, false, true }, o.StageSpans.Select(s => s.IncludesCleanup));
            Assert.True(o.StageSpans[^1].IncludesCleanup);
        });

        Assert.Empty(run.StageSummaries);
        Assert.Empty(run.Record.TickSamples);
        Assert.Empty(run.Record.SystemSamples);
        Assert.Empty(run.Record.Statistics);
        Assert.Equal(0, run.Record.FramesCompleted);
    }

    [Fact]
    public void MixedRun_WithOneCancelledRepeat_PublishesNoSuccessSummary()
    {
        using var project = B4bImportTestProject.Create();
        var run = B4bConsumerBenchmark.Run(
            project.Plan(),
            new CancellingB4bImportRuntime(GeospatialImportProgressStage.Convert, onlyCallIndex: 1));

        Assert.Equal(2, run.Record.FramesCompleted);
        Assert.Equal(new uint[] { 0, 2 }, run.Record.TickSamples.Select(t => t.Frame));
        Assert.Equal(12, run.Record.SystemSamples.Count);
        Assert.Empty(run.StageSummaries);
        Assert.False(run.AllRepeatsSucceeded);
    }

    [Fact]
    public void Plan_RejectsFewerThanTwoRepeatsBlankManifestAndNullRuntime()
    {
        using var project = B4bImportTestProject.Create();
        var runtime = new B4bWorldBuilderImportRuntime();

        Assert.Throws<ArgumentOutOfRangeException>(() => B4bConsumerBenchmark.Run(project.Plan(repeats: 1), runtime));
        Assert.Throws<ArgumentException>(() => B4bConsumerBenchmark.Run(new B4bConsumerPlan("  "), runtime));
        Assert.Throws<ArgumentNullException>(() => B4bConsumerBenchmark.Run(project.Plan(), null!));
    }

    [Fact]
    public void Reports_AreWrittenToTheRequestedArtifactDirectory()
    {
        // Opt-in evidence export: without PANOPTICON_B4B_ARTIFACT_DIR this test writes nothing.
        var directory = Environment.GetEnvironmentVariable("PANOPTICON_B4B_ARTIFACT_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        using var project = B4bImportTestProject.Create();
        var plan = project.Plan();

        var run = B4bConsumerBenchmark.Run(plan, new B4bWorldBuilderImportRuntime());
        var runJson = Path.Combine(directory, "b4b-import-run.json");
        var runCsv = Path.Combine(directory, "b4b-import-run.csv");
        var stageJson = Path.Combine(directory, "b4b-import-stage-summary.json");
        BenchmarkReportWriter.WriteJson(run.Record, runJson);
        BenchmarkReportWriter.WriteCsv(run.Record, runCsv);
        B4bConsumerRunJson.WriteTo(run, plan, stageJson);

        var cancelled = B4bConsumerBenchmark.Run(
            plan,
            new CancellingB4bImportRuntime(GeospatialImportProgressStage.Convert));
        var cancelledJson = Path.Combine(directory, "b4b-import-cancelled-stage-summary.json");
        B4bConsumerRunJson.WriteTo(cancelled, plan, cancelledJson);

        foreach (var path in new[] { runJson, runCsv, stageJson, cancelledJson })
        {
            Assert.True(File.Exists(path), path);
            Assert.True(new FileInfo(path).Length > 2, path);
        }
    }
}

/// <summary>
/// Import seam that runs the real importer and cancels it right after a chosen stage starts. The
/// cancellation is requested before the stage-start notification is forwarded, so the importer
/// observes it at that stage. Every notification reaches the benchmark's progress unchanged, on the
/// calling thread. Without <paramref name="onlyCallIndex"/> every call is cancelled.
/// </summary>
internal sealed class CancellingB4bImportRuntime(GeospatialImportProgressStage cancelAt, int? onlyCallIndex = null) : IB4bImportRuntime
{
    private int _calls;

    public WorldBuilderGeospatialImportResult Run(
        WorldBuilderGeospatialImportOptions options,
        CancellationToken cancellationToken,
        IProgress<GeospatialImportProgress> progress)
    {
        var callIndex = _calls++;
        var armed = onlyCallIndex is null || onlyCallIndex.Value == callIndex;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var forwarder = new CancelAtStageStart(linked, progress, cancelAt, armed);

        return WorldBuilderGeospatialImporter.Run(options, linked.Token, forwarder);
    }

    private sealed class CancelAtStageStart(
        CancellationTokenSource source,
        IProgress<GeospatialImportProgress> inner,
        GeospatialImportProgressStage cancelAt,
        bool armed) : IProgress<GeospatialImportProgress>
    {
        public void Report(GeospatialImportProgress value)
        {
            if (armed && value.Kind == GeospatialImportProgressKind.StageStarted && value.Stage == cancelAt)
            {
                source.Cancel();
            }

            inner.Report(value);
        }
    }
}
