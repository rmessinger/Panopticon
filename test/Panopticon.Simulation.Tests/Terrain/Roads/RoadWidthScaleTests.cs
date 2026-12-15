using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Data.Map;
using Panopticon.Graphics.Shaders;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;
using Xunit;

namespace Panopticon.Tests.Terrain.Roads;

public class RoadWidthScaleTests
{
    private const float RoadWidth = 35f;
    private const float RoadWidthInTexture = 0.9f;

    [Fact]
    public void ResolveTemplate_WithoutScale_KeepsTheInstalledTemplate()
    {
        var template = Template();
        var topology = new RoadTopology();

        Assert.Same(template, topology.ResolveTemplate(template, Road(Vector3.Zero, RoadType.Start, scale: null)));
        Assert.Same(template, topology.ResolveTemplate(template, Road(Vector3.Zero, RoadType.Start, scale: 1f)));
        Assert.Empty(topology.DerivedTemplates);
    }

    [Fact]
    public void ResolveTemplate_SharesOneScaledTemplatePerScale()
    {
        var template = Template();
        var topology = new RoadTopology();

        var narrow = topology.ResolveTemplate(template, Road(Vector3.Zero, RoadType.Start, 0.4f));
        var narrowAgain = topology.ResolveTemplate(template, Road(Vector3.UnitX, RoadType.Start, 0.4f));
        var medium = topology.ResolveTemplate(template, Road(Vector3.Zero, RoadType.Start, 0.6f));

        Assert.Same(narrow, narrowAgain);
        Assert.NotSame(narrow, medium);
        Assert.Equal([narrow, medium], topology.DerivedTemplates);
        Assert.Same(template, narrow.BaseTemplate);
        Assert.Equal(RoadWidth * 0.4f, narrow.RoadWidth);
        Assert.Equal(RoadWidthInTexture, narrow.RoadWidthInTexture);
        Assert.Equal("TwoLaneDarkDotted@0.4", narrow.Name);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.5f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void ResolveTemplate_RejectsInvalidScales(float scale)
    {
        var topology = new RoadTopology();

        Assert.Throws<InvalidDataException>(() => topology.ResolveTemplate(Template(), Road(Vector3.Zero, RoadType.Start, scale)));
    }

    [Fact]
    public void ScaledSegments_JoinIntoOneNetworkOfTheScaledWidth()
    {
        var template = Template();
        var topology = new RoadTopology();
        var points = new[] { new Vector3(0, 0, 0), new Vector3(200, 0, 0), new Vector3(400, 50, 0) };

        for (var index = 1; index < points.Length; index++)
        {
            var start = Road(points[index - 1], RoadType.Start, 0.4f);
            topology.AddSegment(topology.ResolveTemplate(template, start), start, Road(points[index], RoadType.End, 0.4f));
        }

        var networks = RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template, .. topology.DerivedTemplates]));

        var network = Assert.Single(networks);
        Assert.Same(topology.DerivedTemplates.Single(), network.Template);
        var heightMap = new HeightMap(HeightMapData.Create(0, new ushort[64, 64]));
        var halfWidth = RoadWidth * 0.4f * RoadWidthInTexture / 2f;
        var straight = network.Segments.OfType<StraightRoadSegment>().First();
        var vertices = new List<RoadShaderResources.RoadVertex>();
        straight.CreateMesher(network.Template).GenerateMesh(heightMap, vertices, new List<ushort>());

        var widest = vertices.Max(vertex => DistanceToLine(vertex.Position, straight.StartPosition, straight.EndPosition));
        Assert.InRange(widest, halfWidth - 0.01f, halfWidth / StraightRoadSegmentMesher.MinimumMiterCosine + 0.01f);
    }

    private static float DistanceToLine(Vector3 point, Vector3 start, Vector3 end)
    {
        var direction = Vector2.Normalize(new Vector2(end.X - start.X, end.Y - start.Y));
        var offset = new Vector2(point.X - start.X, point.Y - start.Y);
        return System.MathF.Abs((direction.X * offset.Y) - (direction.Y * offset.X));
    }

    private static RoadTemplate Template() => new("TwoLaneDarkDotted", RoadWidth, RoadWidthInTexture);

    private static MapObject Road(Vector3 position, RoadType type, float? scale)
    {
        var road = new MapObject(position, 0, type, "TwoLaneDarkDotted");

        if (scale is { } value)
        {
            road.Properties.AddReal(RoadTemplate.GeneratedWidthScaleKey, value);
        }

        return road;
    }
}
