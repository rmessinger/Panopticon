using Panopticon.Data;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Declares in one place which content every built-in scenario needs. Every scenario loads
/// Generals content and hosts on an installed title except the two rendering proofs, which the
/// Panopticon engine hosts on its own content.
/// </summary>
public static class ScenarioContentRequirements
{
    /// <summary>Content rule applied when a run needs installed content and no Game is configured.</summary>
    public const SageGame LegacyDefaultGame = SageGame.CncGenerals;

    public static bool RunsOnEngineHost(BuiltInScenario scenario)
    {
        return scenario is BuiltInScenario.GltfRuntimeProof or BuiltInScenario.PbrMaterialProof;
    }

    public static bool RequiresInstalledGenerals(BuiltInScenario scenario)
    {
        return !RunsOnEngineHost(scenario);
    }

    /// <summary>The catalog summary suffix that states the scenario's content requirement.</summary>
    public static string CatalogSummary(BuiltInScenario scenario)
    {
        return RunsOnEngineHost(scenario)
            ? " Runs on the engine host; no installation needed."
            : " Requires an installed Generals title.";
    }
}
