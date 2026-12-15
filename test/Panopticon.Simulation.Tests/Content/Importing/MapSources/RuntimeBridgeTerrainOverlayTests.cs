#nullable enable

using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.Units.Materialization;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

public sealed class RuntimeBridgeTerrainOverlayTests
{
    [Fact]
    public void MaterializeTerrainOverlays_ConvertsRingsToMetersAndKeepsBindings()
    {
        var overlay = new TerrainOverlay(
            "lot-1",
            "parking",
            "concrete",
            [new(100, 200), new(300, 200), new(300, 400)],
            [[new(150, 250), new(200, 250), new(200, 300)]],
            "ConcreteType3");

        var runtime = RuntimeBridge.MaterializeTerrainOverlays(new TerrainOverlayLayerSet([overlay]));

        var converted = Assert.Single(runtime!.Overlays);
        var scale = UnitConversionPolicy.GeneralsFeetToMeters;
        Assert.Equal("lot-1", converted.Id);
        Assert.Equal("parking", converted.SourceId);
        Assert.Equal("concrete", converted.Material);
        Assert.Equal("ConcreteType3", converted.Texture);
        Assert.Equal(new TerrainOverlayPosition(300 * scale, 400 * scale), converted.OuterRing[2]);
        Assert.Equal(new TerrainOverlayPosition(150 * scale, 250 * scale), converted.InnerRings![0][0]);
    }

    [Fact]
    public void MaterializeTerrainOverlays_PassesNullThrough()
    {
        Assert.Null(RuntimeBridge.MaterializeTerrainOverlays(null));
    }
}
