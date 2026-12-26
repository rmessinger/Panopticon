using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Mods.BuiltIn;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// <c>--run-map</c> command: runs one independent map headless on content resolved through
/// <see cref="ToolContentResolver"/>, ticks a fixed number of frames with no input, optionally
/// captures one PNG with the camera the map start placed, and writes a
/// <see cref="MapRunResult"/> JSON to stdout and to <c>--output</c>.
/// </summary>
internal static class MapRunCommand
{
    internal const int ExitOk = 0;
    internal const int ExitFailure = 1;
    internal const int ExitLogicStalled = 5;

    private const string Usage =
        "Usage: --run-map <map path or package directory> --map-source <id>=<directory>|<provider id> " +
        "[--model-source <id>]... [--game <SageGame>] [--game-path <dir>] [--base-game-path <dir>] " +
        "[--frames <n>] [--capture <png>] [--output <result.json>] [--config <path>]";

    private const string ConfigFileNameOption = "--config";

    private static readonly JsonSerializerOptions ResultJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>
    /// Parses and runs the command. <paramref name="discovery"/> is injected for tests; null
    /// discovers from the process environment. Returned values are process exit codes.
    /// </summary>
    internal static int Run(string[] args, ITestHarnessReporter reporter, InstallationDiscovery? discovery = null)
    {
        if (!TryParse(args, reporter, out var options))
        {
            return ExitFailure;
        }

        if (options.ConfigPath is { } configPath)
        {
            if (!ApplyConfig(configPath, options, reporter))
            {
                return ExitFailure;
            }
        }

        if (string.IsNullOrWhiteSpace(options.Map))
        {
            reporter.Error("Missing required --run-map <map path or package directory>.");
            reporter.Error(Usage);
            return ExitFailure;
        }

        if (string.IsNullOrWhiteSpace(options.MapSource))
        {
            reporter.Error("Missing required --map-source <id>=<directory>|<provider id>; a map source names where the map's content comes from.");
            reporter.Error(Usage);
            return ExitFailure;
        }

        var request = new ToolContentRequest(
            Game: options.Game,
            GamePath: Blank(options.GamePath) ? null : options.GamePath,
            BaseGamePath: Blank(options.BaseGamePath) ? null : options.BaseGamePath,
            MapSource: options.MapSource,
            ModelSources: options.ModelSources);
        var optionNames = new SelectionOptionNames("--game-path", "--base-game-path", "--map-source", "--model-source", null);
        var result = new ToolContentResolver(
            discovery ?? InstallationDiscovery.CreateDefault(ContentProviderCatalog.All),
            optionNames).Resolve(request);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                reporter.Error(error);
            }

