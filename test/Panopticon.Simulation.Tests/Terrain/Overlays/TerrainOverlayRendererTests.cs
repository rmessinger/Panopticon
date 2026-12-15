using Panopticon.Content.Importing.Maps;
using Panopticon.Terrain.Overlays;
using Xunit;

namespace Panopticon.Tests.Terrain.Overlays;

public sealed class TerrainOverlayRendererTests
{
    private static readonly string[] TextureNames = ["GrassType1", "DirtMediumType1", "ConcreteType3", "ConcreteType6"];

    [Fact]
    public void ResolveTextureIndex_FindsLayerByTextureName()
    {
        Assert.Equal(2, TerrainOverlayRenderer.ResolveTextureIndex(TextureNames, Overlay("ConcreteType3")));
        Assert.Equal(3, TerrainOverlayRenderer.ResolveTextureIndex(TextureNames, Overlay("ConcreteType6")));
    }

    [Fact]
    public void ResolveTextureIndex_ReturnsMinusOneForNullTexture()
    {
        Assert.Equal(-1, TerrainOverlayRenderer.ResolveTextureIndex(TextureNames, Overlay(null)));
    }

    [Fact]
    public void ResolveTextureIndex_ReturnsMinusOneForUnknownName()
    {
        Assert.Equal(-1, TerrainOverlayRenderer.ResolveTextureIndex(TextureNames, Overlay("ConcreteType9")));
    }

    [Fact]
    public void ResolveTextureIndex_ComparesOrdinally()
    {
        Assert.Equal(-1, TerrainOverlayRenderer.ResolveTextureIndex(TextureNames, Overlay("concretetype3")));
    }

    private static TerrainOverlay Overlay(string? texture) =>
        new(
            "lot-0",
            "parking-lots",
            "parking",
            [
                new TerrainOverlayPosition(0d, 0d),
                new TerrainOverlayPosition(10d, 0d),
                new TerrainOverlayPosition(10d, 10d),
            ],
            texture: texture);
}
