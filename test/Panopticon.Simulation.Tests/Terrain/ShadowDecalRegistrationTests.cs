using System.Numerics;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Terrain.Decals;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class ShadowDecalRegistrationTests
{
    [Fact]
    public void DecalUsesFallbackTextureAndModelBounds()
    {
        var bounds = new AxisAlignedBoundingBox(new Vector3(-4, -6, 0), new Vector3(4, 6, 10));
        var decal = ShadowDecalRegistration.Create(2, ObjectShadowType.ShadowDecal, "", 0, 0,
            Vector2.One, Vector2.Zero, bounds, 9);
        Assert.Equal("shadow", decal.Texture);
        Assert.Equal(new Vector2(4, 6), decal.HalfExtents);
    }

    [Fact]
    public void ExplicitTextureAndSizeWinAndNonDecalShadowsDoNotRegister()
    {
        var bounds = new AxisAlignedBoundingBox(Vector3.Zero, Vector3.One);
        var decal = ShadowDecalRegistration.Create(2, ObjectShadowType.ShadowDecal, "ShadowI", 14, 12,
            Vector2.One, new Vector2(3, -4), bounds, 9);
        Assert.Equal("ShadowI", decal.Texture);
        Assert.Equal(new Vector2(7, 6), decal.HalfExtents);
        Assert.Equal(new Vector2(4, -3), decal.Center);
        Assert.Null(ShadowDecalRegistration.Create(3, ObjectShadowType.ShadowVolume, "", 0, 0,
            Vector2.Zero, Vector2.Zero, bounds, 9));
        Assert.Null(ShadowDecalRegistration.Create(3, ObjectShadowType.None, "", 0, 0,
            Vector2.Zero, Vector2.Zero, bounds, 9));
    }

    [Fact]
    public void LodSpriteWithoutRenderableModelDoesNotRegisterDecal()
    {
        var bounds = new AxisAlignedBoundingBox(Vector3.Zero, Vector3.One);
        Assert.Null(ShadowDecalRegistration.Create(3, ObjectShadowType.ShadowDecal, "", 0, 0,
            Vector2.Zero, Vector2.Zero, bounds, 9, hasRenderableModel: false));
    }

    [Fact]
    public void MissingBoundsUseGeometryMajorRadius()
    {
        var decal = ShadowDecalRegistration.Create(2, ObjectShadowType.ShadowDecal, "", 0, 0,
            Vector2.Zero, Vector2.Zero, null, 9);
        Assert.Equal(new Vector2(9), decal.HalfExtents);
    }
}
