using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class BuildingKitLoadMeasureFactAttribute : FactAttribute
{
    internal const string PackageVariable = "PANOPTICON_R6_LOAD_MEASURE_PACKAGE";
    internal const string OutputVariable = "PANOPTICON_R6_LOAD_MEASURE_OUTPUT";
    internal const string LabelVariable = "PANOPTICON_R6_LOAD_MEASURE_LABEL";
    internal const string FramesVariable = "PANOPTICON_R6_LOAD_MEASURE_FRAMES";
    internal const string BaselineVariable = "PANOPTICON_R6_LOAD_MEASURE_BASELINE";
    internal const string ExtraCameraVariable = "PANOPTICON_R6_LOAD_MEASURE_EXTRA_CAMERA";

    public readonly SageGame[] Games;

    public BuildingKitLoadMeasureFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PackageVariable)))
        {
            Skip = $"Opt-in measurement: set {PackageVariable} to the package directory to measure.";
        }
        else if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in measurement: set {OutputVariable} to the JSON sample path to write.";
        }
    }
}
