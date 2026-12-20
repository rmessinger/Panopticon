using System;
using System.IO;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1191 Sedan edge-structures installed proof. Runs only when
/// <see cref="OutputVariable"/> names a fresh run directory, the derived inputs are mounted, and the
/// pre-fix before build exists under <see cref="BeforeRoot"/>. The before build is a pre-fix package
/// made at <see cref="BeforeCommit"/>. Never publishes to the screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanEdgeStructuresProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_EDGE_STRUCTURES_PROOF_DIR";

    /// <summary>Optional exploratory camera override: "x,y,height[,pitchDegrees[,angleDegrees]]".</summary>
    internal const string ShotVariable = "PANOPTICON_SEDAN_EDGE_STRUCTURES_SHOT";

    internal const string InputsRoot = "/mnt/pit2/panopticon/geo-proof/r6-g4-road-widths-v1/inputs-v2";

    internal const string BeforeRoot = "/mnt/pit2/panopticon/geo-proof/r6-g6-edge-structures-v1/before-43821f2c3";

    internal const string BeforeCommit = "43821f2c3d43b52733275d9ad9e318050d333d6e";

    internal const string BuildingMaterials = "/mnt/pit2/panopticon/geo-proof/r3-01-buildings-kit-v1/materials";

    internal const string ImageryCache = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1/imagery-cache";

    public readonly SageGame[] Games;

    public SedanEdgeStructuresProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(InputsRoot, "output-manifest.json"))
            || !File.Exists(Path.Combine(InputsRoot, "manifest-widths-on.json")))
        {
            Skip = $"Sedan edge structures proof inputs not mounted: {InputsRoot}";
        }
        else if (!File.Exists(Path.Combine(BeforeRoot, "payload", "payload.json"))
            || !File.Exists(Path.Combine(BeforeRoot, "package", "manifest.json")))
        {
            Skip = $"Sedan edge structures pre-fix before build not mounted (expected payload and package under): {BeforeRoot}";
        }
    }
}
