using Panopticon.Graphics;
using Panopticon.Terrain.Decals;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class ShadowDecalGateTests
{
    [Fact]
    public void EitherDisabledGatePreventsRendering()
    {
        Assert.True(ShadowDecalRenderer.IsEnabled(GraphicsSettings.Legacy(), true));
        Assert.True(ShadowDecalRenderer.IsEnabled(GraphicsSettings.Enhanced(), true));
        Assert.False(ShadowDecalRenderer.IsEnabled(GraphicsSettings.Legacy().WithShadowDecals(false), true));
        Assert.False(ShadowDecalRenderer.IsEnabled(GraphicsSettings.Legacy(), false));
    }
}
