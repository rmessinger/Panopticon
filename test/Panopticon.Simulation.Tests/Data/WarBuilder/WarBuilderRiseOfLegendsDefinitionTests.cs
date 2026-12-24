using System;
using System.IO;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Data;
using Xunit;

namespace Panopticon.Tests.Data.WarBuilder;

public sealed class WarBuilderRiseOfLegendsDefinitionTests
{
    [Fact]
    public void DefinitionHasLocatorIdentityAndProbesBigsCaseInsensitively()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "bigs"));
        File.WriteAllText(Path.Combine(root, "bigs", "x.big"), "synthetic");
        var definition = RiseOfLegendsDefinition.Instance;
        Assert.Equal("rise_of_legends", definition.Identifier);
        Assert.Equal(SageGame.RiseOfLegends, definition.Game);
        Assert.Null(definition.BaseGame);
        Assert.True(definition.Probe(root));
        Directory.Delete(root, true);
    }
}
