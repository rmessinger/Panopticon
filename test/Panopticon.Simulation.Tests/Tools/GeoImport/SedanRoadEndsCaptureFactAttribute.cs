using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1247 road line-end 1x capture. Runs only when <see cref="OutputVariable"/> names a
/// fresh (empty or absent) output directory, <see cref="LabelVariable"/> is set and
/// <see cref="PackageVariable"/> names a package directory holding a manifest. Never publishes to the
/// screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanRoadEndsCaptureFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_ROAD_ENDS_CAPTURE_DIR";

    internal const string PackageVariable = "PANOPTICON_ROAD_ENDS_PACKAGE";

    internal const string LabelVariable = "PANOPTICON_ROAD_ENDS_LABEL";

    public readonly SageGame[] Games;

    public SedanRoadEndsCaptureFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        var output = Environment.GetEnvironmentVariable(OutputVariable);
        var package = Environment.GetEnvironmentVariable(PackageVariable);
        var label = Environment.GetEnvironmentVariable(LabelVariable);
        if (string.IsNullOrWhiteSpace(output))
        {
            Skip = $"Opt-in capture: set {OutputVariable} to a fresh output directory to run.";
        }
        else if (string.IsNullOrWhiteSpace(package) || !File.Exists(Path.Combine(package.Trim(), "manifest.json")))
        {
            Skip = $"Opt-in capture: set {PackageVariable} to a package directory containing manifest.json.";
        }
        else if (string.IsNullOrWhiteSpace(label) || !label.Trim().All(character => char.IsAsciiLetterOrDigit(character) || character == '-'))
        {
            Skip = $"Opt-in capture: set {LabelVariable} to a label of letters, digits and '-'.";
        }
    }
}
