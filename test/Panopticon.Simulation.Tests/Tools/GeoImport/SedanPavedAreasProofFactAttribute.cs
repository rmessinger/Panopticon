using System;
using System.IO;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1149 Sedan paved-areas installed proof. Runs only when
/// <see cref="OutputVariable"/> names a fresh run directory and the derived paved-areas
/// inputs are mounted. Never publishes to the screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanPavedAreasProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_PAVED_AREAS_PROOF_DIR";

    internal const string BuildingMaterialsVariable = "PANOPTICON_SEDAN_PAVED_AREAS_BUILDING_MATERIALS";

    internal const string InputsRoot = "/mnt/pit2/panopticon/geo-proof/r6-g2-paved-areas-v1/inputs-v2";

    internal const string ShowcaseRoot = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1";

    internal const string ImageryCache = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1/imagery-cache";

    internal const string BaselinePackage = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1/run-1/package";

    internal const string ParkingMaterial = "parking";

    internal const string PedestrianMaterial = "pedestrian";

    public readonly SageGame[] Games;

    public SedanPavedAreasProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(InputsRoot, "output-manifest.json"))
            || !File.Exists(Path.Combine(InputsRoot, "paved-inventory.json")))
        {
            Skip = $"Sedan paved areas proof inputs not mounted: {InputsRoot}";
        }
    }
}
