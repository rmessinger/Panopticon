using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class BuildingKitLoadMeasureTests
{
    [BuildingKitLoadMeasureFact(Panopticon.SageGame.CncGenerals)]
    [Trait("Category", "Interactive")]
    public void Sample_PackageLoadFrameTimeAndMemory()
    {
        BuildingKitLoadMeasure.Sample();
    }
}
