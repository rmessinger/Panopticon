using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.Sav2Json;
using Xunit;

namespace Panopticon.Tests.Tools.Sav2Json;

/// <summary>
/// Sav2Json install resolution through the shared tool content resolver. Discovery and the environment are injected,
/// so the tests never read or write the real environment or the machine's installs.
/// </summary>
public sealed class Sav2JsonInstallationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Sav2JsonInstallationTests_" + Guid.NewGuid());

    public Sav2JsonInstallationTests()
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
    public void Resolve_ExplicitValidGamePath_WinsOverEnvironment()
    {
        var explicitInstall = GeneralsRoot("explicit");
        var envInstall = GeneralsRoot("env");

        var result = Program.ResolveInstallation(
            SageGame.CncGenerals,
            explicitInstall,
            Discovery(values: ("CNC_GENERALS_PATH", envInstall)));

        Assert.True(result.Succeeded);
        Assert.Equal(explicitInstall, result.Resolution!.RulesHostInstallation!.Path);
    }

    [Fact]
    public void Resolve_EnvironmentOnly_ResolvesEnvironmentInstall()
    {
        var envInstall = GeneralsRoot("env-only");

        var result = Program.ResolveInstallation(
            SageGame.CncGenerals,
            gamePath: null,
            Discovery(values: ("CNC_GENERALS_PATH", envInstall)));

        Assert.True(result.Succeeded);
        Assert.Equal(envInstall, result.Resolution!.RulesHostInstallation!.Path);
    }

    [Fact]
    public void Resolve_SingleAutoDiscoveredInstall_Resolves()
    {
        var found = GeneralsRoot("single-auto");

        var result = Program.ResolveInstallation(
            SageGame.CncGenerals,
            gamePath: null,
            Discovery(locators: [new FixedGeneralsLocator(found)]));

        Assert.True(result.Succeeded);
        Assert.Equal(found, result.Resolution!.RulesHostInstallation!.Path);
    }

    [Fact]
    public void Resolve_ExplicitInvalidPath_FailsWithoutFallingBackToValidEnvironment()
    {
        var envInstall = GeneralsRoot("fallback-env");
        var invalid = CreateRoot("explicit-invalid");

        var result = Program.ResolveInstallation(
            SageGame.CncGenerals,
            invalid,
            Discovery(values: ("CNC_GENERALS_PATH", envInstall)));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution!.RulesHostInstallation);
        Assert.Contains(invalid, Text(result));
    }

    [Fact]
    public void Resolve_NothingConfigured_FailsNamingTheEnvironmentVariable()
    {
        var result = Program.ResolveInstallation(SageGame.CncGenerals, gamePath: null, Discovery());

        Assert.False(result.Succeeded);
        Assert.Contains("CNC_GENERALS_PATH", Text(result));
    }

    [Fact]
    public void Resolve_TwoAutoDiscoveredInstalls_IsAmbiguousAndListsBoth()
    {
        var one = GeneralsRoot("ambiguous-one");
        var two = GeneralsRoot("ambiguous-two");

        var result = Program.ResolveInstallation(
            SageGame.CncGenerals,
            gamePath: null,
            Discovery(locators: [new FixedGeneralsLocator(one, two)]));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution!.RulesHostInstallation);
        Assert.Contains(one, Text(result));
        Assert.Contains(two, Text(result));
    }

    [Fact]
    public void Resolve_ZeroHourWithoutBase_ReportsTheMissingBase()
    {
        var zeroHour = CreateRoot("zh-no-base", "generals.exe", "INI.big", "INIZH.big");

        var result = Program.ResolveInstallation(SageGame.CncGeneralsZeroHour, zeroHour, Discovery());

        Assert.False(result.Succeeded);
        Assert.Contains("needs its base game", Text(result));
        Assert.Contains("('generals')", Text(result));
    }

    [Fact]
    public void Resolve_UnsupportedGame_ReturnsTheResolverMessageInsteadOfThrowing()
    {
        var result = Program.ResolveInstallation(SageGame.Cnc3, gamePath: null, Discovery());

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution);
        Assert.Contains("CncGenerals", Text(result));
    }

    [Fact]
    public void Run_ExplicitInvalidPath_ExitsNonZeroWithoutWritingJson()
    {
        var savePath = Path.Combine(_root, "save.sav");
        File.WriteAllBytes(savePath, [0x00, 0x01, 0x02, 0x03]);
        var invalid = CreateRoot("run-invalid");
        using var errorOut = new StringWriter();

        var exitCode = Program.Run(
            new Program.Options { SageGame = SageGame.CncGenerals, SaveFilePath = savePath, GamePath = invalid },
            errorOut,
            Discovery());

        Assert.Equal(1, exitCode);
        Assert.Contains(invalid, errorOut.ToString());
        Assert.False(File.Exists(Path.ChangeExtension(savePath, ".json")));
    }

    [Fact]
    public void Run_MissingSaveFile_ExitsNonZeroNamingThePath()
    {
        var savePath = Path.Combine(_root, "absent.sav");
        using var errorOut = new StringWriter();

        var exitCode = Program.Run(
            new Program.Options { SageGame = SageGame.CncGenerals, SaveFilePath = savePath },
            errorOut,
            Discovery());

        Assert.Equal(1, exitCode);
        Assert.Contains(savePath, errorOut.ToString());
        Assert.False(File.Exists(Path.ChangeExtension(savePath, ".json")));
    }

    private static InstallationDiscovery Discovery(
        IEnumerable<IInstallationLocator>? locators = null,
        params (string Name, string Value)[] values)
    {
        var environment = values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal);
        return new InstallationDiscovery(
            ContentProviderCatalog.All,
            locators ?? Array.Empty<IInstallationLocator>(),
            name => environment.TryGetValue(name, out var value) ? value : null);
    }

    private static string Text(ToolContentResult result)
    {
        return string.Join("\n", result.Errors);
    }

    private string GeneralsRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INI.big");
    }

    private string CreateRoot(string name, params string[] files)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        foreach (var file in files)
        {
            var full = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.Create(full).Dispose();
        }

        return root;
    }

    // Reports the given Generals roots as candidate paths, so auto-discovery sees the installs named.
    private sealed class FixedGeneralsLocator : IInstallationLocator
    {
        private readonly string[] _paths;

        public FixedGeneralsLocator(params string[] paths)
        {
            _paths = paths;
        }

        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
        {
            return Array.Empty<GameInstallation>();
        }

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
        {
            return game.Game == SageGame.CncGenerals ? _paths : Array.Empty<string>();
        }
    }
}
