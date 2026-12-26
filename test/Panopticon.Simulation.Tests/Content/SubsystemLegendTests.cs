using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Gui;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.Bfme2;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Content;

public sealed class SubsystemLegendTests
{
    private const int GeneralsLegendByteLength = 2503;
    private const string GeneralsLegendSha256 = "2141c71d53889948b26524597457122bc35ce931fef9f603da46668bab085e6d";
    private const string InstallLegendPath = @"Data\INI\Default\subsystemlegend.ini";

    [Fact]
    public void GeneralsDefinition_SubsystemLegend_IsBuiltInText()
    {
        AssertGeneralsBuiltInLegend(GeneralsDefinition.Instance.SubsystemLegend);
    }

    [Fact]
    public void GeneralsZeroHourDefinition_SubsystemLegend_IsBuiltInText()
    {
        AssertGeneralsBuiltInLegend(GeneralsZeroHourDefinition.Instance.SubsystemLegend);
    }

    [Fact]
    public void BfmeFamilyDefinitions_SubsystemLegend_IsInstallFile()
    {
        // The default interface member is not visible on the class type, so the definitions are viewed as IGameDefinition.
        IGameDefinition[] definitions = [BfmeDefinition.Instance, Bfme2Definition.Instance, Bfme2RotwkDefinition.Instance];

        foreach (var definition in definitions)
        {
            var legend = definition.SubsystemLegend;
            Assert.Equal(InstallLegendPath, legend.InstallFilePath);
            Assert.Null(legend.BuiltInText);
        }
    }

    [Fact]
    public void GeneralsLegendText_DeclaresThirtyTwoInitFilesAndTwentyTwoSubsystems()
    {
        var lines = GeneralsDefinition.Instance.SubsystemLegend.BuiltInText!
            .Split('\n')
            .Select(line => line.Trim())
            .ToArray();

        Assert.Equal(32, lines.Count(line => line.StartsWith("InitFile =", StringComparison.Ordinal)));
        Assert.Equal(22, lines.Count(line => line.StartsWith("LoadSubsystem ", StringComparison.Ordinal)));
    }

    [Fact]
    public void NoOpMainMenuSource_AddToScene_DoesNothing()
    {
        NoOpMainMenuSource.Instance.AddToScene(null!, null!, true);
        NoOpMainMenuSource.Instance.AddToScene(null!, null!, false);
    }

    [Fact]
    public void ContentSource_PanopticonAndExistingSources_HaveStableIds()
    {
        Assert.Equal("panopticon", ContentSource.Panopticon.Id);
        Assert.Equal("generals", ContentSource.Generals.Id);
        Assert.Equal("ee2", ContentSource.Ee2.Id);
    }

    [Fact]
    public void SubsystemLegendSource_FromInstallFile_RejectsBlankPath()
    {
        Assert.Throws<ArgumentException>(() => SubsystemLegendSource.FromInstallFile("   "));
    }

    [Fact]
    public void SubsystemLegendSource_FromBuiltInText_RejectsNullText()
    {
        Assert.Throws<ArgumentNullException>(() => SubsystemLegendSource.FromBuiltInText(null!));
    }

    [Fact]
    public void SubsystemLegendSource_FromBuiltInText_AcceptsEmptyText()
    {
        var legend = SubsystemLegendSource.FromBuiltInText(string.Empty);

        Assert.Null(legend.InstallFilePath);
        Assert.Equal(string.Empty, legend.BuiltInText);
    }

    private static void AssertGeneralsBuiltInLegend(SubsystemLegendSource legend)
    {
        Assert.Null(legend.InstallFilePath);
        Assert.NotNull(legend.BuiltInText);

        var bytes = Encoding.ASCII.GetBytes(legend.BuiltInText!);
        Assert.Equal(GeneralsLegendByteLength, bytes.Length);
        Assert.Equal(GeneralsLegendSha256, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }
}
