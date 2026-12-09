using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanBuildingTexturesProofTests
{
    [SedanBuildingTexturesProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledBuildingTexturesProof_ValidatesTexturedGeneratedBuildings()
    {
        SedanBuildingTexturesProofFlow.Run();
    }
}
