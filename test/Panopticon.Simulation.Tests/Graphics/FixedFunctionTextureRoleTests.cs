using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Xunit;

namespace Panopticon.Tests.Graphics;

public class FixedFunctionTextureRoleTests
{
    [Theory]
    [InlineData(false, false, false, OnDemandTextureLoader.OpaqueRole)]
    [InlineData(false, false, true, OnDemandTextureLoader.OpaqueRole)]
    [InlineData(true, false, true, OnDemandTextureLoader.CutoutRole)]
    [InlineData(true, false, false, "")]
    [InlineData(false, true, false, "")]
    [InlineData(false, true, true, "")]
    [InlineData(true, true, false, "")]
    [InlineData(true, true, true, OnDemandTextureLoader.CutoutRole)]
    public void SelectsRoleFromAlphaTestBlendAndCoverage(bool alphaTest, bool blendEnabled, bool coverageMode, string expected)
    {
        Assert.Equal(expected, FixedFunctionTextureRole.Select(alphaTest, blendEnabled, coverageMode));
    }
}
