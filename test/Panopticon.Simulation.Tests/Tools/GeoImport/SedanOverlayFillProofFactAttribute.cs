using System;
using System.IO;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1249 overlay-fill proof. Runs only when <see cref="OutputVariable"/> names a fresh
/// run directory and the paved-off and paved-on packages of <see cref="PackagesRoot"/> are built. Reuses the
/// packages as they are; no import or package step runs. Never publishes to the screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanOverlayFillProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_OVERLAY_FILL_PROOF_DIR";

    internal const string PackagesRootVariable = "PANOPTICON_OVERLAY_FILL_PACKAGES_ROOT";

    internal const string DefaultPackagesRoot = "/mnt/pit2/panopticon/geo-proof/r6-g2-paved-areas-v1/run-7";

    /// <summary>Directory holding package-paved-off and package-paved-on; <see cref="PackagesRootVariable"/> overrides the default.</summary>
    internal static string PackagesRoot =>
        string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PackagesRootVariable))
            ? DefaultPackagesRoot
            : Environment.GetEnvironmentVariable(PackagesRootVariable)!.Trim();

    public readonly SageGame[] Games;

    public SedanOverlayFillProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(PackagesRoot, "package-paved-off", "manifest.json"))
            || !File.Exists(Path.Combine(PackagesRoot, "package-paved-on", "manifest.json")))
        {
            Skip = $"Overlay fill proof packages not built (expected package-paved-off and package-paved-on under): {PackagesRoot}";
        }
    }
}
