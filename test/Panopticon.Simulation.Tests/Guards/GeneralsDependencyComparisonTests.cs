using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Panopticon.Tests.Guards;

/// <summary>In-memory checks that the comparison fails on a new use, a count change, and a stale entry.</summary>
public sealed class GeneralsDependencyComparisonTests
{
    private const string SourceFile = "src/Panopticon.Simulation/Sample.cs";

    [Fact]
    public void NewUse_IsReported_WithFileLineRuleAndText()
    {
        var hits = new[] { new GeneralsDependencyHit(SourceFile, 3, GeneralsDependencyRule.SageGameDefault, "var g = SageGame.CncGenerals;") };

        var failures = GeneralsDependencyComparison.Compare(hits, []);

        var failure = Assert.Single(failures);
        Assert.StartsWith("New use: src/Panopticon.Simulation/Sample.cs:3 [sagegame-default]", failure);
        Assert.EndsWith("var g = SageGame.CncGenerals;", failure);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void CountMismatch_FailsInEitherDirection(int expected, int observed)
    {
        var hits = Enumerable.Range(1, observed)
            .Select(line => new GeneralsDependencyHit(SourceFile, line, GeneralsDependencyRule.StockContentNameDefault, "\"FactionGLA\""))
            .ToArray();
        var entries = new[] { new GeneralsAllowlistEntry(SourceFile, GeneralsDependencyRule.StockContentNameDefault, expected, "Reason.") };

        var failures = GeneralsDependencyComparison.Compare(hits, entries);

        Assert.Contains(failures, failure => failure.StartsWith($"Count changed for {SourceFile} [stock-name-default]: allowlist expects {expected}, found {observed}.", System.StringComparison.Ordinal));
    }

    [Fact]
    public void StaleEntry_FailsWhenTheHitIsGone()
    {
        var entries = new[] { new GeneralsAllowlistEntry(SourceFile, GeneralsDependencyRule.EnvironmentPathRead, 1, "Reason.") };

        var failures = GeneralsDependencyComparison.Compare([], entries);

        var failure = Assert.Single(failures);
        Assert.StartsWith($"Stale allowlist entry: {SourceFile} [env-path] expects 1, found 0.", failure);
    }

    [Fact]
    public void MatchingHitAndEntry_Pass()
    {
        var hits = new[] { new GeneralsDependencyHit(SourceFile, 7, GeneralsDependencyRule.FirstMatchDiscovery, "FindAllInstallations(g)[0]") };
        var entries = new[] { new GeneralsAllowlistEntry(SourceFile, GeneralsDependencyRule.FirstMatchDiscovery, 1, "Reason.") };

        Assert.Empty(GeneralsDependencyComparison.Compare(hits, entries));
    }

    [Fact]
    public void DuplicateEntry_Fails()
    {
        var entries = new List<GeneralsAllowlistEntry>
        {
            new(SourceFile, GeneralsDependencyRule.EnvironmentPathRead, 1, "Reason."),
            new(SourceFile, GeneralsDependencyRule.EnvironmentPathRead, 1, "Reason."),
        };
        var hits = new[] { new GeneralsDependencyHit(SourceFile, 2, GeneralsDependencyRule.EnvironmentPathRead, "\"CNC_GENERALS_PATH\"") };

        var failures = GeneralsDependencyComparison.Compare(hits, entries);

        Assert.Contains(failures, failure => failure.StartsWith("Duplicate allowlist entry:", System.StringComparison.Ordinal));
    }
}
