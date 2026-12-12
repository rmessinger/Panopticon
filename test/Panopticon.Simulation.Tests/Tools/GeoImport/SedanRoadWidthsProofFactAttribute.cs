using System;
using System.IO;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1156 Sedan road widths installed proof. Runs only when
/// <see cref="OutputVariable"/> names a fresh run directory and the derived inputs are mounted.
/// Never publishes to the screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanRoadWidthsProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_ROAD_WIDTHS_PROOF_DIR";

    internal const string InputsRoot = "/mnt/pit2/panopticon/geo-proof/r6-g4-road-widths-v1/inputs-v1";

    /// <summary>The accepted WP1151 package; the opt-out package must match it byte for byte.</summary>
    internal const string FrozenOffPackage = "/mnt/pit2/panopticon/geo-proof/r6-g3-sidewalks-v1/run-5/package-sidewalks";

    internal const string BuildingMaterials = "/mnt/pit2/panopticon/geo-proof/r3-01-buildings-kit-v1/materials";

    internal const string ImageryCache = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1/imagery-cache";

    public readonly SageGame[] Games;

    public SedanRoadWidthsProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(InputsRoot, "output-manifest.json"))
            || !File.Exists(Path.Combine(InputsRoot, "road-widths.json")))
        {
            Skip = $"Sedan road widths proof inputs not mounted: {InputsRoot}";
        }
    }
}
