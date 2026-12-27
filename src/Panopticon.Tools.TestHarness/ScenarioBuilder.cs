using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.ReplaySketch.Model;
using Panopticon.Tools.ReplaySketch.Services;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Constructs the objects a TestHarness run needs before any game loop starts: resolving the
/// run's content, loading/exporting a replay scenario, and building the Unit Validation Ground's
/// spawn plan. Pure construction — no game loop, no rendering. Failures are reported via
/// <see cref="ITestHarnessReporter.Error"/> and signalled with a <see langword="null"/> return so
/// callers can decide how to exit.
/// </summary>
public static class ScenarioBuilder
{
    /// <summary>
    /// Option names the resolver names in its corrective actions: the <see cref="TestHarnessConfig"/>
    /// keys, since the harness configures content through the config file rather than flags.
    /// </summary>
    private static readonly SelectionOptionNames OptionNames = new(
        "GamePath",
        "BaseGamePath",
        "MapSource",
        "ModelSources",
        ListSourcesOption: null);

    /// <summary>
    /// Resolves the run's content through <see cref="ToolContentResolver"/>. Returns the
    /// <see cref="ContentResolution"/> whose <see cref="ContentResolution.RulesHostInstallation"/>
    /// hosts the run, or <see langword="null"/> (having reported the failure) if resolution failed.
    /// </summary>
    /// <param name="consumerName">The consuming scenario's name, or "B4a consumer proof".</param>
    /// <param name="needsInstalledGenerals">Whether the consumer loads Generals content.</param>
    /// <param name="discovery">Injected for tests; null discovers from the process environment.</param>
    public static ContentResolution? ResolveContent(
        TestHarnessConfig config,
        string consumerName,
        bool needsInstalledGenerals,
        ITestHarnessReporter reporter,
        string configFileName,
        InstallationDiscovery? discovery = null)
    {
        if (TryRejectSourceOverrides(config, consumerName, reporter))
        {
            return null;
        }

        var request = BuildRequest(config, consumerName, needsInstalledGenerals, reporter, configFileName);
        var result = new ToolContentResolver(
            discovery ?? InstallationDiscovery.CreateDefault(ContentProviderCatalog.All),
            OptionNames).Resolve(request);
        if (!result.Succeeded)
        {
            reporter.Error($"{consumerName} could not resolve its game content.");
            foreach (var error in result.Errors)
            {
                reporter.Error(error);
            }

            return null;
        }

        return result.Resolution;
    }

    private static bool TryRejectSourceOverrides(TestHarnessConfig config, string consumerName, ITestHarnessReporter reporter)
    {
        // Built-in scenarios and the B4a proof load their own content; a later map-run command
        // will consume these settings instead.
        var overridden = new List<string>();
        if (!string.IsNullOrWhiteSpace(config.MapSource))
        {
            overridden.Add(nameof(TestHarnessConfig.MapSource));
        }

        if (config.ModelSources is { Length: > 0 } sources && sources.Any(source => !string.IsNullOrWhiteSpace(source)))
        {
            overridden.Add(nameof(TestHarnessConfig.ModelSources));
        }

        if (overridden.Count == 0)
        {
            return false;
        }

        reporter.Error($"{string.Join(" and ", overridden)} do not apply to scenario '{consumerName}'; remove them.");
        return true;
    }

    private static ToolContentRequest BuildRequest(
        TestHarnessConfig config,
        string consumerName,
        bool needsInstalledGenerals,
        ITestHarnessReporter reporter,
        string configFileName)
    {
        if (config.Game is { } configuredGame)
        {
            return new ToolContentRequest(configuredGame, config.GamePath, config.BaseGamePath);
        }

        if (!needsInstalledGenerals)
        {
            // The engine host supplies everything these scenarios load, so no installation is probed.
            return new ToolContentRequest();
        }

        reporter.Info(
            $"{consumerName}: no Game configured in {configFileName}; applying the LegacyDefaultGame rule and hosting on {ScenarioContentRequirements.LegacyDefaultGame}.");
        return new ToolContentRequest(ScenarioContentRequirements.LegacyDefaultGame, config.GamePath, config.BaseGamePath);
    }

    /// <summary>
    /// Loads the configured scenario (built-in or from <see cref="TestHarnessConfig.ScenarioPath"/>),
    /// resolves its map, and exports it to a temporary <c>.rep</c> file. Returns
    /// <see langword="null"/> (having reported the failure) if the scenario fails to load or export.
    /// </summary>
    public static ReplayRunPlan? BuildReplayRun(GameInstallation installation, TestHarnessConfig config, ITestHarnessReporter reporter)
    {
        var scenario = LoadScenario(config.Scenario, config.ScenarioPath, reporter);
        if (scenario == null)
        {
            return null;
        }

        var map = MapMetadataService.Load(installation, scenario.MapPath);
        var replayPath = Path.Combine(Path.GetTempPath(), $"panopticon_scenario_{Guid.NewGuid()}.rep");
        var resultsPath = Path.ChangeExtension(replayPath, null) + ".results.txt";

        reporter.Info($"Exporting scenario to {replayPath} ...");
        var exportError = ReplayExporter.Export(scenario, map, replayPath, out var deferredActions);
        if (exportError != null)
        {
            reporter.Error($"Export failed: {exportError}");
            return null;
        }

        return new ReplayRunPlan(replayPath, resultsPath, deferredActions);
    }

