using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.IO;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Data.InstallationLocator;

public sealed class EnvironmentInstallationLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EnvironmentInstallationLocatorTests_" + Guid.NewGuid());

    public EnvironmentInstallationLocatorTests()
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

    private string CreateRoot(string name, params string[] files)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        foreach (var file in files)
        {
            File.Create(Path.Combine(root, file)).Dispose();
        }

        return root;
    }

    [Fact]
    public void FindInstallations_ValidGeneralsRoot_ReturnsInstallationAndOnlyRequestsGeneralsVariable()
    {
        var root = CreateRoot("generals", "Generals.exe", "INI.big");
        var recorder = new EnvironmentRecorder(("CNC_GENERALS_PATH", root));
        var locator = new EnvironmentInstallationLocator(recorder.Get);

        var installation = Assert.Single(locator.FindInstallations(GeneralsDefinition.Instance));

        Assert.Equal(root, installation.Path);
        Assert.Null(installation.BaseGame);
        Assert.Equal(new[] { "CNC_GENERALS_PATH" }, recorder.Requested);
    }

    [Fact]
    public void FindInstallations_ExistingDirectoryWithoutGameFiles_ReturnsNothing()
    {
        var root = CreateRoot("empty");
        var locator = new EnvironmentInstallationLocator(new EnvironmentRecorder(("CNC_GENERALS_PATH", root)).Get);

        Assert.Empty(locator.FindInstallations(GeneralsDefinition.Instance));
    }

    [Fact]
    public void FindInstallations_ValueNamingMissingDirectory_ReturnsNothing()
    {
        var missing = Path.Combine(_root, "missing");
        var locator = new EnvironmentInstallationLocator(new EnvironmentRecorder(("CNC_GENERALS_PATH", missing)).Get);

        Assert.Empty(locator.FindInstallations(GeneralsDefinition.Instance));
    }

    [Fact]
    public void FindInstallations_VariableUnset_ReturnsNothing()
    {
        var locator = new EnvironmentInstallationLocator(new EnvironmentRecorder().Get);

        Assert.Empty(locator.FindInstallations(GeneralsDefinition.Instance));
    }

    [Fact]
    public void FindInstallations_ZeroHourWithValidBase_ReturnsInstallationWithBasePath()
    {
        var zeroHourRoot = CreateRoot("zh", "Generals.exe", "INIZH.big");
        var baseRoot = CreateRoot("base", "Generals.exe", "INI.big");
        var locator = new EnvironmentInstallationLocator(new EnvironmentRecorder(
            ("CNC_GENERALS_ZH_PATH", zeroHourRoot),
            ("CNC_GENERALS_PATH", baseRoot)).Get);

        var installation = Assert.Single(locator.FindInstallations(GeneralsZeroHourDefinition.Instance));

        Assert.Equal(zeroHourRoot, installation.Path);
        Assert.NotNull(installation.BaseGame);
        Assert.Equal(baseRoot, installation.BaseGame!.Path);
    }

    [Fact]
    public void FindInstallations_ZeroHourWithValidRootButBaseUnset_ReturnsNothingWithoutThrowing()
    {
        var zeroHourRoot = CreateRoot("zh", "Generals.exe", "INIZH.big");
        var locator = new EnvironmentInstallationLocator(new EnvironmentRecorder(("CNC_GENERALS_ZH_PATH", zeroHourRoot)).Get);

        Assert.Empty(locator.FindInstallations(GeneralsZeroHourDefinition.Instance));
    }

    [Fact]
    public void FindInstallationPaths_ExistingDirectoryThatFailsProbe_ReturnsRawValue()
    {
        var root = CreateRoot("no-files");
        var locator = new EnvironmentInstallationLocator(new EnvironmentRecorder(("CNC_GENERALS_PATH", root)).Get);

        Assert.Equal(new[] { root }, locator.FindInstallationPaths(GeneralsDefinition.Instance));
    }

    [Fact]
    public void FindAllInstallations_LocatorsReportSamePathWithTrailingSeparator_ReturnsOneInstallation()
    {
        var root = CreateRoot("dedupe", "Generals.exe", "INI.big");
        var locators = new IInstallationLocator[]
        {
            new FixedPathLocator(root),
            new FixedPathLocator(root + Path.DirectorySeparatorChar),
        };

        var installation = Assert.Single(InstallationLocators.FindAllInstallations(GeneralsDefinition.Instance, locators));

        Assert.Equal(root, installation.Path);
    }

    [Fact]
    public void FindAllInstallations_DifferentPaths_ReturnsBothInFirstSeenOrder()
    {
        var first = CreateRoot("first");
        var second = CreateRoot("second");
        var locators = new IInstallationLocator[]
        {
            new FixedPathLocator(first),
            new FixedPathLocator(second, first),
        };

        var paths = InstallationLocators.FindAllInstallations(GeneralsDefinition.Instance, locators)
            .Select(installation => installation.Path)
            .ToList();

        Assert.Equal(new[] { first, second }, paths);
    }

    [Fact]
    public void GameInstallation_FromFactory_HasNoPathOrBaseAndCreatesFileSystemPerCall()
    {
        var created = new List<DiskFileSystem>();
        var installation = new GameInstallation(GeneralsDefinition.Instance, () =>
        {
            var fileSystem = new DiskFileSystem(_root);
            created.Add(fileSystem);
            return fileSystem;
        });

        Assert.Null(installation.Path);
        Assert.Null(installation.BaseGame);

        var first = installation.CreateFileSystem();
        var second = installation.CreateFileSystem();

        Assert.Equal(2, created.Count);
        Assert.Same(created[0], first);
        Assert.Same(created[1], second);
    }

    [Fact]
    public void GameInstallation_FromPath_CreateFileSystemResolvesLooseFile()
    {
        File.WriteAllText(Path.Combine(_root, "loose.txt"), "x");
        var installation = new GameInstallation(GeneralsDefinition.Instance, _root);

        Assert.Equal(_root, installation.Path);

        using var fileSystem = installation.CreateFileSystem();

        Assert.NotNull(fileSystem.GetFile("loose.txt"));
    }

    private sealed class EnvironmentRecorder(params (string Name, string Value)[] values)
    {
        private readonly Dictionary<string, string> _values = values.ToDictionary(v => v.Name, v => v.Value);

        public List<string> Requested { get; } = [];

        public string? Get(string name)
        {
            Requested.Add(name);
            return _values.TryGetValue(name, out var value) ? value : null;
        }
    }

    private sealed class FixedPathLocator(params string[] paths) : IInstallationLocator
    {
        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
        {
            return paths.Select(path => new GameInstallation(game, path));
        }

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
        {
            return paths;
        }
    }
}
