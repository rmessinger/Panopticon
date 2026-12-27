using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.IO;
using Panopticon.Mods.BuiltIn;
using Xunit.Abstractions;

namespace Panopticon.Tests.Data;

internal static class InstalledFilesTestData
{
    public static GameInstallation GetInstallation(SageGame game)
    {
        var definition = GameDefinition.FromGame(game);
        var installations = InstallationLocators.FindAllInstallations(definition).ToList();

        if (installations.Count == 0)
        {
            throw new InvalidOperationException($"No installation found. Missing input: {GameInstallProbe.DescribeGame(game)}.");
        }

        if (installations.Count > 1)
        {
            var paths = string.Join(", ", installations.Select(installation => installation.Path));
            throw new InvalidOperationException(
                $"Expected exactly one installation but found {installations.Count} ({paths}) for {GameInstallProbe.DescribeGame(game)}. " +
                "Point the environment variable at the one install to use, or remove the duplicate.");
        }

        return installations[0];
    }

    public static string GetInstallationDirectory(SageGame game)
    {
        return GetInstallation(game).Path!;
    }

    public static void ReadFiles(string fileExtension, ITestOutputHelper output, Action<FileSystemEntry> processFileCallback)
    {
        ReadFiles(fileExtension, output, GameDefinition.All, processFileCallback);
    }

    public static void ReadFiles(string fileExtension, ITestOutputHelper output, IEnumerable<IGameDefinition> gameDefinitions, Action<FileSystemEntry> processFileCallback)
    {
        var rootDirectories = gameDefinitions
            .SelectMany(InstallationLocators.FindAllInstallations)
            .Select(i => i.Path!)
            .Where(x => Directory.Exists(x))
            .ToList();

        var foundAtLeastOneFile = false;

        foreach (var rootDirectory in rootDirectories)
        {
            using var fileSystem = new CompositeFileSystem(
                new DiskFileSystem(rootDirectory),
                new BigFileSystem(rootDirectory));

            foreach (var file in fileSystem.GetFilesInDirectory("", $"*{fileExtension}", SearchOption.AllDirectories))
            {
                output.WriteLine($"Reading file {file.FilePath}.");

                processFileCallback(file);

                foundAtLeastOneFile = true;
            }
        }

        if (rootDirectories.Count > 0 && !foundAtLeastOneFile)
        {
            throw new Exception($"No files were found matching file extension {fileExtension}");
        }
    }

    public static void ReadFiles(string fileExtension, ITestOutputHelper output, Action<IGame, FileSystemEntry> processFileCallback)
    {
        ReadFiles(fileExtension, output, GameDefinition.All, processFileCallback);
    }

    public static void ReadFiles(string fileExtension, ITestOutputHelper output, IEnumerable<IGameDefinition> gameDefinitions, Action<IGame, FileSystemEntry> processFileCallback)
    {
        var foundAtLeastOneFile = false;

        var installations = gameDefinitions
            .SelectMany(InstallationLocators.FindAllInstallations)
            .ToList();

        foreach (var installation in installations)
        {
            using (var game = new Game(installation))
            {
                foreach (var file in game.ContentManager.FileSystem.GetFilesInDirectory("", $"*{fileExtension}", SearchOption.AllDirectories))
                {
                    output.WriteLine($"Reading file {file.FilePath}.");

                    processFileCallback(game, file);

                    foundAtLeastOneFile = true;
                }
            }
        }

        if (installations.Count > 0 && !foundAtLeastOneFile)
        {
            throw new Exception($"No files were found matching file extension {fileExtension}");
        }
    }
}
