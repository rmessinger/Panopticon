using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Data;
using Panopticon.Logic;

namespace Panopticon.Launcher;

/// <summary>
/// How a map from an independent package root starts. Installed-title maps keep the Launcher's existing route.
/// </summary>
public enum MapStartRoute
{
    None,
    SinglePlayer,
    Skirmish,
}

/// <summary>
/// Outcome of planning one Launcher run. A stop carries the messages that explain it. A start carries the
/// rules-host installation and the route that starts the requested map.
/// </summary>
public sealed class LauncherPlan
{
    private const int UsageExitCode = 2;

    private LauncherPlan(
        bool canStart,
        int exitCode,
        IReadOnlyList<string> messages,
        ContentSelection selection,
        ContentResolution? resolution,
        GameInstallation? installation,
        MapStartRoute mapRoute,
        IReadOnlyList<PlayerSetting> mapPlayers)
    {
        CanStart = canStart;
        ExitCode = exitCode;
        Messages = messages;
        Selection = selection;
        Resolution = resolution;
        Installation = installation;
        MapRoute = mapRoute;
        MapPlayers = mapPlayers;
    }

    public bool CanStart { get; }
    public int ExitCode { get; }
    public IReadOnlyList<string> Messages { get; }
    public ContentSelection Selection { get; }
    public ContentResolution? Resolution { get; }
    public GameInstallation? Installation { get; }

    /// <summary>
    /// Route for an independent map given with --map. None when no independent map is started.
    /// </summary>
    public MapStartRoute MapRoute { get; }

    /// <summary>
    /// Players for a <see cref="MapStartRoute.Skirmish"/> route, exactly as parsed from --players. Empty otherwise.
    /// </summary>
    public IReadOnlyList<PlayerSetting> MapPlayers { get; }

    public static LauncherPlan Start(
        ContentSelection selection,
        ContentResolution resolution,
        GameInstallation installation,
        IEnumerable<string>? messages = null,
        MapStartRoute mapRoute = MapStartRoute.None,
        IEnumerable<PlayerSetting>? mapPlayers = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(installation);

        return new LauncherPlan(true, 0, messages?.ToArray() ?? [], selection, resolution, installation, mapRoute, mapPlayers?.ToArray() ?? []);
    }

    public static LauncherPlan Stop(ContentSelection selection, IEnumerable<string> messages, ContentResolution? resolution = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(messages);

        return new LauncherPlan(false, UsageExitCode, messages.ToArray(), selection, resolution, null, MapStartRoute.None, []);
    }
}
