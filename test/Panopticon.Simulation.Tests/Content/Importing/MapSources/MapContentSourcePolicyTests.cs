#nullable enable

using System.Collections.Generic;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.Units;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

public sealed class MapContentSourcePolicyTests
{
    private static readonly ContentSource SageLegacy = new("sage-title", caseSensitiveNames: false);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("legacy")]
    [InlineData("terrain")]
    [InlineData("units")]
    [InlineData("custom")]
    [InlineData("Legacy")]
    public void LegacyLabelsResolveToSuppliedLegacySource(string? scope)
    {
        var resolved = MapContentSourcePolicy.ResolveSource(scope, SageLegacy);

        Assert.Same(SageLegacy, resolved);
    }

    [Theory]
    [InlineData("panopticon", "panopticon")]
    [InlineData("generals", "generals")]
    [InlineData("GENERALS_ZH", "generals_zh")]
    [InlineData("ee2", "ee2")]
    [InlineData("EE2", "ee2")]
    public void KnownSourceIdsResolveToNamedSourceIgnoringLegacySource(string scope, string expectedId)
    {
        var resolved = MapContentSourcePolicy.ResolveSource(scope, SageLegacy);

        Assert.Equal(expectedId, resolved.Id);
        Assert.NotSame(SageLegacy, resolved);
    }

    [Fact]
    public void KnownSourceIdsResolveToSharedCatalogInstances()
    {
        Assert.Same(ContentSource.Generals, MapContentSourcePolicy.ResolveSource("generals", SageLegacy));
        Assert.Same(ContentSource.Ee2, MapContentSourcePolicy.ResolveSource("ee2", SageLegacy));
        Assert.Same(ContentSource.Panopticon, MapContentSourcePolicy.ResolveSource("panopticon", SageLegacy));
    }

    [Theory]
    [InlineData("mod_pack")]
    [InlineData("MOD_PACK")]
    [InlineData("Mod_Pack")]
    public void DeclaredSourceIdResolvesCaseInsensitively(string scope)
    {
        var declared = new ContentSource("mod_pack", caseSensitiveNames: true);
        var declaredSources = new List<ContentSource> { new("other_pack", caseSensitiveNames: false), declared };

        var resolved = MapContentSourcePolicy.ResolveSource(scope, SageLegacy, declaredSources);

        Assert.Same(declared, resolved);
    }

    [Theory]
    [InlineData("mod_pack")]
    [InlineData("roads")]
    [InlineData("GltfProof")]
    public void UndeclaredScopeRemainsItsSourceIdAndIsNotLegacy(string scope)
    {
        var resolved = MapContentSourcePolicy.ResolveSource(scope, SageLegacy);

        Assert.Equal(scope, resolved.Id);
        Assert.False(resolved.CaseSensitiveNames);
        Assert.NotSame(SageLegacy, resolved);
    }

    [Fact]
    public void UndeclaredScopeResolvesToDeclaredCanonicalInstanceWhenLaterSupplied()
    {
        var undeclared = MapContentSourcePolicy.ResolveSource("mod_pack", SageLegacy);
        var declared = new ContentSource("mod_pack", caseSensitiveNames: true);
        var declaredSources = new List<ContentSource> { declared };

        var resolved = MapContentSourcePolicy.ResolveSource("MOD_PACK", SageLegacy, declaredSources);

        Assert.Equal("mod_pack", undeclared.Id);
        Assert.NotSame(declared, undeclared);
        Assert.Same(declared, resolved);
    }
}
