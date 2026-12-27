#nullable enable

using System;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;

namespace Panopticon.Tools.WorldBuilder.Core;

/// <summary>
/// Outcome of resolving the Generals installation. Installation is null when none resolved, and Reason then says why.
/// Notice is set when a saved path was not used: it is not a Generals install, it is valid but another install wins,
/// or the environment variable names an invalid path and the saved path is used instead.
/// </summary>
public sealed record WorldBuilderInstallationResolution(GameInstallation? Installation, string? Reason, string? Notice);

/// <summary>
/// Resolves the Generals installation for WorldBuilder through the shared tool content resolver. The environment
/// variable and auto-discovery come first, so the install that command lines resolve to stays the same. The path
/// saved in Help > Settings is used only when those find nothing, or to report a saved path that is ignored.
/// An invalid environment path is never replaced silently: the saved path is used only with a Notice that names the
/// variable, and when the saved path is invalid too, the Reason names both paths.
/// Keeps no state and never writes the process environment or the saved preference.
/// </summary>
public static class WorldBuilderInstallationResolver
{
    private const SageGame GeneralsGame = SageGame.CncGenerals;

    private const string SavedPathSuffix = " This path is saved in Help > Settings.";

    public static WorldBuilderInstallationResolution Resolve(string? savedPath, InstallationDiscovery? discovery = null)
    {
        var activeDiscovery = discovery ?? InstallationDiscovery.CreateDefault(ContentProviderCatalog.All);
        var resolver = new ToolContentResolver(activeDiscovery, SelectionOptionNames.None);
        var saved = string.IsNullOrWhiteSpace(savedPath) ? null : savedPath.Trim();

        var automatic = ResolveOnce(resolver, gamePath: null);
        if (automatic.Installation is { } found)
        {
            var notice = saved is null ? null : NoticeForIgnoredSavedPath(resolver, saved, found);
            return new WorldBuilderInstallationResolution(found, null, notice);
        }

        if (saved is null)
        {
            return new WorldBuilderInstallationResolution(null, automatic.Error, null);
        }

        var invalidEnvironment = InvalidEnvironmentPath(activeDiscovery);
        var savedAttempt = ResolveOnce(resolver, saved);
        if (savedAttempt.Installation is { } chosen)
        {
            var notice = invalidEnvironment is { } environment
                ? $"{environment.Variable} is set to '{environment.Path}', which is not a Generals install; using '{saved}' from Help > Settings instead."
                : null;
            return new WorldBuilderInstallationResolution(chosen, null, notice);
        }

        var reason = invalidEnvironment is null
            ? savedAttempt.Error + SavedPathSuffix
            : $"{automatic.Error} {savedAttempt.Error}{SavedPathSuffix}";
        return new WorldBuilderInstallationResolution(null, reason, null);
    }

    private static string? NoticeForIgnoredSavedPath(ToolContentResolver resolver, string saved, GameInstallation found)
    {
        var foundPath = found.Path ?? string.Empty;
        if (SamePath(saved, foundPath))
        {
            return null;
        }

        return ResolveOnce(resolver, saved).Installation is null
            ? $"The saved Generals path '{saved}' in Help > Settings is not a Generals install; using '{foundPath}'."
            : $"The saved Generals path '{saved}' in Help > Settings is a valid install but is not in use; using '{foundPath}'.";
    }

    // Reads the environment state from the same discovery the resolver uses. The origin is the variable name only
    // when the environment path was the one examined and rejected.
    private static (string Variable, string Path)? InvalidEnvironmentPath(InstallationDiscovery discovery)
    {
        var provider = ContentProviderCatalog.FromGame(GeneralsGame)!;
        var state = discovery.Discover(provider);
        return provider.EnvironmentVariable is { } variable
            && state.Availability == ContentProviderAvailability.InvalidPath
            && state.Origin == variable
            && state.Path is { } path
            ? (variable, path)
            : null;
    }

    private static (GameInstallation? Installation, string Error) ResolveOnce(ToolContentResolver resolver, string? gamePath)
    {
        var result = resolver.Resolve(new ToolContentRequest(Game: GeneralsGame, GamePath: gamePath));
        if (result.Succeeded && result.Resolution?.RulesHostInstallation is { } installation)
        {
            return (installation, string.Empty);
        }

        return (null, result.Errors.Count > 0 ? string.Join(" ", result.Errors) : "Generals installation not found.");
    }

    private static bool SamePath(string left, string right)
    {
        return right.Length > 0 && InstallationPath.Comparer.Equals(InstallationPath.Normalize(left), InstallationPath.Normalize(right));
    }
}
