using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Data.ContentProviders;

public sealed class ContentSelectionTests
{
    [Fact]
    public void WithMapProvider_KeepsModelProviders()
    {
        var selection = new ContentSelection(modelProviders: [ContentSource.Generals, ContentSource.Ee2]);

        var changed = selection.WithMapProvider(ContentSource.Generals);

        Assert.Equal(new[] { ContentSource.Generals, ContentSource.Ee2 }, changed.ModelProviders);
        Assert.Equal(ContentSource.Generals, changed.MapProvider);
    }

    [Fact]
    public void WithModelProviders_KeepsMapProvider()
    {
        var selection = new ContentSelection(mapProvider: ContentSource.Ee2);

        var changed = selection.WithModelProviders([ContentSource.Generals]);

        Assert.Equal(ContentSource.Ee2, changed.MapProvider);
        Assert.Equal(new[] { ContentSource.Generals }, changed.ModelProviders);
    }

    [Fact]
    public void Constructor_MixedRosterWithRepeat_KeepsOrderAndAppearsOnce()
    {
        var selection = new ContentSelection(modelProviders: [ContentSource.Generals, ContentSource.Ee2, ContentSource.Generals]);

        Assert.Equal(new[] { ContentSource.Generals, ContentSource.Ee2 }, selection.ModelProviders);
    }

    [Fact]
    public void ResolveRulesHost_ExplicitRulesHostWins()
    {
        var selection = new ContentSelection(mapProvider: ContentSource.Generals, rulesHost: ContentSource.Ee2);

        Assert.Equal(ContentSource.Ee2, selection.ResolveRulesHost(Catalog()));
    }

    [Fact]
    public void ResolveRulesHost_MapProviderWithRules_IsUsed()
    {
        var selection = new ContentSelection(mapProvider: ContentSource.Generals);

        Assert.Equal(ContentSource.Generals, selection.ResolveRulesHost(Catalog()));
    }

    [Fact]
    public void ResolveRulesHost_MapProviderWithoutRules_FallsBackToPanopticon()
    {
        var selection = new ContentSelection(mapProvider: ContentSource.Ee2);

        Assert.Equal(ContentSource.Panopticon, selection.ResolveRulesHost(Catalog()));
    }

    [Fact]
    public void ResolveRulesHost_Empty_IsPanopticon()
    {
        Assert.Equal(ContentSource.Panopticon, ContentSelection.Empty.ResolveRulesHost(Catalog()));
    }

    [Fact]
    public void WithExplicitPath_ReturnsNewInstanceAndLeavesOriginalUnchanged()
    {
        var original = ContentSelection.Empty;

        var changed = original.WithExplicitPath(ContentSource.Generals, @"C:\Games\Generals");

        Assert.NotSame(original, changed);
        Assert.Empty(original.ExplicitPaths);
        Assert.Equal(@"C:\Games\Generals", changed.ExplicitPaths["generals"]);
    }

    [Fact]
    public void WithExplicitPath_LookupIsCaseInsensitive()
    {
        var changed = ContentSelection.Empty.WithExplicitPath(ContentSource.Generals, "/games/generals");

        Assert.True(changed.ExplicitPaths.TryGetValue("GENERALS", out var path));
        Assert.Equal("/games/generals", path);
    }

    private static IReadOnlyList<ContentProviderDescriptor> Catalog()
    {
        return
        [
            ContentProviderDescriptor.ForDefinition(
                ContentSource.Generals,
                GeneralsDefinition.Instance,
                ContentProviderCapabilities.Models | ContentProviderCapabilities.Maps | ContentProviderCapabilities.Rules,
                GeneralsDefinition.RequiredInstallFiles),
            ContentProviderDescriptor.ForPathSource(
                ContentSource.Ee2,
                "Empire Earth II",
                ContentProviderCapabilities.Models,
                "EMPIRE_EARTH_II_PATH",
                ["zips/graphics.zip"]),
        ];
    }
}
