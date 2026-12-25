using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics.Shaders;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;
using Xunit;

namespace Panopticon.Tests.Terrain.Roads;

public class RoadMiterTests
{
    // Fixture distances are authored in legacy units; S converts them to runtime meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;
    private const float RoadWidth = 35f * S;
    private const float RoadWidthInTexture = 0.9f;

    [Fact]
    public void OverlappingSegmentsAtSameAngle_DoNotCreateCurve()
    {
        var template = new RoadTemplate("TwoLaneDarkDotted", RoadWidth, RoadWidthInTexture);
        var topology = new RoadTopology();
        var sharedNode = Road(Vector3.Zero, RoadType.Start);
        topology.AddSegment(template, sharedNode, Road(new Vector3(200f * S, 0, 0), RoadType.End));
        topology.AddSegment(template, sharedNode, Road(new Vector3(100f * S, 0, 0), RoadType.End));

        var heightMap = new HeightMap(HeightMapData.Create(0, new ushort[64, 64]));
        var networks = RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template]));

        var segments = Assert.Single(networks).Segments.OfType<StraightRoadSegment>().ToArray();
        Assert.Equal(2, segments.Length);
        foreach (var segment in segments)
        {
            Assert.True(float.IsFinite(segment.StartPosition.X));
            Assert.True(float.IsFinite(segment.StartPosition.Y));
            Assert.True(float.IsFinite(segment.EndPosition.X));
            Assert.True(float.IsFinite(segment.EndPosition.Y));
            Assert.True(float.IsFinite(segment.Start.Position.X));
            Assert.True(float.IsFinite(segment.Start.Position.Y));
            Assert.True(float.IsFinite(segment.End.Position.X));
            Assert.True(float.IsFinite(segment.End.Position.Y));

            var vertices = new List<RoadShaderResources.RoadVertex>();
            segment.CreateMesher(template).GenerateMesh(heightMap, vertices, new List<ushort>());
            Assert.NotEmpty(vertices);
            Assert.All(vertices, vertex =>
            {
                Assert.True(float.IsFinite(vertex.Position.X));
                Assert.True(float.IsFinite(vertex.Position.Y));
                Assert.True(float.IsFinite(vertex.Position.Z));
            });
        }
    }

    [Fact]
    public void DuplicateDegenerateSegmentsSharingBothEndpoints_DoNotCreateCurve()
    {
        var template = new RoadTemplate("TwoLaneDarkDotted", RoadWidth, RoadWidthInTexture);
        var topology = new RoadTopology();
        var start = new RoadTopologyNode(Vector3.Zero);
        var end = new RoadTopologyNode(new Vector3(0.001f, 0, 0));
        topology.Nodes.Add(start);
        topology.Nodes.Add(end);
        for (var i = 0; i < 2; ++i)
        {
            var edge = new RoadTopologyEdge(template, start, RoadType.Start, end, RoadType.End, i);
            topology.Edges.Add(edge);
            start.Edges.Add(edge);
            end.Edges.Add(edge);
        }

        var heightMap = new HeightMap(HeightMapData.Create(0, new ushort[64, 64]));
        var networks = RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template]));

        var segments = Assert.Single(networks).Segments.OfType<StraightRoadSegment>().ToArray();
        Assert.Equal(2, segments.Length);
        foreach (var segment in segments)
        {
            Assert.Contains(segment.StartPosition, new[] { start.Position, end.Position });
            Assert.Contains(segment.EndPosition, new[] { start.Position, end.Position });
            Assert.Equal(0.001f, Vector3.Distance(segment.StartPosition, segment.EndPosition), 0.000001f);
            Assert.True(float.IsFinite(segment.Start.Position.X));
            Assert.True(float.IsFinite(segment.Start.Position.Y));
            Assert.True(float.IsFinite(segment.End.Position.X));
            Assert.True(float.IsFinite(segment.End.Position.Y));

            var vertices = new List<RoadShaderResources.RoadVertex>();
            segment.CreateMesher(template).GenerateMesh(heightMap, vertices, new List<ushort>());
            Assert.All(vertices, vertex =>
            {
                Assert.True(float.IsFinite(vertex.Position.X));
                Assert.True(float.IsFinite(vertex.Position.Y));
                Assert.True(float.IsFinite(vertex.Position.Z));
            });
        }
    }

    [Theory]
    [InlineData(10f, 30f)]
    [InlineData(150f, 5f)]
    [InlineData(100f, 100f)]
    [InlineData(200f, 150f)]
    public void StraightJoins_KeepEveryVertexNearItsSegment(float foldX, float foldY)
    {
        var template = new RoadTemplate("TwoLaneDarkDotted", RoadWidth, RoadWidthInTexture);
        var topology = new RoadTopology();
        topology.AddSegment(template, Road(new Vector3(0, 0, 0), RoadType.Start), Road(new Vector3(200f * S, 0, 0), RoadType.End));
        topology.AddSegment(template, Road(new Vector3(200f * S, 0, 0), RoadType.Start), Road(new Vector3(foldX * S, foldY * S, 0), RoadType.End));

        var heightMap = new HeightMap(HeightMapData.Create(0, new ushort[64, 64]));
        var halfWidth = RoadWidth * RoadWidthInTexture / 2f;
        var limit = halfWidth / StraightRoadSegmentMesher.MinimumMiterCosine;

        var network = Assert.Single(RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template])));
        var straights = network.Segments.OfType<StraightRoadSegment>().ToArray();
        Assert.Equal(2, straights.Length);
        foreach (var segment in straights)
        {
            var vertices = new List<RoadShaderResources.RoadVertex>();
            segment.CreateMesher(template).GenerateMesh(heightMap, vertices, new List<ushort>());
            var worst = vertices.Max(vertex => DistanceToSegment(vertex.Position, segment.StartPosition, segment.EndPosition));
            Assert.True(worst <= limit + 0.01f * S, $"A vertex lies {worst} meters from its segment; the miter limit is {limit}.");
        }
    }

    private static MapObject Road(Vector3 position, RoadType type) => new(position, 0, type, "TwoLaneDarkDotted");

    private static float DistanceToSegment(Vector3 point, Vector3 start, Vector3 end)
    {
        var p = new Vector2(point.X, point.Y);
        var a = new Vector2(start.X, start.Y);
        var b = new Vector2(end.X, end.Y);
        var t = Vector2.Dot(p - a, b - a) / (b - a).LengthSquared();
        return Vector2.Distance(p, a + (System.Math.Clamp(t, 0f, 1f) * (b - a)));
    }
}
