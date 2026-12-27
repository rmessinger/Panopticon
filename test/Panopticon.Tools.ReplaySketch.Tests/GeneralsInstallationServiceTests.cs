using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.ReplaySketch.Services;

namespace Panopticon.Tests.Tools.ReplaySketch;

/// <summary>
/// Tests for <see cref="GeneralsInstallationService"/>. Every service here gets an injected
/// <see cref="InstallationDiscovery"/> with a fake locator and a fake environment, so the tests do not
/// depend on the host's installs and never write the process environment.
/// </summary>
public class GeneralsInstallationServiceTests : IDisposable
{
    private const string PathVariable = "CNC_GENERALS_PATH";

    private readonly List<string> _installRoots = [];

    public void Dispose()
    {
        foreach (var root in _installRoots)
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
        var root = Path.Combine(Path.GetTempPath(), "ReplaySketchTest_Install_" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        File.Create(Path.Combine(root, "generals.exe")).Dispose();
        File.Create(Path.Combine(root, "INI.big")).Dispose();
        _installRoots.Add(root);
        return root;
    }

    private string MissingPath()
    {
        return Path.Combine(Path.GetTempPath(), "ReplaySketchTest_Missing_" + Guid.NewGuid());
    }

    private static InstallationDiscovery Discovery(IEnumerable<string> autoPaths, IReadOnlyDictionary<string, string?>? environment = null)
    {
        return new InstallationDiscovery(
            ContentProviderCatalog.All,
            new IInstallationLocator[] { new FakeLocator(autoPaths) },
            name => environment is not null && environment.TryGetValue(name, out var value) ? value : null);
    }

    private static IReadOnlyDictionary<string, string?> EnvironmentWith(string? pathValue)
    {
        return new Dictionary<string, string?> { [PathVariable] = pathValue };
    }

    private static string? ChildPathValue(ProcessStartInfo startInfo)
    {
        return startInfo.Environment.TryGetValue(PathVariable, out var value) ? value : null;
    }

    // ── Explicit path (SetPath) ───────────────────────────────────────────────

    [Fact]
    public void SetPath_ValidThenInvalidThenValid_ResolvesEachInOneInstance()
    {
        var first = CreateInstallRoot();
        var second = CreateInstallRoot();
        var missing = MissingPath();
        var processValueBefore = System.Environment.GetEnvironmentVariable(PathVariable);
        var service = new GeneralsInstallationService(Discovery(Array.Empty<string>()));

        service.SetPath(first);
        Assert.True(service.TryGetInstallation(out var found));
        Assert.Equal(first, found!.Path);
        Assert.Null(service.UnavailableReason);

        service.SetPath(missing);
        Assert.False(service.TryGetInstallation(out var notFound));
        Assert.Null(notFound);
        Assert.Contains(missing, service.UnavailableReason ?? string.Empty);

        service.SetPath(second);
        Assert.True(service.TryGetInstallation(out var again));
        Assert.Equal(second, again!.Path);

        Assert.Equal(processValueBefore, System.Environment.GetEnvironmentVariable(PathVariable));
    }

    [Fact]
    public void SetPath_InvalidExplicitPath_DoesNotFallBackToEnvironmentOrAutoDiscovery()
    {
        var envRoot = CreateInstallRoot();
        var autoRoot = CreateInstallRoot();
        var missing = MissingPath();
        var nonInstall = Path.Combine(Path.GetTempPath(), "ReplaySketchTest_Empty_" + Guid.NewGuid());
        Directory.CreateDirectory(nonInstall);
        _installRoots.Add(nonInstall);

        var service = new GeneralsInstallationService(Discovery([autoRoot], EnvironmentWith(envRoot)));

        service.SetPath(missing);
        Assert.False(service.TryGetInstallation(out var installation));
        Assert.Null(installation);
        Assert.Contains(missing, service.UnavailableReason ?? string.Empty);

        service.SetPath(nonInstall);
        Assert.False(service.TryGetInstallation(out installation));
        Assert.Null(installation);
        Assert.Contains(nonInstall, service.UnavailableReason ?? string.Empty);
    }

    [Fact]
    public void SetPath_Blank_ClearsExplicitPath()
    {
        var envRoot = CreateInstallRoot();
        var service = new GeneralsInstallationService(Discovery(Array.Empty<string>(), EnvironmentWith(envRoot)));

        service.SetPath(MissingPath());
        Assert.False(service.TryGetInstallation(out _));

        service.SetPath("   ");
        Assert.True(service.TryGetInstallation(out var installation));
        Assert.Equal(envRoot, installation!.Path);
    }

    // ── Precedence: explicit, then environment, then auto-discovery ───────────

    [Fact]
    public void Precedence_ExplicitPathWinsOverEnvironment()
    {
        var explicitRoot = CreateInstallRoot();
        var envRoot = CreateInstallRoot();
        var service = new GeneralsInstallationService(Discovery(Array.Empty<string>(), EnvironmentWith(envRoot)));

        service.SetPath(explicitRoot);

        Assert.True(service.TryGetInstallation(out var installation));
        Assert.Equal(explicitRoot, installation!.Path);
    }

    [Fact]
    public void Precedence_EnvironmentWinsOverAutoDiscovery()
    {
        var envRoot = CreateInstallRoot();
        var autoRoot = CreateInstallRoot();
        var service = new GeneralsInstallationService(Discovery([autoRoot], EnvironmentWith(envRoot)));

        Assert.True(service.TryGetInstallation(out var installation));
        Assert.Equal(envRoot, installation!.Path);
    }

    [Fact]
    public void Precedence_SingleAutoDiscoveredInstallIsFound()
    {
        var autoRoot = CreateInstallRoot();
        var service = new GeneralsInstallationService(Discovery([autoRoot], EnvironmentWith(null)));

        Assert.True(service.TryGetInstallation(out var installation));
        Assert.Equal(autoRoot, installation!.Path);
    }

    [Fact]
    public void Precedence_EnvironmentOnlyResolvesEnvironmentPath()
    {
        var envRoot = CreateInstallRoot();
        var service = new GeneralsInstallationService(Discovery(Array.Empty<string>(), EnvironmentWith(envRoot)));

        Assert.True(service.TryGetInstallation(out var installation));
        Assert.Equal(envRoot, installation!.Path);
    }

    // ── Ambiguity ─────────────────────────────────────────────────────────────

    [Fact]
    public void AutoDiscovery_TwoInstalls_ReportsSeveralAndListsBoth()
    {
        var first = CreateInstallRoot();
        var second = CreateInstallRoot();
        var service = new GeneralsInstallationService(Discovery([first, second], EnvironmentWith(null)));

        Assert.False(service.TryGetInstallation(out var installation));
        Assert.Null(installation);
        var reason = service.UnavailableReason ?? string.Empty;
        Assert.Contains("Several", reason);
        Assert.Contains(first, reason);
        Assert.Contains(second, reason);
    }

    // ── Caching ───────────────────────────────────────────────────────────────

    [Fact]
    public void Cache_SuccessWhoseFolderWasDeleted_IsNotReturned()
    {
        var root = CreateInstallRoot();
        var discovery = Discovery(Array.Empty<string>());
        var service = new GeneralsInstallationService(discovery);
        service.SetPath(root);
        Assert.True(service.TryGetInstallation(out _));

        Directory.Delete(root, recursive: true);

        Assert.False(service.TryGetInstallation(out var installation));
        Assert.Null(installation);
    }

    [Fact]
    public void Cache_SecondInstanceDoesNotSeeFirstInstancesSetPath()
    {
        var root = CreateInstallRoot();
        var discovery = Discovery(Array.Empty<string>());
        var first = new GeneralsInstallationService(discovery);
        first.SetPath(root);
        Assert.True(first.TryGetInstallation(out _));

        var second = new GeneralsInstallationService(discovery);

        Assert.False(second.TryGetInstallation(out var installation));
        Assert.Null(installation);
    }

    // ── ApplyTo ───────────────────────────────────────────────────────────────

    [Fact]
    public void ApplyTo_WithExplicitPath_SetsChildVariableOnly()
    {
        var root = CreateInstallRoot();
        var processValueBefore = System.Environment.GetEnvironmentVariable(PathVariable);
        var service = new GeneralsInstallationService(Discovery(Array.Empty<string>()));
        service.SetPath(root);
        var startInfo = new ProcessStartInfo("launcher");

        service.ApplyTo(startInfo);

        Assert.Equal(root, startInfo.Environment[PathVariable]);
        Assert.Equal(processValueBefore, System.Environment.GetEnvironmentVariable(PathVariable));
    }

    [Fact]
    public void ApplyTo_WithoutExplicitPath_LeavesChildEnvironmentUnchanged()
    {
        var expected = ChildPathValue(new ProcessStartInfo("launcher"));
        var service = new GeneralsInstallationService(Discovery(Array.Empty<string>(), EnvironmentWith(CreateInstallRoot())));
        var startInfo = new ProcessStartInfo("launcher");

        service.ApplyTo(startInfo);

        Assert.Equal(expected, ChildPathValue(startInfo));
    }

    [Fact]
    public void ApplyTo_NeverChangesProcessEnvironment()
    {
        var root = CreateInstallRoot();
        var processValueBefore = System.Environment.GetEnvironmentVariable(PathVariable);
        var service = new GeneralsInstallationService(Discovery(Array.Empty<string>()));
        service.SetPath(root);

        service.ApplyTo(new ProcessStartInfo("launcher"));

        Assert.Equal(processValueBefore, System.Environment.GetEnvironmentVariable(PathVariable));
    }

    // Fake locator: candidate roots only. Probing and the environment go through InstallationDiscovery.
    private sealed class FakeLocator(IEnumerable<string> paths) : IInstallationLocator
    {
        private readonly string[] _paths = paths.ToArray();

        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game) => [];

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game) => _paths;
    }
}
