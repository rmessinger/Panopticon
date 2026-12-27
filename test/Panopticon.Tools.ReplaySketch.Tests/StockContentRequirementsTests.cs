using Panopticon.Tools.ReplaySketch.Model;

namespace Panopticon.Tests.Tools.ReplaySketch;

public class StockContentRequirementsTests
{
    [Fact]
    public void ValidationGroundScenario_DefaultGame_IsCncGenerals()
    {
        var scenario = new ValidationGroundScenario();

        Assert.Equal("CncGenerals", scenario.Game);
        Assert.Equal(SageGame.CncGenerals, StockContentRequirements.Game);
    }
}
