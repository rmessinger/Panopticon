using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the Sedan native roads installed proof (WP1096). Runs only when
/// <see cref="OutputVariable"/> names a fresh run directory and the derived proof root is mounted.
/// Never publishes to the screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanNativeRoadsProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_NATIVE_ROADS_PROOF_DIR";

    internal const string ProofRoot = "/mnt/pit2/panopticon/geo-proof/r5-g12-native-roads-v1";

    public readonly SageGame[] Games;

    public SedanNativeRoadsProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(ProofRoot, "output-manifest.json")))
        {
            Skip = $"Sedan native roads proof root not mounted: {ProofRoot} (host-local proof; MCP container does not mount operator fixtures)";
        }
    }
}
