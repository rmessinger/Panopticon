using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class SedanWaterProofTests
{
    [Fact(Skip = "WP1074 installed proof is opt-in and requires the mounted operator root plus Generals installation.")]
    public void RoutineDiscovery_ReportsOptInSkip()
    {
    }

    [SedanWaterProofFact]
    [Trait("Category", "Interactive")]
    public void InstalledWaterProof_ImportsPackagesRetainsAndRenders()
    {
        SedanWaterProofFlow.Run();
    }
}
