using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CommandLine;
using NLog;
using NLog.Targets;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Data;
using Panopticon.Diagnostics;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Panopticon.Network;
using Veldrid;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Panopticon.Simulation.Tests")]

namespace Panopticon.Launcher;

public static class Program
{
    public sealed class Options
    {
        [Option('r', "renderer", Default = null, Required = false, HelpText = "Set the renderer backend (Direct3D11,Vulkan,OpenGL,Metal,OpenGLES).")]
        public GraphicsBackend? Renderer { get; set; }

        [Option("noshellmap", Default = false, Required = false, HelpText = "Disables loading the shell map, speeding up startup time.")]
        public bool NoShellmap { get; set; }

        [Option('g', "game", Required = false, HelpText = "Installed title that hosts the session, by SageGame name (for example CncGenerals). No default: without content source options, the title at --gamepath or in the current directory is used, else the only installed title; several installed titles are listed and the Launcher exits.")]
        public SageGame? Game { get; set; }

        [Option('m', "map", Required = false, HelpText = "Immediately starts a new skirmish in the specified map. With --map-source <id>=<directory>, the map is a name or package path inside that directory. Use with --players to configure opponents. The engine host requires it.")]
        public string? Map { get; set; }

        [Option("players", Required = false, Separator = '|',
            HelpText = "Define players for the skirmish started via --map. Each entry is a '|'-separated player token, " +
                       "where each token is a comma-separated list of key:value pairs. " +
                       "Supported keys: faction (e.g. FactionAmerica), owner (Player|EasyAi|MediumAi|HardAi), " +
                       "color (R.G.B, each 0-255), pos (start position 1-8), team (integer). " +
                       "Example: --players \"faction:FactionAmerica,owner:Player,color:255.0.0,pos:1,team:0|faction:FactionGLA,owner:HardAi,color:0.255.0,pos:2,team:0\"")]
        public IEnumerable<string> Players { get; set; } = Enumerable.Empty<string>();

        [Option("novsync", Default = false, Required = false, HelpText = "Disable vsync.")]
        public bool DisableVsync { get; set; }

        [Option('f', "fullscreen", Default = false, Required = false, HelpText = "Enable fullscreen mode.")]
        public bool Fullscreen { get; set; }

        [Option('d', "renderdoc", Default = false, Required = false, HelpText = "Enable renderdoc debugging.")]
        public bool RenderDoc { get; set; }

        [Option("developermode", Default = false, Required = false, HelpText = "Enable developer mode.")]
        public bool DeveloperMode { get; set; }

        [Option("tracefile", Default = null, Required = false, HelpText = "Generate trace output to the specified path, for example `--tracefile trace.json`. Trace files can be loaded into Chrome's tracing GUI at chrome://tracing")]
        public string? TraceFile { get; set; }

        [Option("replay", Default = null, Required = false, HelpText = "Specify a replay file to immediately start replaying")]
        public string? ReplayFile { get; set; }

        [Option("save", Default = null, Required = false, HelpText = "Specify a save file to immediately load")]
        public string? SaveFile { get; set; }

        [Option('p', "gamepath", Default = null, Required = false, HelpText = "Installation path of the selected title or content provider. Default: the title's environment variable, then a discovered install.")]
        public string? GamePath { get; set; }

        [Option('b', "basegamepath", Default = null, Required = false, HelpText = "Installation path of the base game, for titles that require one. Default: the base title's environment variable, then a discovered install.")]
        public string? BaseGamePath { get; set; }

        [Option("map-source", Required = false, HelpText = "Content provider that supplies the map. Either a provider id (see --list-sources), or <id>=<directory> to declare an independent map package root that contains Data/INI. Add --game <SageGame> to choose an installed title as the rules host; without it the engine host hosts the session.")]
        public string? MapSource { get; set; }

        [Option("model-source", Required = false, HelpText = "Content provider that supplies models; repeat for a mixed roster (provider id, see --list-sources).")]
        public IEnumerable<string> ModelSources { get; set; } = Enumerable.Empty<string>();

        [Option("list-sources", Default = false, Required = false, HelpText = "List every content provider with its capabilities and status, then exit. Declared --map-source <id>=<directory> maps are not listed.")]
        public bool ListSources { get; set; }

        [Option('u', "uniqueports", Default = false, Required = false, HelpText = "Use a unique port for each client in a multiplayer game. Normally, port 8088 is used, but when we want to run multiple game instances on the same machine (for debugging purposes), each client needs a different port.")]
        public bool UseUniquePorts { get; set; }

        [Option("noaudio", Default = false, Required = false, HelpText = "Disable all audio.")]
        public bool NoAudio { get; set; }

