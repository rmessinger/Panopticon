#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.GeoImport;
using Xunit;

namespace Panopticon.Geospatial.Tests.Cli;

/// <summary>
/// Generals terrain catalog discovery errors. Every case uses synthetic roots and a stub locator
/// through the internal InstallationDiscovery overload; the real installation is never read.
/// </summary>
public sealed class InstallationTerrainTextureCatalogTests : IDisposable
{
    private const string EnvironmentName = "CNC_GENERALS_PATH";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "panopticon-terrain-catalog-" + Guid.NewGuid().ToString("N"));

    public InstallationTerrainTextureCatalogTests()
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
    public void FromDiscoveredGenerals_NoCandidates_ThrowsNotConfiguredNamingGeneralsAndCorrectiveAction()
    {
        var discovery = CreateDiscovery(NoEnvironment, Array.Empty<IInstallationLocator>());

        var error = Assert.Throws<InvalidOperationException>(() => InstallationTerrainTextureCatalog.FromDiscoveredGenerals(discovery));

        Assert.Contains("'generals'", error.Message);
        Assert.Contains("is not configured", error.Message);
        Assert.Contains("Set CNC_GENERALS_PATH", error.Message);
    }

    [Fact]
    public void FromDiscoveredGenerals_EnvironmentPathWithoutInstallFiles_ThrowsInvalidPathNamingPathMissingFilesAndCorrectiveAction()
    {
        var empty = CreateRoot("invalid-generals");
        var discovery = CreateDiscovery(EnvironmentWith(empty), Array.Empty<IInstallationLocator>());

        var error = Assert.Throws<InvalidOperationException>(() => InstallationTerrainTextureCatalog.FromDiscoveredGenerals(discovery));

        Assert.Contains("'generals'", error.Message);
        Assert.Contains(empty, error.Message);
        Assert.Contains("generals.exe", error.Message);
        Assert.Contains("INI.big", error.Message);
        Assert.Contains("Point CNC_GENERALS_PATH", error.Message);
    }

    [Fact]
    public void FromDiscoveredGenerals_TwoAutoDiscoveredInstallations_ThrowsAmbiguousListingBothPathsAndCorrectiveAction()
    {
        var first = CreateGeneralsRoot("ambiguous-first");
        var second = CreateGeneralsRoot("ambiguous-second");
        var discovery = CreateDiscovery(NoEnvironment, [new FixedPathLocator(first, second)]);

        var error = Assert.Throws<InvalidOperationException>(() => InstallationTerrainTextureCatalog.FromDiscoveredGenerals(discovery));

        Assert.Contains("'generals'", error.Message);
        Assert.Contains("Several", error.Message);
        Assert.Contains(first, error.Message);
        Assert.Contains(second, error.Message);
        Assert.Contains("Set CNC_GENERALS_PATH to one of:", error.Message);
    }

    private static InstallationDiscovery CreateDiscovery(Func<string, string?> environment, IEnumerable<IInstallationLocator> locators)
    {
        return new InstallationDiscovery(ContentProviderCatalog.All, locators, environment);
    }

    private static string? NoEnvironment(string name)
    {
        return null;
    }

    private static Func<string, string?> EnvironmentWith(string path)
    {
        return name => string.Equals(name, EnvironmentName, StringComparison.Ordinal) ? path : null;
    }

    private string CreateRoot(string name)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        return root;
    }

    private string CreateGeneralsRoot(string name)
    {
        var root = CreateRoot(name);
        File.Create(Path.Combine(root, "generals.exe")).Dispose();
        File.Create(Path.Combine(root, "INI.big")).Dispose();
        return root;
    }

    private sealed class FixedPathLocator(params string[] paths) : IInstallationLocator
    {
        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
        {
            return [];
        }

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
        {
            return paths;
        }
    }
}
