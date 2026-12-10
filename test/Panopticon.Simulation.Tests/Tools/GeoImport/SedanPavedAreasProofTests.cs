using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanPavedAreasProofTests
{
    [SedanPavedAreasProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledPavedAreasProof_PaintsParkingAndPedestrianPolygonsOnly()
    {
        SedanPavedAreasProofFlow.Run();
    }
}
