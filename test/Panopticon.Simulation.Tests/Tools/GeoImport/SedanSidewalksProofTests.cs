using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanSidewalksProofTests
{
    [SedanSidewalksProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledSidewalksProof_PlacesSidewalksBesideRoadsWithoutCrossingThem()
    {
        SedanSidewalksProofFlow.Run();
    }
}
