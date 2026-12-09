using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanBridgesProofTests
{
    [SedanBridgesProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledBridgesProof_PlacesTheThreeMeuseBridgesAboveTheWater()
    {
        SedanBridgesProofFlow.Run();
    }
}
