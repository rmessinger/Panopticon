using System;
using System.IO;
using CommandLine;
using Panopticon.Data;
using Panopticon.Data.Sav;
using Panopticon.Mods.BuiltIn;

namespace Panopticon.Tools.Sav2Json;

public static class Program
{
    private const int FailureExit = 1;

    public static int Main(string[] args)
    {
        var exitCode = 0;
        Parser.Default
            .ParseArguments<Options>(args)
            .WithParsed(opts => exitCode = Run(opts, Console.Error));
        return exitCode;
    }

    internal static int Run(Options opts, TextWriter errorOut, InstallationDiscovery? discovery = null)
    {
        if (!File.Exists(opts.SaveFilePath))
        {
            errorOut.WriteLine($"Save file not found: '{opts.SaveFilePath}'.");
            return FailureExit;
        }

        var resolution = ResolveInstallation(opts.SageGame, opts.GamePath, discovery);
        if (!resolution.Succeeded)
        {
            foreach (var error in resolution.Errors)
            {
                errorOut.WriteLine(error);
            }

            return FailureExit;
        }

        Platform.Start();

        var installation = resolution.Resolution!.RulesHostInstallation!;
        var game = new Game(installation);

        // Read .sav file from binary file.
        using var stream = File.OpenRead(opts.SaveFilePath);
        SaveFile.LoadFromStream(stream, game);

        // Write .sav file to JSON.
        var outputPath = Path.ChangeExtension(opts.SaveFilePath, ".json");
        using var jsonWriter = new JsonSaveWriter(game, outputPath);
        SaveFile.Persist(jsonWriter);

        game.EndGame();

        Platform.Stop();
        return 0;
    }

    // Resolves the title's installation through the shared tool content rules, the same ones the other tools use.
    internal static ToolContentResult ResolveInstallation(SageGame game, string? gamePath, InstallationDiscovery? discovery = null)
    {
        var resolver = new ToolContentResolver(
            discovery ?? InstallationDiscovery.CreateDefault(ContentProviderCatalog.All),
            new SelectionOptionNames("--game-path", null, null, null, null));
        return resolver.Resolve(new ToolContentRequest(Game: game, GamePath: gamePath));
    }

    public sealed class Options
    {
        [Value(0, MetaName = "SageGame", HelpText = "Required. The SAGE game that this .sav file is from, for example CncGenerals.")]
        public SageGame SageGame { get; set; }

        [Value(1, MetaName = "SaveFilePath", HelpText = "Full path to .sav file.", Required = true)]
        public string SaveFilePath { get; set; } = null!;

        [Option("game-path", Required = false, HelpText = "Path to the game installation. Defaults to the title's environment variable, then to a single discovered install.")]
        public string? GamePath { get; set; }
    }
}