            return ExitFailure;
        }

        var resolution = result.Resolution!;
        var map = options.Map;
        var mapSourceId = resolution.MapProvider?.Provider.Source.Id
            ?? resolution.RulesHostProvider!.Source.Id;
        var hostResident = resolution.MapProvider is null
            || string.Equals(
                resolution.MapProvider.Provider.Source.Id,
                resolution.RulesHostProvider!.Source.Id,
                StringComparison.OrdinalIgnoreCase);
        var mapOnDisk = File.Exists(map) || Directory.Exists(map);
        if (!mapOnDisk && !hostResident)
        {
            reporter.Error(
                $"Map '{map}' does not exist under map source '{mapSourceId}'; pass an existing .map file or a map package directory (a directory with manifest.json).");
            return ExitFailure;
        }

        return RunMap(map, mapOnDisk, resolution, options, reporter);
    }

    private static int RunMap(string map, bool mapOnDisk, ContentResolution resolution, ParsedOptions options, ITestHarnessReporter reporter)
    {
        Game? game = null;
        try
        {
            game = new Game(
                resolution.RulesHostInstallation!,
                options.Renderer,
                new Configuration { NoAudio = true },
                null);
            game.UseContentResolution(resolution);
            game.LoadModelProviders(resolution.ModelProviders);
            game.StartSinglePlayerGame(map, seed: 1);

            game.EnableFixedLogicTimestep();
            var empty = Array.Empty<InputMessage>();
            var beforeFrame = game.GameLogic.CurrentFrame.Value;
            for (var frame = 0; frame < options.Frames; frame++)
            {
                game.Update(empty);
            }

            var finalFrame = game.GameLogic.CurrentFrame.Value;
            var advanced = (int)(finalFrame - beforeFrame);
            if (advanced != options.Frames)
            {
                reporter.Error($"Logic did not advance the requested {options.Frames} frames; it reached frame {finalFrame} (advanced {advanced}).");
                return ExitLogicStalled;
            }

            string? capturePath = null;
            if (options.CapturePath is { } capture)
            {
                CaptureFrame(game, capture);
                capturePath = Path.GetFullPath(capture);
                reporter.Info($"Captured {capturePath}");
            }

            var resultRecord = new MapRunResult(
                Map: mapOnDisk ? Path.GetFullPath(map) : map,
                RulesHost: resolution.RulesHostProvider!.Source.Id,
                MapSource: resolution.MapProvider?.Provider.Source.Id,
                ModelSources: resolution.ModelProviders.Select(provider => provider.Provider.Source.Id).ToArray(),
                Frames: options.Frames,
                FinalFrame: finalFrame,
                ObjectCount: game.Scene3D!.GameObjects.Objects.Count(),
                Capture: capturePath);
            var json = JsonSerializer.Serialize(resultRecord, ResultJsonOptions);
            if (options.OutputPath is { } output)
            {
                File.WriteAllText(output, json);
                reporter.Info($"Result JSON saved to: {Path.GetFullPath(output)}");
            }

            reporter.Info(json);
            return ExitOk;
        }
        catch (MapImportException exception)
        {
            var mapSourceId = resolution.MapProvider?.Provider.Source.Id
                ?? resolution.RulesHostProvider!.Source.Id;
            reporter.Error($"Map '{map}' failed to load from map source '{mapSourceId}'; no map content was published.");
            foreach (var diagnostic in exception.Diagnostics)
            {
                reporter.Error(diagnostic.ToString());
            }

            return ExitFailure;
        }
        catch (NullReferenceException exception) when (!mapOnDisk)
        {
            // The engine dereferences a null entry for a host-resident map it cannot find; name the map instead of surfacing that null reference.
            var mapSourceId = resolution.MapProvider?.Provider.Source.Id
                ?? resolution.RulesHostProvider!.Source.Id;
            reporter.Error($"Map '{map}' was not found in map source '{mapSourceId}' or on disk; check the map path and the --map-source value. ({exception.Message})");
            return ExitFailure;
        }
        catch (Exception exception)
        {
            reporter.Error($"Map run of '{map}' failed: {exception.Message}");
            return ExitFailure;
        }
        finally
        {
            game?.Dispose();
        }
    }

    // The camera stays where the map start placed it; pausing keeps the warm-up renders from
    // advancing the logic frame the capture shows.
    private static void CaptureFrame(Game game, string capturePath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(capturePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        game.IsLogicRunning = false;
        var empty = Array.Empty<InputMessage>();
        for (var warmup = 0; warmup < 3; warmup++)
        {
            game.Update(empty);
            game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, 1280, 800));
            game.Render();
        }

        FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, capturePath);
    }

    private sealed class ParsedOptions
    {
        public string? Map { get; set; }
        public string? MapSource { get; set; }
        public List<string> ModelSources { get; } = [];
        public SageGame? Game { get; set; }
        public string? GamePath { get; set; }
        public string? BaseGamePath { get; set; }
        public int Frames { get; set; } = 30;
        public string? CapturePath { get; set; }
        public string? OutputPath { get; set; }
        public string? ConfigPath { get; set; }
        public GraphicsBackend? Renderer { get; set; }
    }

    private static bool TryParse(string[] args, ITestHarnessReporter reporter, out ParsedOptions options)
    {
        options = new ParsedOptions();
        var sawRunMap = false;
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            switch (name)
            {
                case "--run-map":
                case "--map-source":
                case "--model-source":
                case "--game":
                case "--game-path":
                case "--base-game-path":
                case "--frames":
                case "--capture":
                case "--output":
                case ConfigFileNameOption:
                    break;
                default:
                    return Fail(reporter, $"Unknown option '{name}'.");
            }

            if (i + 1 >= args.Length)
            {
                return Fail(reporter, $"Option '{name}' needs a value.");
            }

            var value = args[++i];
            switch (name)
            {
                case "--run-map" when sawRunMap:
                    return Fail(reporter, "--run-map must appear exactly once.");
                case "--run-map":
                    sawRunMap = true;
                    options.Map = value;
                    break;
                case "--map-source":
                    options.MapSource = value;
                    break;
                case "--model-source":
                    options.ModelSources.Add(value);
                    break;
                case "--game":
                    if (!Enum.TryParse<SageGame>(value, ignoreCase: true, out var parsedGame))
                    {
                        return Fail(reporter, $"--game must be a SageGame name, got '{value}'.");
                    }

                    options.Game = parsedGame;
                    break;
                case "--game-path":
                    options.GamePath = value;
                    break;
                case "--base-game-path":
                    options.BaseGamePath = value;
                    break;
                case "--frames":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedFrames))
                    {
                        return Fail(reporter, $"--frames must be a non-negative integer, got '{value}'.");
                    }

                    options.Frames = parsedFrames;
                    break;
                case "--capture":
                    options.CapturePath = value;
                    break;
                case "--output":
                    options.OutputPath = value;
                    break;
                case ConfigFileNameOption when options.ConfigPath is not null:
                    return Fail(reporter, $"{ConfigFileNameOption} must appear exactly once.");
                case ConfigFileNameOption:
                    options.ConfigPath = value;
                    break;
            }
        }

        return true;
    }

    // Only these config properties feed the command; command-line values override them.
    private static bool ApplyConfig(string configPath, ParsedOptions options, ITestHarnessReporter reporter)
    {
        if (!File.Exists(configPath))
        {
            reporter.Error($"Config file not found: {configPath}");
            reporter.Error(Usage);
            return false;
        }

        TestHarnessConfig config;
        try
        {
            var json = File.ReadAllText(configPath);
            config = JsonSerializer.Deserialize<TestHarnessConfig>(json, Program.JsonOptions)
                ?? new TestHarnessConfig();
        }
        catch (Exception exception) when (exception is JsonException or System.IO.InvalidDataException)
        {
            reporter.Error($"Config file '{configPath}' could not be parsed: {exception.Message}");
            reporter.Error(Usage);
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.MapSource) && !string.IsNullOrWhiteSpace(config.MapSource))
        {
            options.MapSource = config.MapSource;
        }

        if (options.ModelSources.Count == 0 && config.ModelSources is { Length: > 0 })
        {
            options.ModelSources.AddRange(config.ModelSources);
        }

        options.Game ??= config.Game;
        options.GamePath ??= config.GamePath;
        options.BaseGamePath ??= config.BaseGamePath;
        options.Renderer ??= config.Renderer;
        return true;
    }

    private static bool Blank(string? value)
    {
        return string.IsNullOrWhiteSpace(value);
    }

    private static bool Fail(ITestHarnessReporter reporter, string message)
    {
        reporter.Error(message);
        reporter.Error(Usage);
        return false;
    }
}
