using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.WorldBuilder.Core;
using Xunit;

namespace Panopticon.Tests.Tools.WorldBuilder.Core;

/// <summary>
/// Tests for <see cref="WorldBuilderInstallationResolver"/>. Each call gets an injected <see cref="InstallationDiscovery"/>
/// with a fake environment and a fake locator, so the host's installs never matter and the process environment is never written.
/// </summary>
public sealed class WorldBuilderInstallationResolverTests : IDisposable
{
    private const string PathVariable = "CNC_GENERALS_PATH";

    private readonly List<string> _roots = [];

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    // A directory that passes the Generals probe: generals.exe and INI.big.
    private string CreateInstallRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "WbResolverTest_Install_" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        File.Create(Path.Combine(root, "generals.exe")).Dispose();
        File.Create(Path.Combine(root, "INI.big")).Dispose();
        _roots.Add(root);
        return root;
    }

    private string CreateNonInstallRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "WbResolverTest_Empty_" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        _roots.Add(root);
        return root;
    }

    private static string MissingPath()
    {
        return Path.Combine(Path.GetTempPath(), "WbResolverTest_Missing_" + Guid.NewGuid());
    }

    private static InstallationDiscovery Discovery(IEnumerable<string> autoPaths, string? envPath = null)
    {
        var environment = new Dictionary<string, string?> { [PathVariable] = envPath };
        return new InstallationDiscovery(
            ContentProviderCatalog.All,
            new IInstallationLocator[] { new FakeLocator(autoPaths) },
            name => environment.TryGetValue(name, out var value) ? value : null);
    }

    // ── Saved path across calls ───────────────────────────────────────────────

    [Fact]
    public void SavedPath_ValidThenInvalidThenValid_ResolvesEachCall()
    {
        var first = CreateInstallRoot();
        var second = CreateInstallRoot();
        var missing = MissingPath();
        var processValueBefore = Environment.GetEnvironmentVariable(PathVariable);

        var valid = WorldBuilderInstallationResolver.Resolve(first, Discovery([]));
        Assert.Equal(first, valid.Installation!.Path);
        Assert.Null(valid.Reason);
        Assert.Null(valid.Notice);

        var invalid = WorldBuilderInstallationResolver.Resolve(missing, Discovery([]));
        Assert.Null(invalid.Installation);
        Assert.Contains(missing, invalid.Reason ?? string.Empty);
        Assert.Contains("Help > Settings", invalid.Reason ?? string.Empty);

        var validAgain = WorldBuilderInstallationResolver.Resolve(second, Discovery([]));
        Assert.Equal(second, validAgain.Installation!.Path);
        Assert.Null(validAgain.Reason);

        Assert.Equal(processValueBefore, Environment.GetEnvironmentVariable(PathVariable));
    }

    // ── Environment and auto-discovery come first ─────────────────────────────

    [Fact]
    public void EnvironmentPath_WinsOverDifferentValidSavedPath_NoticeNamesSavedPath()
    {
        var envRoot = CreateInstallRoot();
        var savedRoot = CreateInstallRoot();

        var result = WorldBuilderInstallationResolver.Resolve(savedRoot, Discovery([], envRoot));

        Assert.Equal(envRoot, result.Installation!.Path);
        Assert.Null(result.Reason);
        Assert.Contains(savedRoot, result.Notice ?? string.Empty);
        Assert.Contains("not in use", result.Notice ?? string.Empty);
    }

    [Fact]
    public void EnvironmentPath_WithInvalidSavedPath_NoticeSaysNotAGeneralsInstall()
    {
        var envRoot = CreateInstallRoot();
        var missing = MissingPath();

        var result = WorldBuilderInstallationResolver.Resolve(missing, Discovery([], envRoot));

        Assert.Equal(envRoot, result.Installation!.Path);
        Assert.Contains(missing, result.Notice ?? string.Empty);
        Assert.Contains("is not a Generals install", result.Notice ?? string.Empty);
    }

    [Fact]
    public void AutoDiscovered_WinsOverDifferentSavedPath_NoticeSet()
    {
        var autoRoot = CreateInstallRoot();
        var savedRoot = CreateInstallRoot();

        var result = WorldBuilderInstallationResolver.Resolve(savedRoot, Discovery([autoRoot]));

        Assert.Equal(autoRoot, result.Installation!.Path);
        Assert.Null(result.Reason);
        Assert.Contains(savedRoot, result.Notice ?? string.Empty);
    }

    [Fact]
    public void AutoDiscovered_SameAsSavedPath_NoNotice()
    {
        var autoRoot = CreateInstallRoot();

        var result = WorldBuilderInstallationResolver.Resolve(autoRoot, Discovery([autoRoot]));

        Assert.Equal(autoRoot, result.Installation!.Path);
        Assert.Null(result.Notice);
    }

    // ── Nothing found ─────────────────────────────────────────────────────────

    [Fact]
    public void NothingFound_ValidSavedPath_IsUsedWithoutReason()
    {
        var savedRoot = CreateInstallRoot();

        var result = WorldBuilderInstallationResolver.Resolve(savedRoot, Discovery([]));

        Assert.Equal(savedRoot, result.Installation!.Path);
        Assert.Null(result.Reason);
        Assert.Null(result.Notice);
    }

    [Fact]
    public void NothingFound_InvalidSavedPath_ReasonNamesPath()
    {
        var nonInstall = CreateNonInstallRoot();

        var result = WorldBuilderInstallationResolver.Resolve(nonInstall, Discovery([]));

        Assert.Null(result.Installation);
        Assert.Contains(nonInstall, result.Reason ?? string.Empty);
        Assert.Contains("Help > Settings", result.Reason ?? string.Empty);
    }

    [Fact]
    public void NothingFound_NoSavedPath_ReasonMentionsEnvironmentVariable()
    {
        var result = WorldBuilderInstallationResolver.Resolve(null, Discovery([]));

        Assert.Null(result.Installation);
        Assert.Contains(PathVariable, result.Reason ?? string.Empty);
        Assert.Null(result.Notice);
    }

    [Fact]
    public void NothingFound_BlankSavedPath_TreatedAsNoSavedPath()
    {
        var result = WorldBuilderInstallationResolver.Resolve("   ", Discovery([]));

        Assert.Null(result.Installation);
        Assert.Contains(PathVariable, result.Reason ?? string.Empty);
    }

    // ── Ambiguity ─────────────────────────────────────────────────────────────

    [Fact]
    public void TwoAutoDiscovered_NoSavedPath_ReasonListsBothAndChoosesNone()
    {
        var first = CreateInstallRoot();
        var second = CreateInstallRoot();

        var result = WorldBuilderInstallationResolver.Resolve(null, Discovery([first, second]));

        Assert.Null(result.Installation);
        Assert.Contains(first, result.Reason ?? string.Empty);
        Assert.Contains(second, result.Reason ?? string.Empty);
    }

    [Fact]
    public void TwoAutoDiscovered_SavedPathNamesOne_UsesIt()
    {
        var first = CreateInstallRoot();
        var second = CreateInstallRoot();

        var result = WorldBuilderInstallationResolver.Resolve(second, Discovery([first, second]));

        Assert.Equal(second, result.Installation!.Path);
        Assert.Null(result.Reason);
    }

    [Fact]
    public void InvalidEnvironmentPath_ValidSavedPath_UsesSavedPathWithNoticeNamingVariable()
    {
        var savedRoot = CreateInstallRoot();
        var envMissing = MissingPath();

        var result = WorldBuilderInstallationResolver.Resolve(savedRoot, Discovery([], envMissing));

        Assert.Equal(savedRoot, result.Installation!.Path);
        Assert.Null(result.Reason);
        Assert.Contains(PathVariable, result.Notice ?? string.Empty);
        Assert.Contains(envMissing, result.Notice ?? string.Empty);
        Assert.Contains(savedRoot, result.Notice ?? string.Empty);
    }

    [Fact]
    public void InvalidEnvironmentPath_InvalidSavedPath_ReasonNamesBothPaths()
    {
        var envNonInstall = CreateNonInstallRoot();
        var savedMissing = MissingPath();

        var result = WorldBuilderInstallationResolver.Resolve(savedMissing, Discovery([], envNonInstall));

        Assert.Null(result.Installation);
        Assert.Contains(envNonInstall, result.Reason ?? string.Empty);
        Assert.Contains(savedMissing, result.Reason ?? string.Empty);
        Assert.Contains(PathVariable, result.Reason ?? string.Empty);
        Assert.EndsWith(SavedSuffix, result.Reason ?? string.Empty, StringComparison.Ordinal);
    }

    private const string SavedSuffix = "This path is saved in Help > Settings.";

    private sealed class FakeLocator(IEnumerable<string> paths) : IInstallationLocator
    {
        private readonly string[] _paths = paths.ToArray();

        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game) => [];

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game) => _paths;
    }
}
