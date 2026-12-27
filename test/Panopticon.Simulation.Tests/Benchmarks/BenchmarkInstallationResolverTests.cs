using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.Benchmarks.Simulation;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests.Benchmarks;

public sealed class BenchmarkInstallationResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BenchmarkInstallationResolverTests_" + Guid.NewGuid());

    public BenchmarkInstallationResolverTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Resolve_ValidEnvironmentInstall_ReturnsInstallationWithoutReason()
    {
        var path = CreateInstall();

        var result = BenchmarkInstallationResolver.Resolve(Discovery(("CNC_GENERALS_PATH", path)));

        Assert.Equal(path, result.Installation?.Path);
        Assert.Null(result.Reason);
    }

    [Fact]
    public void Resolve_NoInstall_ReturnsUsefulReason()
    {
        var result = BenchmarkInstallationResolver.Resolve(Discovery());

        Assert.Null(result.Installation);
        Assert.Contains("generals", result.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CNC_GENERALS_PATH", result.Reason);
    }

    [Fact]
    public void Resolve_InvalidEnvironmentPath_ReturnsPathInReason()
    {
        var path = Path.Combine(_root, "invalid");
        Directory.CreateDirectory(path);

        var result = BenchmarkInstallationResolver.Resolve(Discovery(("CNC_GENERALS_PATH", path)));

        Assert.Null(result.Installation);
        Assert.Contains(path, result.Reason);
    }

    private string CreateInstall()
    {
        var path = Path.Combine(_root, "valid");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "generals.exe"), string.Empty);
        File.WriteAllText(Path.Combine(path, "INI.big"), string.Empty);
        return path;
    }

    private static InstallationDiscovery Discovery(params (string Name, string Value)[] values)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            environment.Add(name, value);
        }

        return new InstallationDiscovery(
            ContentProviderCatalog.All,
            Array.Empty<IInstallationLocator>(),
            name => environment.TryGetValue(name, out var value) ? value : null);
    }
}
