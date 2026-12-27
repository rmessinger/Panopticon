using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Panopticon.Tests.Guards;

/// <summary>
/// Fails when shared src code gains, loses, or changes an implicit C&amp;C Generals dependency relative to the committed
/// allowlist. Runs on every test run; no install or category is required.
/// </summary>
public sealed class GeneralsDependencyGuardTests
{
    private const string AllowlistRelativePath = "test/Panopticon.Simulation.Tests/Guards/generals-dependency-allowlist.tsv";

    [Fact]
    public void SharedSources_MatchTheCommittedAllowlist()
    {
        var root = GeneralsSourceFiles.FindRepositoryRoot();
        var scan = GeneralsDependencyScanner.ScanRepository(root);
        var entries = GeneralsAllowlist.Load(Path.Combine(root, AllowlistRelativePath));
        var failures = GeneralsDependencyComparison.Compare(scan.Hits, entries);

        Assert.True(scan.FilesScanned > 0, "The Generals guard found no shared source files under src/.");
        Assert.True(failures.Count == 0, FailureMessage(failures));
    }

    private static string FailureMessage(IReadOnlyList<string> failures)
    {
        return "Shared source has a Generals dependency that is not in the allowlist, or the allowlist is out of date.\n"
            + "For each new use, either declare the content source explicitly, or add an entry with a one-line technical reason to\n"
            + $"{AllowlistRelativePath} (tab-separated: file, rule, count, reason).\n"
            + string.Join("\n", failures);
    }
}
