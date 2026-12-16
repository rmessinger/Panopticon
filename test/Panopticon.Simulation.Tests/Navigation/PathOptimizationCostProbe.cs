using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Panopticon.Navigation;
using Xunit;

namespace Panopticon.Tests.Navigation;

/// <summary>
/// WP1175 opt-in micro-benchmark of route optimisation on the corpus grid, for before-and-after
/// measurement on one machine; set PANOPTICON_PATH_COST_OUTPUT to a report path to run it.
/// </summary>
public class PathOptimizationCostProbe
{
    private const int Repetitions = 21;

    [Fact]
    public void OptimisationCost_OnCorpusGrid()
    {
        var outputPath = Environment.GetEnvironmentVariable("PANOPTICON_PATH_COST_OUTPUT");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        var fixture = PathEqualityCorpus.Load(
            Path.Combine(Environment.CurrentDirectory, "Navigation", "PathEqualityCorpus.json"));
        var graph = PathEqualityCorpus.BuildGraph(fixture);
        var cases = fixture.Cases.Where(pathCase => pathCase.Reachable).ToList();

        // One warm-up pass so JIT and cache effects do not land in the first recorded repetition.
        foreach (var pathCase in cases)
        {
            Measure(pathCase, graph);
        }

        var searchUs = new double[cases.Count][];
        var smoothUs = new double[cases.Count][];
        var rawWaypoints = new int[cases.Count];
        var smoothedWaypoints = new int[cases.Count];
        for (var i = 0; i < cases.Count; i++)
        {
            searchUs[i] = new double[Repetitions];
            smoothUs[i] = new double[Repetitions];
        }

        for (var repetition = 0; repetition < Repetitions; repetition++)
        {
            for (var i = 0; i < cases.Count; i++)
            {
                var sample = Measure(cases[i], graph);
                searchUs[i][repetition] = sample.SearchUs;
                smoothUs[i][repetition] = sample.SmoothUs;
                rawWaypoints[i] = sample.RawWaypoints;
                smoothedWaypoints[i] = sample.SmoothedWaypoints;
            }
        }

        var perCase = new List<(string Bucket, CaseSample Medians)>();
        for (var i = 0; i < cases.Count; i++)
        {
            var medians = new CaseSample(
                Median(searchUs[i]),
                Median(smoothUs[i]),
                rawWaypoints[i],
                smoothedWaypoints[i]);
            perCase.Add((BucketName(cases[i].Name), medians));
        }

        var lines = new List<string>
        {
            FormattableString.Invariant(
                $"cases={cases.Count} repetitions={Repetitions} grid={fixture.Width}x{fixture.Height}")
        };

        var bucketNames = new[] { "passable-short-", "passable-medium-", "passable-long-", "other" };
        foreach (var bucketName in bucketNames)
        {
            var bucket = perCase.Where(entry => entry.Bucket == bucketName).ToList();
            var searchMedianUs = Median(bucket.Select(entry => entry.Medians.SearchUs).ToArray());
            var smoothMedianUs = Median(bucket.Select(entry => entry.Medians.SmoothUs).ToArray());
            var rawMedian = Median(bucket.Select(entry => entry.Medians.RawWaypoints).ToArray());
            var smoothedMedian = Median(bucket.Select(entry => entry.Medians.SmoothedWaypoints).ToArray());
            lines.Add(FormattableString.Invariant(
                $"bucket={bucketName} cases={bucket.Count} searchMedianUs={searchMedianUs:0.0} smoothMedianUs={smoothMedianUs:0.0} rawWaypointsMedian={rawMedian} smoothedWaypointsMedian={smoothedMedian}"));
        }

        var searchMeanUs = perCase.Average(entry => entry.Medians.SearchUs);
        var smoothMeanUs = perCase.Average(entry => entry.Medians.SmoothUs);
        lines.Add(FormattableString.Invariant(
            $"all cases={perCase.Count} searchMeanUs={searchMeanUs:0.0} smoothMeanUs={smoothMeanUs:0.0} smoothSharePercent={100.0 * smoothMeanUs / (searchMeanUs + smoothMeanUs):0.0}"));

        lines.Add(FormattableString.Invariant(
            $"routeCells rawWaypointsTotal={perCase.Sum(entry => entry.Medians.RawWaypoints)} smoothedWaypointsTotal={perCase.Sum(entry => entry.Medians.SmoothedWaypoints)}"));

        File.WriteAllLines(outputPath, lines);
    }

    private static CaseSample Measure(PathEqualityCase pathCase, Graph graph)
    {
        var startNode = graph.GetNode(pathCase.StartX, pathCase.StartY);
        var endNode = graph.GetNode(pathCase.EndX, pathCase.EndY);

        var t0 = Stopwatch.GetTimestamp();
        var route = graph.Search(startNode, endNode);
        PathOptimizer.RemoveRedundantNodes(route);
        var copy = new List<Node>(route);
        var t1 = Stopwatch.GetTimestamp();
        PathOptimizer.SmoothPath(copy, graph);
        var t2 = Stopwatch.GetTimestamp();

        Assert.NotNull(route);

        return new CaseSample(
            (t1 - t0) * 1_000_000.0 / Stopwatch.Frequency,
            (t2 - t1) * 1_000_000.0 / Stopwatch.Frequency,
            route.Count,
            copy.Count);
    }

    private static string BucketName(string caseName)
    {
        if (caseName.StartsWith("passable-short-", StringComparison.Ordinal))
        {
            return "passable-short-";
        }

        if (caseName.StartsWith("passable-medium-", StringComparison.Ordinal))
        {
            return "passable-medium-";
        }

        if (caseName.StartsWith("passable-long-", StringComparison.Ordinal))
        {
            return "passable-long-";
        }

        return "other";
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0)
        {
            return 0.0;
        }

        var sorted = values.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }

    private static int Median(int[] values)
    {
        if (values.Length == 0)
        {
            return 0;
        }

        var sorted = values.OrderBy(value => value).ToArray();
        return sorted[sorted.Length / 2];
    }

    private sealed record CaseSample(
        double SearchUs,
        double SmoothUs,
        int RawWaypoints,
        int SmoothedWaypoints);
}
