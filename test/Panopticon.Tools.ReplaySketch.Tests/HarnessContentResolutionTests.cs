using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.ReplaySketch.Model;
using Panopticon.Tools.TestHarness;
using Xunit;

namespace Panopticon.Tests.Tools.ReplaySketch;

/// <summary>
/// ScenarioBuilder.ResolveContent contract over fake install roots: a fake environment function
/// replaces the process environment, so no real installation is needed and CNC_GENERALS_PATH and
/// the current directory are never touched.
/// </summary>
public sealed class HarnessContentResolutionTests : IDisposable
{
    private const string LegacyRule = "LegacyDefaultGame";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "HarnessContentResolutionTests_" + Guid.NewGuid().ToString("N"));
    private readonly RecordingReporter _reporter = new();

    public HarnessContentResolutionTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    // H1: the shipped old-shape config and a config without Game resolve a stock scenario to the
    // same installation from the environment; only the missing-Game one logs the legacy rule.
    [Fact]
    public void OldShapeConfig_AndConfigWithoutGame_ResolveTheSameInstallation_LegacyRuleLoggedOnce()
    {
        var generals = GeneralsRoot("h1-env");
        var discovery = Discovery(("CNC_GENERALS_PATH", generals));

        var withGame = System.Text.Json.JsonSerializer.Deserialize<TestHarnessConfig>(
            """{"Game":"CncGenerals","GamePath":null}""", Program.JsonOptions);
        var withoutGame = System.Text.Json.JsonSerializer.Deserialize<TestHarnessConfig>(
            """{"Scenario":"EngagementCapture"}""", Program.JsonOptions);

        var first = Resolve(withGame!, BuiltInScenario.EngagementCapture, discovery);
        var firstInfos = _reporter.Infos.ToArray();
        _reporter.Infos.Clear();
        var second = Resolve(withoutGame!, BuiltInScenario.EngagementCapture, discovery);
        var secondInfos = _reporter.Infos.ToArray();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(generals, first!.RulesHostInstallation!.Path);
        Assert.Equal(generals, second!.RulesHostInstallation!.Path);
        Assert.DoesNotContain(firstInfos, text => text.Contains(LegacyRule, StringComparison.Ordinal));
        Assert.Equal(1, secondInfos.Count(text => text.Contains(LegacyRule, StringComparison.Ordinal)));
    }

    // H2: an explicit valid GamePath wins over the environment; an invalid one fails even with a
    // valid environment install, and the errors name the scenario and the GamePath setting.
    [Fact]
    public void ExplicitGamePath_WinsOverEnvironment_AndInvalidPathFailsNamingScenarioAndSetting()
    {
        var fromEnvironment = GeneralsRoot("h2-env");
        var explicitRoot = GeneralsRoot("h2-explicit");
        var discovery = Discovery(("CNC_GENERALS_PATH", fromEnvironment));

        var valid = Resolve(
            new TestHarnessConfig { Game = SageGame.CncGenerals, GamePath = explicitRoot },
            BuiltInScenario.EngagementCapture,
            discovery);
        Assert.NotNull(valid);
        Assert.Equal(explicitRoot, valid!.RulesHostInstallation!.Path);

        _reporter.Errors.Clear();
        var invalid = Resolve(
            new TestHarnessConfig { Game = SageGame.CncGenerals, GamePath = Path.Combine(_root, "h2-invalid") },
            BuiltInScenario.EngagementCapture,
            discovery);
        Assert.Null(invalid);
        var text = string.Join("\n", _reporter.Errors);
        Assert.Contains(nameof(BuiltInScenario.EngagementCapture), text, StringComparison.Ordinal);
        Assert.Contains("GamePath", text, StringComparison.Ordinal);
    }

    // H3: an engine-host consumer with no Game resolves the engine provider with no environment
    // value; an explicit Game hosts it on that title.
    [Fact]
    public void EngineHostConsumer_WithoutGame_ResolvesPanopticon_WithGame_ResolvesTheTitle()
    {
        var engine = Resolve(new TestHarnessConfig(), BuiltInScenario.GltfRuntimeProof, Discovery());
        Assert.NotNull(engine);
        Assert.Equal("panopticon", engine!.RulesHostProvider!.Source.Id);
        Assert.Null(engine.RulesHostInstallation!.Path);

        var generals = GeneralsRoot("h3-env");
        var titled = Resolve(
            new TestHarnessConfig { Game = SageGame.CncGenerals },
            BuiltInScenario.GltfRuntimeProof,
            Discovery(("CNC_GENERALS_PATH", generals)));
        Assert.NotNull(titled);
        Assert.Equal("generals", titled!.RulesHostProvider!.Source.Id);
        Assert.Equal(generals, titled.RulesHostInstallation!.Path);
    }

    // H4: a stock scenario with no installation available fails, naming the scenario, the
    // provider, and the corrective environment variable.
    [Fact]
    public void StockScenario_WithoutInstallation_FailsNamingScenarioProviderAndVariable()
    {
        var failed = Resolve(new TestHarnessConfig(), BuiltInScenario.EngagementCapture, Discovery());

        Assert.Null(failed);
        var text = string.Join("\n", _reporter.Errors);
        Assert.Contains(nameof(BuiltInScenario.EngagementCapture), text, StringComparison.Ordinal);
        Assert.Contains("'generals'", text, StringComparison.Ordinal);
        Assert.Contains("CNC_GENERALS_PATH", text, StringComparison.Ordinal);
    }

    // H5: Zero Hour keeps its base game from the environment; a missing base fails.
    [Fact]
    public void ZeroHour_KeepsItsBaseGame_AndMissingBaseFails()
    {
        var generals = GeneralsRoot("h5-generals");
        var zeroHour = ZeroHourRoot("h5-zh");

        var withBase = Resolve(
            new TestHarnessConfig { Game = SageGame.CncGeneralsZeroHour, GamePath = zeroHour },
            BuiltInScenario.EngagementCapture,
            Discovery(("CNC_GENERALS_PATH", generals)));
        Assert.NotNull(withBase);
        Assert.Equal(zeroHour, withBase!.RulesHostInstallation!.Path);
        Assert.Equal(generals, withBase.RulesHostInstallation.BaseGame!.Path);

        var baseMissing = Resolve(
            new TestHarnessConfig { Game = SageGame.CncGeneralsZeroHour, GamePath = zeroHour },
            BuiltInScenario.EngagementCapture,
            Discovery());
        Assert.Null(baseMissing);
    }

    // H6: MapSource or ModelSources on a built-in scenario is an error naming the scenario.
    [Fact]
    public void MapSourceOrModelSources_OnBuiltInScenario_IsRejected()
    {
        var generals = GeneralsRoot("h6-env");
        var discovery = Discovery(("CNC_GENERALS_PATH", generals));

        var mapSource = Resolve(
            new TestHarnessConfig { MapSource = "generals" },
            BuiltInScenario.EngagementCapture,
            discovery);
        var modelSources = Resolve(
            new TestHarnessConfig { ModelSources = ["generals"] },
            BuiltInScenario.EngagementCapture,
            discovery);

        Assert.Null(mapSource);
        Assert.Null(modelSources);
        Assert.Contains(_reporter.Errors, text => text.Contains("MapSource", StringComparison.Ordinal) && text.Contains(nameof(BuiltInScenario.EngagementCapture), StringComparison.Ordinal));
        Assert.Contains(_reporter.Errors, text => text.Contains("ModelSources", StringComparison.Ordinal) && text.Contains(nameof(BuiltInScenario.EngagementCapture), StringComparison.Ordinal));
    }

    // H7: switching title -> engine host -> title in one process keeps the installation path and
    // leaves the environment and current directory alone.
    [Fact]
    public void SwitchingTitleEngineHostTitle_InOneProcess_KeepsPathAndEnvironment()
    {
        var generals = GeneralsRoot("h7-env");
        var discovery = Discovery(("CNC_GENERALS_PATH", generals));
        var environmentBefore = Environment.GetEnvironmentVariable("CNC_GENERALS_PATH");
        var directoryBefore = Directory.GetCurrentDirectory();

        var title = Resolve(new TestHarnessConfig(), BuiltInScenario.EngagementCapture, discovery);
        var engine = Resolve(new TestHarnessConfig(), BuiltInScenario.GltfRuntimeProof, discovery);
        var titleAgain = Resolve(new TestHarnessConfig(), BuiltInScenario.EngagementCapture, discovery);

        Assert.NotNull(title);
        Assert.NotNull(engine);
        Assert.NotNull(titleAgain);
        Assert.Equal("panopticon", engine!.RulesHostProvider!.Source.Id);
        Assert.Equal(title!.RulesHostInstallation!.Path, titleAgain!.RulesHostInstallation!.Path);
        Assert.Equal(environmentBefore, Environment.GetEnvironmentVariable("CNC_GENERALS_PATH"));
        Assert.Equal(directoryBefore, Directory.GetCurrentDirectory());
    }

    // H8: every catalog summary states its requirement, and only the two rendering proofs are
    // engine-host, matching ScenarioContentRequirements.
    [Fact]
    public void CatalogSummaries_StateTheirRequirement_EngineHostProofsOnly()
    {
        const string installedSuffix = " Requires an installed Generals title.";
        const string engineHostSuffix = " Runs on the engine host; no installation needed.";
        var catalog = HarnessScenarioCatalog.Build();
        var engineHostIds = new List<string>();

        foreach (var scenario in catalog.Scenarios)
        {
            var endsEngineHost = scenario.Summary.EndsWith(engineHostSuffix, StringComparison.Ordinal);
            Assert.True(
                endsEngineHost || scenario.Summary.EndsWith(installedSuffix, StringComparison.Ordinal),
                $"Catalog summary of {scenario.Id} does not state its content requirement: '{scenario.Summary}'");
            if (endsEngineHost)
            {
                engineHostIds.Add(scenario.Id);
            }

            Assert.Equal(
                engineHostIds.Contains(scenario.Id),
                ScenarioContentRequirements.RunsOnEngineHost(Enum.Parse<BuiltInScenario>(scenario.Id)));
        }

        Assert.Equal(["GltfRuntimeProof", "PbrMaterialProof"], engineHostIds.Order(StringComparer.Ordinal).ToArray());
    }

    private ContentResolution? Resolve(TestHarnessConfig config, BuiltInScenario scenario, InstallationDiscovery discovery)
    {
        return ScenarioBuilder.ResolveContent(
            config,
            scenario.ToString(),
            ScenarioContentRequirements.RequiresInstalledGenerals(scenario),
            _reporter,
            "TestHarness.json",
            discovery);
    }

    private static InstallationDiscovery Discovery(params (string Name, string Value)[] values)
    {
        var environment = values.ToDictionary(entry => entry.Name, entry => entry.Value, StringComparer.Ordinal);
        return new InstallationDiscovery(
            ContentProviderCatalog.All,
            Array.Empty<IInstallationLocator>(),
            name => environment.TryGetValue(name, out var value) ? value : null);
    }

    private string GeneralsRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INI.big");
    }

    private string ZeroHourRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INI.big", "INIZH.big");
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

    private sealed class RecordingReporter : ITestHarnessReporter
    {
        public List<string> Infos { get; } = [];

        public List<string> Errors { get; } = [];

        public void Error(string message)
        {
            Errors.Add(message);
        }

        public void Info(string message)
        {
            Infos.Add(message);
        }

        public void ActionDispatched(ActionType actionType, string? playerName, uint frame)
        {
        }

        public void ActionCompleted(ActionType actionType, string? playerName, uint frame)
        {
        }

        public void MatchOutcomeDecided(Panopticon.Logic.OutcomeStatus status, Panopticon.Logic.OutcomeReason reason, string? winnerName, uint frame)
        {
        }
    }
}
