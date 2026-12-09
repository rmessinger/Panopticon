using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanRoadsProofTests
{
    [SedanRoadsProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledRoadsProof_PaintsAndPavesCorridorsWithoutTouchingBuildings()
    {
        SedanRoadsProofFlow.Run();
    }
}
