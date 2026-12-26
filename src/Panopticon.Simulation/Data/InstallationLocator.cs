#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NLog;
using Panopticon.IO;
using Panopticon.Utilities;
using Panopticon.Utilities.Extensions;

namespace Panopticon.Data;

public sealed class RegistryKeyPath(string key, string valueName, string? append = null)
{
    public readonly string Key = key;
    public readonly string ValueName = valueName;

    // This is required because one possible registry key for the Generals + ZH bundle points to the
    // root directory of the bundle.
    public readonly string? Append = append;
}

public sealed class GameInstallation
{
    public static IEnumerable<GameInstallation> FindAll(IEnumerable<IGameDefinition> gameDefinitions)
    {
        return InstallationLocators
            .GetAllForPlatform()
            .SelectMany(x => gameDefinitions.SelectMany(y => x.FindInstallations(y)));
    }

    public IGameDefinition Game { get; }

    // Null for installations that supply their file system through a factory.
    public string? Path { get; }

    public GameInstallation? BaseGame => _baseGameInstallation;

    private readonly GameInstallation? _baseGameInstallation;
    private readonly Func<FileSystem>? _fileSystemFactory;

    public GameInstallation(IGameDefinition game, string path, GameInstallation? baseGame = null)
    {
        Game = game;
        Path = path;
        _baseGameInstallation = baseGame;
    }

    public GameInstallation(IGameDefinition game, Func<FileSystem> fileSystemFactory)
    {
        ArgumentNullException.ThrowIfNull(fileSystemFactory);

        Game = game;
        _fileSystemFactory = fileSystemFactory;
    }

    public FileSystem CreateFileSystem()
    {
        if (_fileSystemFactory != null)
        {
            return _fileSystemFactory();
        }

        var path = Path ?? throw new InvalidOperationException("Installation has no path to read from.");
        var result = new CompositeFileSystem(
            new DiskFileSystem(path),
            new BigFileSystem(path));

        if (_baseGameInstallation != null)
        {
            var basePath = _baseGameInstallation.Path ?? throw new InvalidOperationException("Base game installation has no path to read from.");
            result = new CompositeFileSystem(
                result,
                new BigFileSystem(basePath));
        }

        return result;
    }
}

public interface IInstallationLocator
{
    IEnumerable<GameInstallation> FindInstallations(IGameDefinition game);

    // Candidate roots this locator knows for the definition. Not probed and without base games.
    IEnumerable<string> FindInstallationPaths(IGameDefinition game);
}

public class EnvironmentInstallationLocator : IInstallationLocator
{
    private readonly Func<string, string?> _getEnvironmentVariable;

    public EnvironmentInstallationLocator()
        : this(ReadProcessEnvironmentVariable)
    {
    }

    public EnvironmentInstallationLocator(Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        _getEnvironmentVariable = getEnvironmentVariable;
    }

    public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
    {
        foreach (var path in FindInstallationPaths(game))
        {
            if (!game.Probe(path))
            {
                continue;
            }

            GameInstallation? baseGame = null;
            if (game.BaseGame != null)
            {
                baseGame = FindInstallations(game.BaseGame).FirstOrDefault();
                if (baseGame == null)
                {
                    continue;
                }
            }

            yield return new GameInstallation(game, path, baseGame);
        }
    }

    public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
    {
        var path = _getEnvironmentVariable(GetVariableName(game));
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return [];
        }

        return [path];
    }

    private static string GetVariableName(IGameDefinition game)
    {
        return game.Identifier.ToUpperInvariant() + "_PATH";
    }

    private static string? ReadProcessEnvironmentVariable(string name)
    {
        return Environment.GetEnvironmentVariable(name) ??
               Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
    }
}

public class RegistryInstallationLocator : IInstallationLocator
{
    // Validates paths to directories. Removes duplicates.
    private static IEnumerable<string> GetValidPaths(IEnumerable<string?> paths)
    {
        return paths
            .OfType<string>()
            .WhereNot(string.IsNullOrWhiteSpace)
            .Distinct()
            .Where(Directory.Exists);
    }

    private static readonly Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
    {
        GameInstallation? baseGameInstallation = null;

        if (game.BaseGame != null)
        {
            // TODO: Allow selecting one of these?
            baseGameInstallation = FindInstallations(game.BaseGame).FirstOrDefault();

            if (baseGameInstallation == null)
            {
                Logger.Warn("No game installations found");
                return Enumerable.Empty<GameInstallation>();
            }
        }

        var installations = FindInstallationPaths(game)
            .Where(p => game.Probe(p))
            .Select(p => new GameInstallation(game, p, baseGameInstallation))
            .ToList();

        return installations;
    }

    public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
    {
        var paths = game.RegistryKeys.Select(key => RegistryUtility.GetRegistryValue(key));

        return GetValidPaths(paths).ToList();
    }
}

public static class InstallationLocators
{
    public static IEnumerable<IInstallationLocator> GetAllForPlatform()
    {
        yield return new EnvironmentInstallationLocator();
        yield return new SteamInstallationLocator();

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            yield return new RegistryInstallationLocator();
        }
    }

    public static IEnumerable<GameInstallation> FindAllInstallations(IGameDefinition game)
    {
        return FindAllInstallations(game, GetAllForPlatform());
    }

    // Keeps first-seen order. Installations whose normalized path was already returned are dropped.
    public static IEnumerable<GameInstallation> FindAllInstallations(IGameDefinition game, IEnumerable<IInstallationLocator> locators)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(locators);

        var seenPaths = new HashSet<string>(InstallationPath.Comparer);
        var result = new List<GameInstallation>();
        foreach (var locator in locators)
        {
            foreach (var installation in locator.FindInstallations(game))
            {
                if (installation.Path == null || seenPaths.Add(InstallationPath.Normalize(installation.Path)))
                {
                    result.Add(installation);
                }
            }
        }

        return result;
    }
}
