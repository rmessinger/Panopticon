using System;
using System.IO;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Opt-in gate for the WP1231 Sedan edge-extension installed proof. Runs only when
/// <see cref="OutputVariable"/> names a fresh run directory, the derived inputs carry their output
/// manifests, and the before build exists under <see cref="BeforeRoot"/>. Never publishes to the
/// screenshot viewer.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanEdgeExtensionProofFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_SEDAN_EDGE_EXTENSION_PROOF_DIR";

    internal const string InputsVariable = "PANOPTICON_SEDAN_EDGE_EXTENSION_INPUTS_ROOT";

    internal const string DefaultInputsRoot = "/mnt/pit2/panopticon/geo-proof/r6-g7-edge-extension-v1/inputs-v3";

    /// <summary>The WP1191 after build: its payload-after and package-after are the before baseline here.</summary>
    internal const string BeforeRoot = "/mnt/pit2/panopticon/geo-proof/r6-g6-edge-structures-v1/run-8";

    internal const string ImageryCache = "/mnt/pit2/panopticon/geo-proof/r6-g7-edge-extension-v1/imagery-cache";

    public readonly SageGame[] Games;

    public SedanEdgeExtensionProofFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = [game, .. otherGames];
        var inputs = ResolvedInputsRoot;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Opt-in proof: set {OutputVariable} to a fresh run directory to run.";
        }
        else if (!File.Exists(Path.Combine(inputs, "output-manifest.json"))
            || !File.Exists(Path.Combine(inputs, "manifest-widths-on.json")))
        {
            Skip = $"Sedan edge extension proof inputs not mounted (output-manifest.json and manifest-widths-on.json required): {inputs}";
        }
        else if (!File.Exists(Path.Combine(BeforeRoot, "payload-after", "payload.json"))
            || !File.Exists(Path.Combine(BeforeRoot, "package-after", "manifest.json")))
        {
            Skip = $"Sedan edge extension before build not mounted (expected payload-after and package-after under): {BeforeRoot}";
        }
    }

    /// <summary>The inputs root, overridden by <see cref="InputsVariable"/> when set.</summary>
    internal static string ResolvedInputsRoot
    {
        get
        {
            var value = Environment.GetEnvironmentVariable(InputsVariable);
            return string.IsNullOrWhiteSpace(value) ? DefaultInputsRoot : value.Trim();
        }
    }
}
