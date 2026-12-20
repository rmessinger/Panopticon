using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Installed proof for WP1191: structures cut by the map edge are omitted. Opt-in and env-gated
/// (<see cref="SedanEdgeStructuresProofFactAttribute"/>). It rebuilds the Sedan package with the fix,
/// gates it against the pre-fix before build, and captures before and after frames at a map edge.
/// Never publishes to the screenshot viewer.
/// </summary>
[Collection("SerialGameTests")]
public sealed class SedanEdgeStructuresProofTests
{
    [SedanEdgeStructuresProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledEdgeStructuresProof_OmitsStructuresCutByTheMapEdge() => SedanEdgeStructuresProofFlow.Run();
}
