using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanBuildingTexturesProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_BUILDING_TEXTURES_PROOF_DIR";
    internal const string ShowcaseRoot = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1";
    internal const string BaselinePackage = "/mnt/pit2/panopticon/geo-proof/r5-showcase-v1/run-1/package";
    internal const string MaterialDirectory = "/mnt/pit2/panopticon/geo-proof/r3-01-buildings-prototype-v1/materials";
    internal const string ProofRoot = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1";

    public readonly SageGame[] Games;

    public SedanBuildingTexturesProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(ShowcaseRoot, "manifest-showcase.json"))
            || !File.Exists(Path.Combine(MaterialDirectory, "materials.json")))
        {
            Skip = $"Sedan building texture proof inputs not mounted: {ShowcaseRoot} and {MaterialDirectory}";
        }
    }
}
