using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Installed proof for WP1231: the opt-in edge extension keeps very-large buildings whole, and the
/// after package and payload carry the extended grid. Opt-in and env-gated
/// (<see cref="SedanEdgeExtensionProofFactAttribute"/>). Never publishes to the screenshot viewer.
/// </summary>
[Collection("SerialGameTests")]
public sealed class SedanEdgeExtensionProofTests
{
    [SedanEdgeExtensionProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledEdgeExtensionProof_KeepsVeryLargeBuildingsWhole() => SedanEdgeStructuresProofFlow.RunEdgeExtension();
}
