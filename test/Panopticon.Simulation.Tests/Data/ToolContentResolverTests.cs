using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests.Data;

public sealed class ToolContentResolverTests : IDisposable
{
    private static readonly SelectionOptionNames ToolOptionNames = new("--gamepath", "--basegamepath", "--map-source", "--model-source", "--list-sources");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ToolContentResolverTests_" + Guid.NewGuid());

    public ToolContentResolverTests()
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
    public void Resolve_EmptyRequest_ResolvesToEngineHost()
    {
        var result = Resolve(Discovery(), new ToolContentRequest());

        Assert.True(result.Succeeded);
        Assert.Empty(result.Errors);
        Assert.Equal("panopticon", result.Resolution!.RulesHostProvider!.Source.Id);
    }

    [Fact]
    public void Resolve_GameWithValidExplicitPath_UsesThatPath()
    {
        var generals = GeneralsRoot("explicit-valid");

        var result = Resolve(Discovery(), new ToolContentRequest(Game: SageGame.CncGenerals, GamePath: generals));

        Assert.True(result.Succeeded);
        Assert.Equal(generals, result.Resolution!.RulesHostInstallation!.Path);
    }

    [Fact]
    public void Resolve_GameWithInvalidExplicitPath_FailsEvenWhenEnvironmentNamesAValidInstall()
    {
        var valid = GeneralsRoot("env-valid");
        var invalid = CreateRoot("explicit-invalid");

        var result = Resolve(Discovery(values: ("CNC_GENERALS_PATH", valid)), new ToolContentRequest(Game: SageGame.CncGenerals, GamePath: invalid));

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Resolution);
        Assert.Null(result.Resolution.RulesHostInstallation);
        Assert.Contains(invalid, Text(result));
    }

    [Fact]
    public void Resolve_ZeroHourWithBaseFromEnvironment_SetsTheBaseInstallation()
    {
        var zeroHour = CreateRoot("zh-base-env", "generals.exe", "INI.big", "INIZH.big");
        var generals = GeneralsRoot("zh-base-env-generals");

        var result = Resolve(
            Discovery(values: ("CNC_GENERALS_PATH", generals)),
            new ToolContentRequest(Game: SageGame.CncGeneralsZeroHour, GamePath: zeroHour));

        Assert.True(result.Succeeded);
        Assert.Equal(generals, result.Resolution!.RulesHostInstallation!.BaseGame!.Path);
    }

    [Fact]
    public void Resolve_ZeroHourWithoutBase_ErrorNamesTheBaseAndCorrectiveAction()
    {
        var zeroHour = CreateRoot("zh-base-missing", "generals.exe", "INI.big", "INIZH.big");

        var result = Resolve(Discovery(), new ToolContentRequest(Game: SageGame.CncGeneralsZeroHour, GamePath: zeroHour));

        Assert.False(result.Succeeded);
        var text = Text(result);
        Assert.Contains("'generals'", text);
        Assert.Contains("CNC_GENERALS_PATH", text);
        Assert.Contains("--basegamepath", text);
    }

    [Fact]
    public void Resolve_TwoAutoDiscoveredRoots_ReportsAmbiguityListingBoth()
    {
        var one = GeneralsRoot("locator-one");
        var two = GeneralsRoot("locator-two");
        var discovery = Discovery(locators: [new FixedGeneralsLocator(one, two)]);

        var result = Resolve(discovery, new ToolContentRequest(Game: SageGame.CncGenerals));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution!.RulesHostInstallation);
        var text = Text(result);
        Assert.Contains(one, text);
        Assert.Contains(two, text);
    }

    [Fact]
    public void Resolve_UnknownMapId_ReportsUnknownProvider()
    {
        var result = Resolve(Discovery(), new ToolContentRequest(MapSource: "nosuch"));

        Assert.False(result.Succeeded);
        Assert.Contains("'nosuch'", Text(result));
    }

    [Fact]
    public void Resolve_UnknownModelId_ReportsUnknownProvider()
    {
        var result = Resolve(Discovery(), new ToolContentRequest(ModelSources: ["nosuch"]));

        Assert.False(result.Succeeded);
        Assert.Contains("'nosuch'", Text(result));
    }

    [Fact]
    public void Resolve_InlineMapValid_HostsOnEngineAndUsesTheDeclaredProvider()
    {
        var map = MapRoot("inline-valid");

        var result = Resolve(Discovery(), new ToolContentRequest(MapSource: "pack=" + map));

        Assert.True(result.Succeeded);
        Assert.Equal("panopticon", result.Resolution!.RulesHostProvider!.Source.Id);
        Assert.Equal("pack", result.Resolution.MapProvider!.Provider.Source.Id);
        Assert.Equal(map, result.Resolution.MapProvider.Path);
    }

    [Fact]
    public void Resolve_InlineMapMissingDirectory_ReturnsUsageError()
    {
        var result = Resolve(Discovery(), new ToolContentRequest(MapSource: "pack=" + Path.Combine(_root, "no-such-root")));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution);
        Assert.Contains("does not exist", Text(result));
    }

    [Fact]
    public void Resolve_InlineMapIdCollidingWithCatalog_ReturnsUsageError()
    {
        var map = MapRoot("inline-collision");

        var result = Resolve(Discovery(), new ToolContentRequest(MapSource: "generals=" + map));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution);
        Assert.Contains("already a content provider id", Text(result));
    }

    [Fact]
    public void Resolve_InlineMapWithGamePathAndNoGame_ReturnsUsageError()
    {
        var map = MapRoot("inline-gamepath");
        var generals = GeneralsRoot("inline-gamepath-generals");

        var result = Resolve(Discovery(), new ToolContentRequest(MapSource: "pack=" + map, GamePath: generals));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution);
        Assert.Contains("--gamepath", Text(result));
    }

    [Fact]
    public void Resolve_SwitchingRequestsInOneProcess_KeepsTitlePathAndLeavesEnvironmentAlone()
    {
        var generals = GeneralsRoot("switch-generals");
        var map = MapRoot("switch-map");
        var resolver = new ToolContentResolver(Discovery(values: ("CNC_GENERALS_PATH", generals)), ToolOptionNames);
        var environmentBefore = Environment.GetEnvironmentVariable("CNC_GENERALS_PATH");
        var directoryBefore = Directory.GetCurrentDirectory();

        var first = resolver.Resolve(new ToolContentRequest(Game: SageGame.CncGenerals));
        var engine = resolver.Resolve(new ToolContentRequest());
        var inline = resolver.Resolve(new ToolContentRequest(MapSource: "pack=" + map));
        var third = resolver.Resolve(new ToolContentRequest(Game: SageGame.CncGenerals));
        var afterInline = resolver.Resolve(new ToolContentRequest(MapSource: "pack"));

        Assert.Equal(generals, first.Resolution!.RulesHostInstallation!.Path);
        Assert.Equal("panopticon", engine.Resolution!.RulesHostProvider!.Source.Id);
        Assert.True(inline.Succeeded);
        Assert.Equal(first.Resolution.RulesHostInstallation.Path, third.Resolution!.RulesHostInstallation!.Path);
        Assert.Contains("'pack'", Text(afterInline));
        Assert.Equal(environmentBefore, Environment.GetEnvironmentVariable("CNC_GENERALS_PATH"));
        Assert.Equal(directoryBefore, Directory.GetCurrentDirectory());
    }

    [Fact]
    public void Resolve_GameWithModelSource_KeepsTheTitleAsRulesHostAndAddsTheModel()
    {
        var generals = GeneralsRoot("title-model-generals");
        var ee2 = Ee2Root("title-model-ee2");

        var result = Resolve(
            Discovery(values: [("CNC_GENERALS_PATH", generals), ("EMPIRE_EARTH_II_PATH", ee2)]),
            new ToolContentRequest(Game: SageGame.CncGenerals, ModelSources: ["ee2"]));

        Assert.True(result.Succeeded);
        Assert.Equal("generals", result.Resolution!.RulesHostProvider!.Source.Id);
        Assert.Contains(result.Resolution.ModelProviders, model => model.Provider.Source.Id == "ee2");
    }

    [Fact]
    public void Resolve_GameCnc3_ReturnsUsageErrorInsteadOfThrowing()
    {
        var result = Resolve(Discovery(), new ToolContentRequest(Game: SageGame.Cnc3));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution);
        Assert.Contains("CncGenerals", Text(result));
    }

    [Fact]
    public void Resolve_BlankMapSourceOrModelId_ReturnsUsageErrors()
    {
        var blankMap = Resolve(Discovery(), new ToolContentRequest(MapSource: "  "));
        var blankModel = Resolve(Discovery(), new ToolContentRequest(ModelSources: [""]));

        foreach (var result in new[] { blankMap, blankModel })
        {
            Assert.False(result.Succeeded);
            Assert.Null(result.Resolution);
        }
    }

    [Fact]
    public void Resolve_BaseGamePathWithNoBaseRequiringProvider_ReturnsUsageError()
    {
        var generals = GeneralsRoot("base-not-applicable");

        var result = Resolve(Discovery(), new ToolContentRequest(Game: SageGame.CncGenerals, GamePath: generals, BaseGamePath: generals));

        Assert.False(result.Succeeded);
        Assert.Null(result.Resolution);
        Assert.Contains("--basegamepath", Text(result));
    }

    private static ToolContentResult Resolve(InstallationDiscovery discovery, ToolContentRequest request)
    {
        return new ToolContentResolver(discovery, ToolOptionNames).Resolve(request);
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

    // A map package root: a directory that contains Data/INI.
    private string MapRoot(string name)
    {
        return CreateRoot(name, "Data/INI/flat.ini");
    }

    private string Ee2Root(string name)
    {
        return CreateRoot(name, "zips/graphics.zip");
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

    // Reports the given Generals roots as its candidate paths, so auto-discovery sees several installs.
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
