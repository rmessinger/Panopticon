using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanRoadWidthsProofTests
{
    [SedanRoadWidthsProofFact(SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void InstalledRoadWidthsProof_DrawsPavedRoadsAtTheirBandWidths()
    {
        SedanRoadWidthsProofFlow.Run();
    }
}
