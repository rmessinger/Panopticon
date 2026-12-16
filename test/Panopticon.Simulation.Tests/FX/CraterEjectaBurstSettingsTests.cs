using Panopticon.FX;
using Xunit;

namespace Panopticon.Tests.FX;

public sealed class CraterEjectaBurstSettingsTests
{
    [Theory]
    [InlineData(30f, 1f)]
    [InlineData(15f, 0.5f)]
    [InlineData(22.5f, 0.75f)]
    [InlineData(7.5f, 0.25f)]
    [InlineData(60f, 1f)]
    [InlineData(3.048f, 0.25f)]
    [InlineData(0f, 0.25f)]
    public void ScaleFor_IsProportionalToRadiusAndClamped(float radius, float expected)
    {
        Assert.Equal(expected, CraterEjectaBurstSettings.ScaleFor(radius), 3);
    }
}