        [Option("savereplay", Default = null, Required = false, HelpText = "Record the skirmish started via --map and save it to the specified filename inside the game's Replays folder (e.g. --savereplay mymatch.rep).")]
        public string? SaveReplay { get; set; }
    }

    public static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        LogManager.Setup().SetupExtensions(b => b.RegisterTarget<Core.InternalLogger>("Panopticon"));

        Parser.Default.ParseArguments<Options>(args)
          .WithParsed(opts => Run(opts))
          .WithNotParsed(errors => Environment.ExitCode = ExitCodeForParseErrors(errors));
    }

    /// <summary>
    /// Exit code for a command line the parser did not accept. Help and version are requested through the same
    /// error channel, and they succeed.
    /// </summary>
    public static int ExitCodeForParseErrors(IEnumerable<CommandLine.Error> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);

        return errors.All(error => error is CommandLine.HelpRequestedError or CommandLine.HelpVerbRequestedError or CommandLine.VersionRequestedError)
            ? 0
            : 2;
    }

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    internal static readonly PlayerSetting[] DefaultSkirmishPlayers =
    [
        new(1, GeneralsMapDefaults.DefaultSkirmishFactionTemplateNames[0], new ColorRgb(255, 0, 0), 0, PlayerOwner.Player, isLocalForMultiplayer: true),
        new(2, GeneralsMapDefaults.DefaultSkirmishFactionTemplateNames[1], new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi),
    ];

    // Binds the resolved content before anything else touches the session: model providers and maps come after.
    private static Game CreateGame(GameInstallation installation, ContentResolution resolution, Options opts, Configuration config, GameWindow window)
    {
        var game = new Game(installation, opts.Renderer, config, window);
        try
        {
            game.UseContentResolution(resolution);
        }
        catch
        {
            game.Dispose();
            throw;
        }

        return game;
    }

    public static void Run(Options opts)
    {
        var startup = new LauncherStartup(InstallationDiscovery.CreateDefault(ContentProviderCatalog.All));
        if (opts.ListSources)
        {
            Environment.ExitCode = startup.ListSources(Console.Out);
            return;
        }

        Logger.Info("Starting...");

        var plan = startup.Plan(opts, Environment.CurrentDirectory);
        foreach (var message in plan.Messages)
        {
            Console.WriteLine(message);
        }

        if (!plan.CanStart)
        {
            Environment.ExitCode = plan.ExitCode;
            return;
        }

        var installation = plan.Installation!;
        Logger.Debug($"Have installation of {installation.Game.DisplayName}");

        Platform.Start();

        var traceEnabled = !string.IsNullOrEmpty(opts.TraceFile);
        if (traceEnabled)
        {
            GameTrace.Start(opts.TraceFile);
        }

        // TODO: Read game version from assembly metadata or .git folder
        // TODO: Set window icon.
        var config = new Configuration()
        {
            UseRenderDoc = opts.RenderDoc,
            LoadShellMap = !opts.NoShellmap,
            UseUniquePorts = opts.UseUniquePorts,
            NoAudio = opts.NoAudio,
            SaveReplayFile = opts.SaveReplay
        };

        UPnP.InitializeAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => Logger.Info($"UPnP status: {UPnP.Status}"));

        Logger.Debug($"Have configuration");

        using (var window = new GameWindow($"Panopticon - {installation.Game.DisplayName} - master", 100, 100, 1024, 768, opts.Fullscreen))
        using (var game = CreateGame(installation, plan.Resolution!, opts, config, window))
        using (var textureCopier = new TextureCopier(game, window.Swapchain.Framebuffer.OutputDescription))
        using (var developerModeView = new DeveloperModeView(game, window))
        {
            game.GraphicsDevice.SyncToVerticalBlank = !opts.DisableVsync;

            var developerModeEnabled = opts.DeveloperMode;

            if (opts.DeveloperMode)
            {
                window.Maximized = true;
            }

            // Loading only mounts the provider; no units are published by the Launcher.
            if (plan.Resolution is { } resolution)
            {
                try
                {
                    foreach (var provider in game.LoadModelProviders(resolution.ModelProviders))
                    {
                        Logger.Info($"Mounted model provider '{provider.Source.Id}'; the Launcher publishes no units from it yet.");
                    }
                }
                catch (Exception exception)
                {
                    Console.WriteLine(exception.Message);
                    Environment.ExitCode = 2;
                    return;
                }
            }

            if (opts.ReplayFile != null)
            {
                var replayFile = game.ContentManager.UserDataFileSystem?.GetFile(Path.Combine("Replays", opts.ReplayFile));
                if (replayFile == null)
                {
                    Logger.Debug("Could not find entry for Replay " + opts.ReplayFile);
                    game.ShowMainMenu();
                }

                game.LoadReplayFile(replayFile);
            }
            else if (opts.SaveFile != null)
            {
                var saveFile = game.ContentManager.UserDataFileSystem?.GetFile(Path.Combine("Save", opts.SaveFile));
                if (saveFile == null)
                {
                    Logger.Debug("Could not find entry for Save " + opts.SaveFile);
                    game.ShowMainMenu();
                }

                game.LoadSaveFile(saveFile);
            }
            else if (opts.Map != null)
            {
                // Installed-title multiplayer maps take their sides from --players, or the default sides for Generals and Zero Hour.
                var skirmishPlayers = Array.Empty<PlayerSetting>();
                if (plan.MapRoute == MapStartRoute.None && game.AssetStore.MapCaches.GetByName(opts.Map) is { IsMultiplayer: true })
                {
                    if (!LauncherStartup.TryGetSkirmishPlayers(plan.Installation!.Game, opts.Players.ToList(), out skirmishPlayers, out var refusal))
                    {
                        Console.WriteLine(refusal);
                        Environment.ExitCode = 2;
                        return;
                    }
                }

                game.Restart = RestartMap;
                try
                {
                    StartMap();
                }
                catch (MapImportException exception)
                {
                    Console.WriteLine(exception.Message);
                    Environment.ExitCode = 2;
                    return;
                }

                // Restart runs inside the game loop, so a failure there ends the loop rather than returning from Run.
                void RestartMap()
                {
                    try
                    {
                        StartMap();
                    }
                    catch (MapImportException exception)
                    {
                        Console.WriteLine(exception.Message);
                        Environment.ExitCode = 2;
                        game.Exit();
                    }
                }

                void StartMap()
                {
                    // Independent maps are not in the rules host's map caches, so their route comes from the plan.
                    if (plan.MapRoute == MapStartRoute.SinglePlayer)
                    {
                        Logger.Debug("Starting singleplayer game on independent map " + opts.Map);

                        game.StartSinglePlayerGame(opts.Map);
                        return;
                    }

                    if (plan.MapRoute == MapStartRoute.Skirmish)
                    {
                        Logger.Debug($"Starting skirmish on independent map {opts.Map} with {plan.MapPlayers.Count} players");

                        game.StartSkirmishOrMultiPlayerGame(opts.Map,
                            new EchoConnection(),
                            plan.MapPlayers.ToArray(),
                            Environment.TickCount,
                            false);
                        return;
                    }

                    var mapCache = game.AssetStore.MapCaches.GetByName(opts.Map);
                    if (mapCache == null)
                    {
                        Logger.Warn("Could not find MapCache entry for map " + opts.Map);
                        game.ShowMainMenu();
                    }
                    else if (mapCache.IsMultiplayer)
                    {
                        Logger.Debug($"Starting skirmish on {opts.Map} with {skirmishPlayers.Length} players");

                        game.StartSkirmishOrMultiPlayerGame(opts.Map,
                            new EchoConnection(),
                            skirmishPlayers,
                            Environment.TickCount,
                            false);
                    }
                    else
                    {
                        Logger.Debug("Starting singleplayer game");

                        game.StartSinglePlayerGame(opts.Map);
                    }
                }
            }
            else
            {
                Logger.Debug("Showing main menu");
                game.ShowMainMenu();
            }

            Logger.Debug("Starting game");

            game.StartRun();

            while (game.IsRunning)
            {
                if (!window.PumpEvents())
                {
                    break;
                }

                // Handle window-level shortcuts before routing input to game or developer UI,
                // so they work regardless of whether the game view is focused.
                foreach (var message in window.MessageQueue)
                {
                    if (message.MessageType != InputMessageType.KeyDown)
                        continue;

                    if (message.Value.Key == Key.Enter && (message.Value.Modifiers & ModifierKeys.Alt) != 0)
                    {
                        window.Fullscreen = !window.Fullscreen;
                    }
                    else if (message.Value.Key == Key.D && (message.Value.Modifiers & ModifierKeys.Alt) != 0)
                    {
                        developerModeEnabled = !developerModeEnabled;
                    }
                }

                if (developerModeEnabled)
                {
                    developerModeView.Tick();
                }
                else
                {
                    game.Update(window.MessageQueue);

                    game.Panel.EnsureFrame(window.DrawableBounds);

                    game.Render();

                    textureCopier.Execute(
                        game.Panel.Framebuffer.ColorTargets[0].Target,
                        window.Swapchain.Framebuffer);
                }

                window.MessageQueue.Clear();

                game.GraphicsDevice.SwapBuffers(window.Swapchain);
            }
        }

        if (traceEnabled)
        {
            GameTrace.Stop();
        }

        Platform.Stop();
    }
}
