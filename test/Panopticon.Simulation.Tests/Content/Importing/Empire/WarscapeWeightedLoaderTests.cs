using System;
using Panopticon.Content.Importing.Warscape;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of the soldier-model loader's error wrapping.</summary>
public sealed class WarscapeWeightedLoaderTests
{
    [Fact]
    public void UnreadableFirstLodNamesTheUnitAndTheFileAndKeepsTheType()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var loader = new WarscapeUnitModelLoader(fileSystem, WarscapeTitle.Empire, null);

            NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
                loader.LoadSoldier(WarscapeSyntheticContent.EmpireUnitKey));

            Assert.StartsWith(
                "unit 'euro_line_infantry': soldier model file 'unitmodels/euro_line_infantry_lod1.variant_weighted_mesh': ",
                exception.Message,
                StringComparison.Ordinal);
            Assert.NotNull(exception.InnerException);
        }, content);
    }
}
