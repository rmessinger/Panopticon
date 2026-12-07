using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1082 gable-ends capture. Runs only when <see cref="CaptureDirVariable"/>
/// names a capture directory and the WP1026 road proof root is mounted. Never publishes.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class GableEndsCaptureFactAttribute : FactAttribute
{
    internal const string CaptureDirVariable = "PANOPTICON_GABLE_ENDS_CAPTURE_DIR";

    public readonly SageGame[] Games;

    public GableEndsCaptureFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(CaptureDirVariable)))
        {
            Skip = $"Opt-in capture: set {CaptureDirVariable} to a capture directory to run.";
        }
        else if (!Directory.Exists(Path.Combine(RoadsProofFactAttribute.ProofRootPath, "prepared")))
        {
            Skip = $"Roads proof root not mounted: {RoadsProofFactAttribute.ProofRootPath} (host-local proof; MCP container does not mount operator fixtures)";
        }
    }
}
