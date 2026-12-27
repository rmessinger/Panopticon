using Panopticon;
using Panopticon.Content.Importing.Units;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.Bfme2;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.ModsBuiltIn;

public sealed class DefinitionUnitSourceTests
{
    [Theory]
    [InlineData("bfme", "bfme")]
    [InlineData("bfme2", "bfme2")]
    [InlineData("bfme2_rotwk", "bfme2_rotwk")]
    public void LordOfTheRingsDefinitionsDeclareTheirProviderSource(string id, string expected)
    {
        IGameDefinition definition = id switch
        {
            "bfme" => BfmeDefinition.Instance,
            "bfme2" => Bfme2Definition.Instance,
            _ => Bfme2RotwkDefinition.Instance,
        };

        Assert.Equal(expected, definition.UnitSource.Id);
        Assert.False(definition.UnitSource.CaseSensitiveNames);
    }

    [Fact]
    public void GeneralsAndPanopticonDefinitionsDeclareTheirOwnSources()
    {
        Assert.Equal(ContentSource.Generals, GeneralsDefinition.Instance.UnitSource);
        Assert.Equal(ContentSource.Generals, GeneralsZeroHourDefinition.Instance.UnitSource);
        Assert.Equal(ContentSource.Panopticon, PanopticonEngineDefinition.Instance.UnitSource);
    }

    [Fact]
    public void ProviderCatalogReusesDefinitionSources()
    {
        Assert.Same(BfmeDefinition.Instance.UnitSource, ContentProviderCatalog.Bfme);
        Assert.Same(Bfme2Definition.Instance.UnitSource, ContentProviderCatalog.Bfme2);
        Assert.Same(Bfme2RotwkDefinition.Instance.UnitSource, ContentProviderCatalog.Bfme2Rotwk);
    }
}
