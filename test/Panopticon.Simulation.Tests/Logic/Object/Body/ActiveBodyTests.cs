using System;
using System.Reflection;
using Panopticon.Logic.Object;
using Xunit;

namespace Panopticon.Tests.Logic.Object.Body;

public class ActiveBodyTests : ModuleTest
{
    [Fact]
    public void ActiveBodyHasNonZeroHealth()
    {
        var body = CreateBody(new ActiveBodyModuleData
        {
            InitialHealth = 100.0f,
            MaxHealth = 200.0f,
        });

        Assert.Equal(100.0f, body.Health);
        Assert.Equal(200.0f, body.MaxHealth);
        Assert.Equal(100.0f, body.InitialHealth);
        Assert.Equal(100.0f, body.PreviousHealth);
    }

    [Theory]
    [InlineData(BodyDamageType.Damaged, false, true)]
    [InlineData(BodyDamageType.Damaged, true, false)]
    [InlineData(BodyDamageType.ReallyDamaged, false, true)]
    [InlineData(BodyDamageType.ReallyDamaged, true, false)]
    [InlineData(BodyDamageType.Rubble, true, true)]
    public void HideInjuries_HidesOnlyTheInjuredLooks(BodyDamageType state, bool hideInjuries, bool expectFlag)
    {
        var gameObject = new GameObject(new ObjectDefinition(), ZeroHour.GameEngine, null);
        var body = new ActiveBody(gameObject, ZeroHour.GameEngine, new ActiveBodyModuleData { InitialHealth = 100f, MaxHealth = 100f })
        {
            HideInjuries = hideInjuries,
        };
        typeof(ActiveBody).GetField("_currentDamageState", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(body, state);

        body.EvaluateVisualCondition();

        Assert.Equal(state, body.DamageState);
        var flag = Enum.Parse<ModelConditionFlag>(state.ToString());
        Assert.Equal(expectFlag, gameObject.ModelConditionFlags.Get(flag));
    }

    private ActiveBody CreateBody(ActiveBodyModuleData moduleData)
    {
        var gameObject = new GameObject(new ObjectDefinition(), ZeroHour.GameEngine, null);
        return new ActiveBody(gameObject, ZeroHour.GameEngine, moduleData);
    }
}
