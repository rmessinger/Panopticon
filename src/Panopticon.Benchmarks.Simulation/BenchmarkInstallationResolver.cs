using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// Resolves the benchmark's required game through the shared content-selection rules.
/// </summary>
public static class BenchmarkInstallationResolver
{
    public const SageGame RequiredGame = SageGame.CncGenerals;

    public static BenchmarkInstallationResolution Resolve(InstallationDiscovery? discovery = null)
    {
        discovery ??= InstallationDiscovery.CreateDefault(ContentProviderCatalog.All);
        var result = new ToolContentResolver(discovery, SelectionOptionNames.None)
            .Resolve(new ToolContentRequest(Game: RequiredGame));
        return new BenchmarkInstallationResolution(
            result.Succeeded ? result.Resolution?.RulesHostInstallation : null,
            result.Succeeded ? null : string.Join(" ", result.Errors));
    }
}

public sealed record BenchmarkInstallationResolution(GameInstallation? Installation, string? Reason);
