using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the Sedan buildings-and-roads installed proof (WP1072, WP1080). Runs only when
/// <see cref="OutputVariable"/> names a fresh run directory and the derived proof root is mounted.
/// Never publishes to the screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanRoadsProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_ROADS_PROOF_DIR";

    internal const string ProofRoot = "/mnt/pit2/panopticon/geo-proof/r5-g8-sedan-roads-v2";

    public readonly SageGame[] Games;

    public SedanRoadsProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(ProofRoot, "output-manifest.json")))
        {
            Skip = $"Sedan roads proof root not mounted: {ProofRoot} (host-local proof; MCP container does not mount operator fixtures)";
        }
    }
}
