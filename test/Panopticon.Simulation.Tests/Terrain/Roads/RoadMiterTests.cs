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
    public void GeneratedRoadAndSidewalk_ShareTheSlopingEdgeThroughABend()
    {
        var elevations = new ushort[64, 64];
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                elevations[x, y] = (ushort)(2 * y + x % 3);
            }
        }
        var map = new HeightMap(HeightMapData.Create(0, elevations));
        var road = Mesh("TwoLaneDarkDotted", 6, 0);
        var sidewalk = Mesh("Sidewalk", 2, 4);
        // The outgoing tangent is (0.8, 0.6), so the miter shifts by one third of the offset.
        var seam = new Vector2(49, 33);
        var roadCorner = Corner(road);
        var sidewalkCorner = Corner(sidewalk);
        Assert.True(roadCorner.Length >= 2);
        Assert.True(sidewalkCorner.Length >= 2);
        Assert.All(roadCorner.Concat(sidewalkCorner), v =>
            Assert.InRange(Vector3.Distance(v.Position, roadCorner[0].Position), 0, 0.0001f));
        Assert.Contains(road, v => v.Position.Z > roadCorner[0].Position.Z + 0.1f && v.Position.X < 49);
        Assert.Contains(road, v => v.Position.Z < roadCorner[0].Position.Z - 0.1f && v.Position.X < 49);

        RoadShaderResources.RoadVertex[] Corner(List<RoadShaderResources.RoadVertex> mesh) =>
            mesh.Where(v => Vector2.Distance(new(v.Position.X, v.Position.Y), seam) < 0.0001f).ToArray();

        List<RoadShaderResources.RoadVertex> Mesh(string name, float width, float offset)
        {
            var template = new RoadTemplate(name, width / RoadWidthInTexture, RoadWidthInTexture);
            var topology = new RoadTopology { IsGeneratedMap = true };
            var corner = new Vector3(50 - offset / 3, 30 + offset, 0);
            topology.AddSegment(template, Road(new(10, 30 + offset, 0), RoadType.Start), Road(corner, RoadType.End));
            topology.AddSegment(template, Road(corner, RoadType.Start), Road(new(90 - 0.6f * offset, 60 + 0.8f * offset, 0), RoadType.End));
            var network = Assert.Single(RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template])));
            var vertices = new List<RoadShaderResources.RoadVertex>();
            GeneratedRoadMesher.Build(network, map, vertices, []);
            return vertices;
        }
    }

    [Fact]
    public void GeneratedBend_PreservesTheSourceCornerUsedBySidewalkOffsets()
    {
        var template = new RoadTemplate("TwoLaneDarkDotted", RoadWidth, RoadWidthInTexture);
        var topology = new RoadTopology { IsGeneratedMap = true };
        var corner = new Vector3(50, 30, 0);
        topology.AddSegment(template, Road(new(10, 30, 0), RoadType.Start), Road(corner, RoadType.End));
        topology.AddSegment(template, Road(corner, RoadType.Start), Road(new(90, 60, 0), RoadType.End));

        var network = Assert.Single(RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template])));
        Assert.Equal(2, network.Segments.Count);
        Assert.Equal(corner, network.Segments[0].EndPosition);
        Assert.Equal(corner, network.Segments[1].StartPosition);

        var vertices = new List<RoadShaderResources.RoadVertex>();
        GeneratedRoadMesher.Build(network, new HeightMap(HeightMapData.Create(0, new ushort[64, 64])), vertices, []);
        var stripe = vertices.Where(v => v.Position.X == corner.X && v.Position.Y == corner.Y).ToArray();
        Assert.True(stripe.Length >= 4);
        Assert.All(stripe, v =>
        {
            Assert.Equal(40 / (4 * RoadWidth), v.UV.X, 5);
            Assert.Equal(stripe[0].UV.Y, v.UV.Y, 5);
        });
    }

    [Fact]
    public void GeneratedCrossing_KeepsObliqueApproachesAtTheSourceNode()
    {
        var template = new RoadTemplate("TwoLaneDarkDotted", RoadWidth, RoadWidthInTexture);
        var topology = new RoadTopology { IsGeneratedMap = true };
        var node = new Vector3(60, 60, 0);
        foreach (var end in new Vector3[] { new(20, 60, 0), new(100, 60, 0), new(80, 100, 0) })
        {
            topology.AddSegment(template, Road(node, RoadType.Start), Road(end, RoadType.End));
        }
        var network = Assert.Single(RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template])));
        var arms = network.Segments.OfType<StraightRoadSegment>().ToArray();
        Assert.Equal(3, arms.Length);
        Assert.All(arms, arm => Assert.True(arm.StartPosition == node || arm.EndPosition == node));
        var vertices = new List<RoadShaderResources.RoadVertex>();
        var indices = new List<uint>();
        GeneratedRoadMesher.Build(network, new HeightMap(HeightMapData.Create(0, new ushort[64, 64])), vertices, indices);
        Assert.NotEmpty(indices);
        Assert.All(indices, i => Assert.InRange(i, 0u, (uint)vertices.Count - 1));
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
