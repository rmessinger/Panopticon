using System;
using System.IO;
using System.Threading;
using Panopticon.Tools.H5Migrate;
using Xunit;

namespace Panopticon.Tests.Tools.H5Migrate;

/// <summary>
/// The install-path order of the INI commands: --game-path, then --install, then CNC_GENERALS_PATH. The environment
/// lookup is injected, and an explicit path that does not hold the Generals data fails without falling through.
/// </summary>
public sealed class H5MigrateGamePathTests
{
    [Fact]
    public void SelectGamePath_GamePathWinsOverInstallPathAndEnvironment()
    {
        var selected = H5MigrateCli.SelectGamePath("game", "install", _ => "env");

        Assert.Equal("game", selected);
    }

    [Fact]
    public void SelectGamePath_InstallPathWinsOverEnvironment()
    {
        var selected = H5MigrateCli.SelectGamePath(null, "install", _ => "env");

        Assert.Equal("install", selected);
    }

    [Fact]
    public void SelectGamePath_NoOptions_UsesCncGeneralsPathFromEnvironment()
    {
        string? requested = null;

        var selected = H5MigrateCli.SelectGamePath(null, null, name =>
        {
            requested = name;
            return "env";
        });

        Assert.Equal("env", selected);
        Assert.Equal("CNC_GENERALS_PATH", requested);
    }

    [Fact]
    public void SelectGamePath_NothingSet_ReturnsNull()
    {
        Assert.Null(H5MigrateCli.SelectGamePath(null, null, _ => null));
    }

    [Fact]
    public void ConvertIni_ExplicitNonexistentGamePath_ExitsOneNamingThePathAndLeavesNoPackage()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "H5MigrateGamePathTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            var missing = Path.Combine(tempRoot, "no-such-install");
            var packageDir = Path.Combine(tempRoot, "package");
            using var standardOut = new StringWriter();
            using var errorOut = new StringWriter();

            // The explicit path decides the outcome whatever CNC_GENERALS_PATH holds, so this runs unchanged on a host that sets it.
            var exitCode = H5MigrateCli.Run(
                ["convert-ini", "--out", packageDir, "--game-path", missing, "--p6b"],
                standardOut,
                errorOut,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Contains(missing, errorOut.ToString(), StringComparison.Ordinal);
            Assert.Contains("no package was left at", errorOut.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(packageDir));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