    /// <summary>
    /// Builds the Unit Validation Ground's scenario, spawn plan, and roster player settings.
    /// The installation loads the map metadata used for terrain-aware cluster placement.
    /// </summary>
    public static ValidationGroundRunPlan BuildValidationGroundRun(TestHarnessConfig config, GameInstallation? installation = null, ITestHarnessReporter? reporter = null)
    {
        // The standard formation/scenario lives in the checked-in
        // Profiles/unit-validation-ground-scenario.json (loaded via Standard()), not in source. A
        // custom ValidationGroundScenarioPath overrides it (e.g. a layout hand-edited in the
        // ReplaySketch map editor). The MapPath/SettleFrames/Seed knobs remain run-level overrides
        // on top of whichever file was loaded.
        var scenario = !string.IsNullOrEmpty(config.ValidationGroundScenarioPath)
            ? ValidationGroundScenarioStore.Load(config.ValidationGroundScenarioPath)
            : ValidationGroundScenarioStore.Standard();

        // The hosting installation is the authority on which game supplies the data; the builder
        // uses it to skip roster entries that game's data does not contain (e.g. Zero Hour-only units).
        var game = installation != null
            ? installation.Game.Game
            : config.Game ?? ScenarioContentRequirements.LegacyDefaultGame;
        scenario.Game = game.ToString();

        if (!string.IsNullOrEmpty(config.ValidationGroundMapPath))
        {
            scenario.MapPath = config.ValidationGroundMapPath;
        }

        scenario.SettleFrames = config.ValidationGroundSettleFrames;
        scenario.Seed = config.ValidationGroundSeed;

        // A loaded scenario may carry an empty map path; fall back to the default rather than
        // failing the run inside the engine.
        if (string.IsNullOrEmpty(scenario.MapPath))
        {
            scenario.MapPath = "maps/Dark Mountain/Dark Mountain.map";
        }

        // Terrain data for cluster placement (flatness scoring); null leaves the builder on
        // layout-only placement.
        MapMetadataService? map = null;
        if (installation != null)
        {
            try
            {
                map = MapMetadataService.Load(installation, scenario.MapPath);
            }
            catch (Exception ex)
            {
                // Cluster placement is best-effort; a metadata failure must not sink the run.
                reporter?.Info($"Map metadata unavailable ({ex.Message}); falling back to layout-only placement.");
            }
        }

        var plan = ValidationGroundBuilder.Build(scenario, map);

        // Three competitive slots (USA/China/GLA) become player indices 2/3/4 after neutral/civilian.
        // SideName uses the Faction-prefixed PlayerTemplate name, matching every other call site;
        // the skirmish-AI script path resolves PlayerTemplates by this name (SidesListUtility).
        var playerSettings = new Logic.PlayerSetting[]
        {
            new(0, "FactionAmerica", new Mathematics.ColorRgb(255, 0, 0), 0, Logic.PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new Mathematics.ColorRgb(0, 255, 0), 0, Logic.PlayerOwner.EasyAi, "China"),
            new(2, "FactionGLA", new Mathematics.ColorRgb(0, 0, 255), 0, Logic.PlayerOwner.EasyAi, "GLA"),
        };

        return new ValidationGroundRunPlan(scenario, plan, playerSettings);
    }

    private static ReplayScenario? LoadScenario(BuiltInScenario builtInScenario, string? path, ITestHarnessReporter reporter)
    {
        if (path == null)
        {
            return builtInScenario switch
            {
                BuiltInScenario.AlpineAssaultUSAvGLA => ReplayScenarioFactory.CreateAlpineAssaultUSAvGLA(),
                BuiltInScenario.AlpineAssaultUSAvGLAFullBuild => ReplayScenarioFactory.CreateAlpineAssaultUSAvGLAFullBuild(),
                _ => throw new ArgumentOutOfRangeException(nameof(builtInScenario), builtInScenario, "Unsupported built-in scenario."),
            };
        }

        var json = File.ReadAllText(path);
        var scenario = JsonSerializer.Deserialize<ReplayScenario>(json,
            new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip });

        if (scenario == null)
        {
            reporter.Error($"Failed to deserialize scenario from '{path}'.");
            return null;
        }

        return scenario;
    }
}
