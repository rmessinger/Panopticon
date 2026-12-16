using Panopticon.FX;
using Xunit;

namespace Panopticon.Tests.FX;

public sealed class CraterEjectaBurstSettingsTests
{
    [Theory]
    [InlineData(15f, 1f)]
    [InlineData(7.5f, 0.5f)]
    [InlineData(22.5f, 1.5f)]
    [InlineData(30f, 2f)]
    [InlineData(60f, 2f)]
    [InlineData(3.048f, 0.5f)]
    [InlineData(0f, 0.5f)]
    public void ScaleFor_IsProportionalToRadiusAndClamped(float radius, float expected)
    {
        Assert.Equal(expected, CraterEjectaBurstSettings.ScaleFor(radius), 3);
    }
}
