using System;
using System.IO;
using System.Text;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.ModsBuiltIn;

public class DefinitionUserDataTests
{
    [Fact]
    public void GeneralsAndZeroHour_KeepTheirUserDataFolderNames()
    {
        Assert.Equal("Command and Conquer Generals Data", GeneralsDefinition.Instance.UserDataLeafName);
        Assert.Equal("Command and Conquer Generals Zero Hour Data", GeneralsZeroHourDefinition.Instance.UserDataLeafName);
        Assert.Equal("Command and Conquer Generals Data", GameDefinition.FromGame(SageGame.CncGenerals).UserDataLeafName);
    }

    [Fact]
    public void TitlesWithoutAName_ReadGameData()
    {
        IGameDefinition bfme = BfmeDefinition.Instance;
        Assert.Null(bfme.UserDataLeafName);
    }

    [Fact]
    public void EngineContent_NoLongerDeclaresAUserDataName()
    {
        var entry = PanopticonEngineContent.CreateFileSystem().GetFile(@"Data\INI\GameData.ini")
            ?? throw new InvalidOperationException("Engine file missing: Data\\INI\\GameData.ini");
        string text;
        using (var stream = entry.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            text = Encoding.ASCII.GetString(buffer.ToArray());
        }

        Assert.DoesNotContain("UserDataLeafName", text);
        Assert.Contains("PartitionCellSize", text);
    }
}
