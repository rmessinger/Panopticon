using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Data;

namespace Panopticon.Launcher;

/// <summary>
/// Outcome of planning one Launcher run. A stop carries the messages that explain it. A start carries the
/// rules-host installation.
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
        GameInstallation? installation)
    {
        CanStart = canStart;
        ExitCode = exitCode;
        Messages = messages;
        Selection = selection;
        Resolution = resolution;
        Installation = installation;
    }

    public bool CanStart { get; }
    public int ExitCode { get; }
    public IReadOnlyList<string> Messages { get; }
    public ContentSelection Selection { get; }
    public ContentResolution? Resolution { get; }
    public GameInstallation? Installation { get; }

    public static LauncherPlan Start(ContentSelection selection, ContentResolution resolution, GameInstallation installation, IEnumerable<string>? messages = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(installation);

        return new LauncherPlan(true, 0, messages?.ToArray() ?? [], selection, resolution, installation);
    }

    public static LauncherPlan Stop(ContentSelection selection, IEnumerable<string> messages, ContentResolution? resolution = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(messages);

        return new LauncherPlan(false, UsageExitCode, messages.ToArray(), selection, resolution, null);
    }
}
