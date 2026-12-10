using System;
using System.IO;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1151 Sedan sidewalks installed proof. Runs only when
/// <see cref="OutputVariable"/> names a fresh run directory and the derived sidewalk inputs are mounted.
/// Never publishes to the screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanSidewalksProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_SIDEWALKS_PROOF_DIR";

    /// <summary>Optional <c>x,y,height</c> override of the pinned intersection shot, in game units, for exploratory runs.</summary>
    internal const string IntersectionVariable = "PANOPTICON_SEDAN_SIDEWALKS_INTERSECTION";

    internal const string InputsRoot = "/mnt/pit2/panopticon/geo-proof/r6-g3-sidewalks-v1/inputs-v2";

    internal const string BeforePackage = "/mnt/pit2/panopticon/geo-proof/r6-g2-paved-areas-v1/run-6/package-paved-on";

    internal const string BuildingMaterials = "/mnt/pit2/panopticon/geo-proof/r3-01-buildings-kit-v1/materials";

    internal const string ImageryCache = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1/imagery-cache";

    public readonly SageGame[] Games;

    public SedanSidewalksProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(InputsRoot, "output-manifest.json"))
            || !File.Exists(Path.Combine(InputsRoot, "sidewalk-inventory.json")))
        {
            Skip = $"Sedan sidewalks proof inputs not mounted: {InputsRoot}";
        }
    }
}
