using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanBuildingKitProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_BUILDING_KIT_PROOF_DIR";
    internal const string ProofRoot = "/mnt/pit2/panopticon/geo-proof/r6-g1-building-kit-v1";
    internal const string ShowcaseRoot = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1";
    internal const string ImageryCache = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1/imagery-cache";
    internal const string PlainBaselinePackage = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1/run-1/package";
    internal const string TexturedBaselinePackage = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1/run-2/package-textured";
    internal const string MaterialDirectory = "/mnt/pit2/panopticon/geo-proof/r3-01-buildings-kit-v1/materials";

    public readonly SageGame[] Games;

    public SedanBuildingKitProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(ShowcaseRoot, "manifest-showcase.json"))
            || !File.Exists(Path.Combine(MaterialDirectory, "materials.json")))
        {
            Skip = $"Sedan building kit proof inputs not mounted: {ShowcaseRoot} and {MaterialDirectory}";
        }
    }
}
