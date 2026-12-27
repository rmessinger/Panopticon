using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Utilities.Extensions;

namespace Panopticon.Tests;

/// <summary>
/// Process-wide install probe shared by <see cref="GameFactAttribute"/> and <see cref="GameTheoryAttribute"/>.
/// The probe runs once and caches which game definitions have an installation.
/// </summary>
internal static class GameInstallProbe
{
    private static readonly ISet<IGameDefinition> InstalledGames =
        GameDefinition.All.Where(game => InstallationLocators.FindAllInstallations(game).Any()).ToSet();

    /// <summary>
    /// Returns null when at least one requested game is installed; otherwise a skip reason that names
    /// each missing game, its environment variable, and the files probed to recognise an install.
    /// </summary>
    public static string? GetSkipReason(SageGame[] requestedGames)
    {
        ArgumentNullException.ThrowIfNull(requestedGames);

        var definitions = requestedGames.Select(GameDefinition.FromGame).ToArray();
        if (definitions.Any(InstalledGames.Contains))
        {
            return null;
        }

        return $"Requires an installation of one of: {DescribeGames(requestedGames)}. None was found.";
    }

    /// <summary>
    /// Names each requested game with its environment variable and probe files. Used by error messages.
    /// </summary>
    public static string DescribeGames(IEnumerable<SageGame> games)
    {
        return string.Join("; ", games.Select(DescribeGame));
    }

    public static string DescribeGame(SageGame game)
    {
        var definition = GameDefinition.FromGame(game);
        var provider = ContentProviderCatalog.FromGame(game);

        var variable = provider?.EnvironmentVariable ?? definition.Identifier.ToUpperInvariant() + "_PATH";
        var probeFiles = provider?.RequiredInstallFiles ?? [definition.LauncherExecutable];

        return $"{definition.DisplayName} (set {variable} to its install directory; probe inputs: {string.Join(", ", probeFiles)})";
    }
}
