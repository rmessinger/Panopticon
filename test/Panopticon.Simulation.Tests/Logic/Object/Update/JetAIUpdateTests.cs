
using System.Text;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Logic.Object.Update;

public class JetAIUpdateTests : MockedGameTest
{
    [Fact]
    public void CanInstantiate()
    {
        var objectDefinition = new ObjectDefinition();
        var gameObject = new GameObject(objectDefinition, Generals.GameEngine, Generals.PlayerManager.GetPlayerByIndex(0));
        var moduleData = new JetAIUpdateModuleData();
        var update = new JetAIUpdate(gameObject, Generals.GameEngine, moduleData);
        Assert.NotNull(update);
    }

    [Fact]
    public void MinHeightAndParkingOffsetParseAsGeneralsFeetInMetres()
    {
        var moduleData = ParseJetAIBlock("MinHeight = 5\nParkingOffset = 3\nEnd\n");

        Assert.Equal(1.524f, moduleData.MinHeight, 4);
        Assert.Equal(0.9144f, moduleData.ParkingOffset, 4);
    }

    private static JetAIUpdateModuleData ParseJetAIBlock(string block)
    {
        const string path = @"Data\INI\TestJetAI.ini";
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(path, block);
        var assetStore = new AssetStore(SageGame.CncGenerals, fileSystem, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        assetStore.PushScope();
        var parser = new IniParser(fileSystem.GetFile(path)!, assetStore, SageGame.CncGenerals, new IniDataContext(), Encoding.UTF8);
        return JetAIUpdateModuleData.Parse(parser);
    }
}
