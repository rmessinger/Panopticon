using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanTreesProofTests
{
    [SedanTreesProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledTreesProof_PlacesTheReviewedTreesOnTheGroundWithoutTouchingBuildingsOrRoads()
    {
        SedanTreesProofFlow.Run();
    }
}
