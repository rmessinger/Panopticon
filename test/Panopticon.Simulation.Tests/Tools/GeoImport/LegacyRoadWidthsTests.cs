using System.Linq;
using Panopticon.Data;
using Panopticon.Tests.InstalledAssets;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

public class LegacyRoadWidthsTests
{
    [Fact]
    public void ReadRoadWidths_ReadsEveryRoadBlock()
    {
        const string ini = """
            ; Roads.ini excerpt
            Road NoWidth
              Texture = Plain
            End

            Road Wide
              RoadWidth = 35.0
            End

            Road Commented
              RoadWidth = 10 ; path width
            End
            """;

        var widths = LegacyRoadWidths.ReadRoadWidths(ini);

        Assert.Equal(2, widths.Count);
        Assert.Equal(35f, widths["Wide"]);
        Assert.Equal(10f, widths["Commented"]);
    }

    [InstalledAssetsFact(SageGame.CncGenerals)]
    [Trait("Category", "InstalledAssets")]
    public void InstalledRoadsIni_MatchesPinnedWidths()
    {
        var installation = InstalledAssetsEnvironment.RequireInstallation(SageGame.CncGenerals);
        var installed = LegacyRoadWidths.ReadInstalledRoadWidths(installation);

        foreach (var name in LegacyRoadWidths.Units.Keys)
        {
            Assert.True(installed.ContainsKey(name), $"Installed Roads.ini does not define road template '{name}'.");
            Assert.Equal(LegacyRoadWidths.Units[name], installed[name]);
        }

        Assert.Equal(6, LegacyRoadWidths.Units.Count);
        Assert.Equal(6, LegacyRoadWidths.Units.Keys.Count(name => installed.ContainsKey(name)));
    }
}
