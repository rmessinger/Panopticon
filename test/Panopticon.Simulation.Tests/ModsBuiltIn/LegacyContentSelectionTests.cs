using System;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests.ModsBuiltIn;

public class LegacyContentSelectionTests
{
    [Fact]
    public void FromTitle_Generals_UsesGeneralsForMapModelsAndRules_AndStoresOnlyItsOwnPath()
    {
        var selection = LegacyContentSelection.FromTitle(SageGame.CncGenerals, "/a", "/b");

        Assert.Equal(ContentSource.Generals, selection.MapProvider);
        Assert.Equal(new[] { ContentSource.Generals }, selection.ModelProviders);
        Assert.Equal(ContentSource.Generals, selection.RulesHost);
        Assert.Equal("/a", selection.ExplicitPaths["generals"]);
        Assert.Single(selection.ExplicitPaths);
    }

    [Fact]
    public void FromTitle_ZeroHour_UsesZeroHourAndStoresBothPaths()
    {
        var selection = LegacyContentSelection.FromTitle(SageGame.CncGeneralsZeroHour, "/zh", "/g");

        Assert.Equal(ContentProviderCatalog.GeneralsZeroHour, selection.MapProvider);
        Assert.Equal(new[] { ContentProviderCatalog.GeneralsZeroHour }, selection.ModelProviders);
        Assert.Equal(ContentProviderCatalog.GeneralsZeroHour, selection.RulesHost);
        Assert.Equal("/zh", selection.ExplicitPaths["generals_zh"]);
        Assert.Equal("/g", selection.ExplicitPaths["generals"]);
    }

    [Fact]
    public void FromTitle_Rotwk_WithoutPaths_HasNoExplicitPaths_AndResolvesToItself()
    {
        var selection = LegacyContentSelection.FromTitle(SageGame.Bfme2Rotwk);

        Assert.Empty(selection.ExplicitPaths);
        Assert.Equal("bfme2_rotwk", selection.ResolveRulesHost(ContentProviderCatalog.All).Id);
    }

    [Fact]
    public void FromTitle_UnregisteredGame_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => LegacyContentSelection.FromTitle(SageGame.Cnc3));
    }

    [Fact]
    public void FromGeneralsPath_EqualsFromTitleForGenerals()
    {
        var fromPath = LegacyContentSelection.FromGeneralsPath("/p");
        var fromTitle = LegacyContentSelection.FromTitle(SageGame.CncGenerals, "/p");

        Assert.Equal(fromTitle.MapProvider, fromPath.MapProvider);
        Assert.Equal(fromTitle.ModelProviders, fromPath.ModelProviders);
        Assert.Equal(fromTitle.ResolveRulesHost(ContentProviderCatalog.All), fromPath.ResolveRulesHost(ContentProviderCatalog.All));
        Assert.Equal(fromTitle.ExplicitPaths, fromPath.ExplicitPaths);
    }
}
