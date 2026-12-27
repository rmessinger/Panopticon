using System;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Data.ContentProviders;

public sealed class ContentResolutionTests
{
    private const string GeneralsPath = "/games/generals";
    private const string ZeroHourPath = "/games/generals-zh";

    [Fact]
    public void ForInstallation_InstalledTitle_HostRequiresInstallationWithNoBase()
    {
        var installation = new GameInstallation(GeneralsDefinition.Instance, GeneralsPath);

        var resolution = ContentResolution.ForInstallation(installation);

        Assert.True(resolution.Succeeded);
        Assert.Same(installation, resolution.RulesHostInstallation);
        Assert.Equal("generals", resolution.RulesHostProvider!.Source.Id);
        Assert.True(resolution.RulesHostProvider.RequiresInstallation);
        Assert.Null(resolution.RulesHostProvider.RequiredBaseSourceId);
        Assert.Same(resolution.RulesHostProvider, Assert.Single(resolution.Catalog));
        Assert.Same(GeneralsDefinition.Instance, resolution.RulesHostProvider.Definition);
    }

    [Fact]
    public void ForInstallation_ZeroHourWithBase_CatalogListsBaseThenHost()
    {
        var baseInstallation = new GameInstallation(GeneralsDefinition.Instance, GeneralsPath);
        var installation = new GameInstallation(GeneralsZeroHourDefinition.Instance, ZeroHourPath, baseInstallation);

        var resolution = ContentResolution.ForInstallation(installation);

        Assert.Equal(new[] { "generals", "generals_zh" }, resolution.Catalog.Select(provider => provider.Source.Id));
        Assert.Equal("generals", resolution.RulesHostProvider!.RequiredBaseSourceId);
        Assert.True(resolution.RulesHostProvider.BaseChainContains(resolution.Catalog, "generals"));
    }

    [Fact]
    public void ForInstallation_EngineHost_DoesNotRequireInstallation()
    {
        var installation = new GameInstallation(PanopticonEngineDefinition.Instance, () => PanopticonEngineContent.CreateFileSystem());

        var resolution = ContentResolution.ForInstallation(installation);

        Assert.True(resolution.Succeeded);
        Assert.False(resolution.RulesHostProvider!.RequiresInstallation);
        Assert.Equal("panopticon", resolution.RulesHostProvider.Source.Id);
        Assert.Null(resolution.MapProvider);
        Assert.Empty(resolution.ModelProviders);
        Assert.Single(resolution.Catalog);
    }

    [Fact]
    public void ForInstallation_FactoryWrappedTitle_StillRequiresItsInstallation()
    {
        var installation = new GameInstallation(GeneralsDefinition.Instance, () => new Panopticon.Tests.Content.MemoryFileSystem());

        var resolution = ContentResolution.ForInstallation(installation);

        Assert.True(resolution.Succeeded);
        Assert.Null(installation.Path);
        Assert.True(resolution.RulesHostProvider!.RequiresInstallation);
    }

    [Fact]
    public void ForInstallation_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ContentResolution.ForInstallation(null!));
    }
}
