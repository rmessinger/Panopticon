using System;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests.ModsBuiltIn;

public class ContentProviderCatalogTests
{
    private const ContentProviderCapabilities TitleCapabilities = ContentProviderCapabilities.Models | ContentProviderCapabilities.Maps | ContentProviderCapabilities.Rules;

    private static ContentProviderDescriptor Get(string sourceId)
    {
        return ContentProviderCatalog.Find(sourceId) ?? throw new InvalidOperationException($"Catalog has no '{sourceId}'.");
    }

    [Fact]
    public void SourceIds_AreExpectedInOrderAndUnique()
    {
        var ids = ContentProviderCatalog.All.Select(provider => provider.Source.Id).ToArray();

        Assert.Equal(new[] { "panopticon", "generals", "generals_zh", "bfme", "bfme2", "bfme2_rotwk", "ee2" }, ids);
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Capabilities_MatchEachProvider()
    {
        Assert.Equal(ContentProviderCapabilities.Rules, Get("panopticon").Capabilities);

        var ee2 = Get("ee2");
        Assert.Equal(ContentProviderCapabilities.Models, ee2.Capabilities);
        Assert.Equal("EMPIRE_EARTH_II_PATH", ee2.EnvironmentVariable);
        Assert.Equal(new[] { "zips/graphics.zip" }, ee2.RequiredInstallFiles);
        Assert.Null(ee2.Definition);

        foreach (var id in new[] { "generals", "generals_zh", "bfme", "bfme2", "bfme2_rotwk" })
        {
            var provider = Get(id);
            Assert.Equal(TitleCapabilities, provider.Capabilities);
            Assert.NotNull(provider.Definition);
        }
    }

    [Fact]
    public void Bases_AndVariables_MatchTheTitles()
    {
        var generals = Get("generals");
        Assert.Null(generals.RequiredBaseSourceId);
        Assert.Equal("CNC_GENERALS_PATH", generals.EnvironmentVariable);

        var zeroHour = Get("generals_zh");
        Assert.Equal("generals", zeroHour.RequiredBaseSourceId);
        Assert.Equal("CNC_GENERALS_ZH_PATH", zeroHour.EnvironmentVariable);

        Assert.Equal("bfme2", Get("bfme2_rotwk").RequiredBaseSourceId);
    }

    [Fact]
    public void ModelsRequireOwnRulesHost_TitlesAdvertiseIt_AndPathAndEngineSourcesDoNot()
    {
        foreach (var id in new[] { "generals", "generals_zh", "bfme", "bfme2", "bfme2_rotwk" })
        {
            Assert.True(Get(id).ModelsRequireOwnRulesHost, id);
        }

        Assert.False(Get("ee2").ModelsRequireOwnRulesHost);
        Assert.False(Get("panopticon").ModelsRequireOwnRulesHost);
    }

    [Fact]
    public void EveryRegisteredTitle_HasExactlyOneProvider()
    {
        foreach (var definition in GameDefinition.All)
        {
            var providers = ContentProviderCatalog.All.Where(provider => ReferenceEquals(provider.Definition, definition)).ToList();

            Assert.Single(providers);
            Assert.Same(definition, ContentProviderCatalog.FromGame(definition.Game)!.Definition);
        }
    }

    [Fact]
    public void FromGame_UnregisteredGame_ReturnsNull()
    {
        Assert.Null(ContentProviderCatalog.FromGame(SageGame.Cnc3));
    }

    [Fact]
    public void Find_IsCaseInsensitive_AndNullForUnknownId()
    {
        Assert.Equal("generals_zh", ContentProviderCatalog.Find("GENERALS_ZH")?.Source.Id);
        Assert.Null(ContentProviderCatalog.Find("no_such_provider"));
    }

    [Fact]
    public void EnvironmentVariable_IsIdentifierPlusPathForInstallationTitles()
    {
        // The engine host reads no installation, so it has no environment variable.
        foreach (var provider in ContentProviderCatalog.All.Where(provider => provider.RequiresInstallation && provider.Definition != null))
        {
            Assert.Equal(provider.Definition!.Identifier.ToUpperInvariant() + "_PATH", provider.EnvironmentVariable);
        }
    }

    [Fact]
    public void PanopticonEngine_RequiresNoInstallation_AndHasFileSystemFactory()
    {
        var engine = ContentProviderCatalog.PanopticonEngine;

        Assert.False(engine.RequiresInstallation);
        Assert.NotNull(engine.FileSystemFactory);
        Assert.Same(engine, Get("panopticon"));
    }
}
