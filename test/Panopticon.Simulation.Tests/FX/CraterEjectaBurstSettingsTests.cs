using Panopticon.FX;
using Xunit;

namespace Panopticon.Tests.FX;

public sealed class CraterEjectaBurstSettingsTests
{
    [Theory]
    [InlineData(15f, 0.7f)]
    [InlineData(30f, 1.4f)]
    [InlineData(22.5f, 1.05f)]
    [InlineData(7.5f, 0.35f)]
    [InlineData(60f, 1.4f)]
    [InlineData(3.048f, 0.35f)]
    [InlineData(0f, 0.35f)]
    public void ScaleFor_IsProportionalToRadiusAndClamped(float radius, float expected)
    {
        Assert.Equal(expected, CraterEjectaBurstSettings.ScaleFor(radius), 3);
    }
}
