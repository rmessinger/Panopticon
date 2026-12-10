using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanBuildingKitProofTests
{
    [SedanBuildingKitProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledBuildingKitProof_ValidatesKitDetailsOnGeneratedBuildings()
    {
        SedanBuildingKitProofFlow.Run();
    }
}
