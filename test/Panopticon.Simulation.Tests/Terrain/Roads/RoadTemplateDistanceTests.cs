using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content;
using Panopticon.Data;
using Panopticon.Data.Ini;
using Panopticon.Data.Map;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Terrain.Roads;

public class RoadTemplateDistanceTests
{
    private const string RoadsIni =
        """
        Road TwoLaneDarkDotted
          Texture = TRTwoLane6.tga
          RoadWidth = 35.0
          RoadWidthInTexture = 0.9
        End
        Bridge IronSectionalDoublewide
          BridgeScale = 0.85
          TransitionEffectsHeight = 25.0
        End
        """;

    [Fact]
    public void RoadTemplate_RoadWidthConvertsAtParseBoundary()
    {
        var template = ParseRoadsIni().RoadTemplates.GetByName("TwoLaneDarkDotted");

        Assert.Equal(10.668f, template.RoadWidth, 3);
        Assert.Equal(0.9f, template.RoadWidthInTexture);
    }

    [Fact]
    public void BridgeTemplate_TransitionEffectsHeightConvertsAtParseBoundary()
    {
        var template = ParseRoadsIni().BridgeTemplates.GetByName("IronSectionalDoublewide");

        Assert.Equal(7.62f, template.TransitionEffectsHeight, 3);
        Assert.Equal(0.85f, template.BridgeScale);
    }

    [Fact]
    public void ParsedRoadTemplate_StraightMeshUsesMetricWidthAndHeightBias()
    {
        var template = ParseRoadsIni().RoadTemplates.GetByName("TwoLaneDarkDotted");
        var segment = new StraightRoadSegment(new Vector3(0f, 0f, 0f), new Vector3(60.96f, 0f, 0f));
        var heightMap = new HeightMap(HeightMapData.Create(0, new ushort[64, 64]));

        var vertices = new List<RoadShaderResources.RoadVertex>();
        segment.CreateMesher(template).GenerateMesh(heightMap, vertices, new List<ushort>());

        Assert.Equal(4, vertices.Count);
        Assert.Equal(4.8006f, vertices.Max(vertex => vertex.Position.Y), 3);
        Assert.Equal(-4.8006f, vertices.Min(vertex => vertex.Position.Y), 3);
        Assert.All(vertices, vertex => Assert.Equal(0.03048f, vertex.Position.Z, 5));
    }

    private static AssetStore ParseRoadsIni()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(@"Data\INI\Roads.ini", RoadsIni);
        var assetStore = new AssetStore(SageGame.CncGenerals, fileSystem, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        assetStore.PushScope();
        var parser = new IniParser(fileSystem.GetFile(@"Data\INI\Roads.ini")!, assetStore, SageGame.CncGenerals, new IniDataContext(), Encoding.UTF8);
        parser.ParseFile();
        return assetStore;
    }
}
