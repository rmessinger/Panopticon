using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanNativeRoadsProofTests
{
    [SedanNativeRoadsProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledNativeRoadsProof_MeshesTheSedanRoadsAndMeetsTheBridges()
    {
        SedanNativeRoadsProofFlow.Run();
    }
}
