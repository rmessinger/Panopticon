using System;
using System.Collections.Generic;
using System.Globalization;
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

    [Fact]
    public void GeneratedDirtPaths_ShareTheSlopingEdgeThroughABend()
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
        var road = Mesh("DirtPath1", 6, 0);
        var sidewalk = Mesh("DirtPath1", 2, 4);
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
    public void GeneratedDirtPathBend_PreservesTheSourceCorner()
    {
        var template = new RoadTemplate("DirtPath1", RoadWidth, RoadWidthInTexture);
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
    public void GeneratedDirtPathCrossing_KeepsObliqueApproachesAtTheSourceNode()
    {
        var template = new RoadTemplate("DirtPath1", RoadWidth, RoadWidthInTexture);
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

    [Fact]
    public void RetailEndCapFlag_AtEnd_ProjectsOneCapAtTheEndpoint()
    {
        var network = SingleRoad(generated: false, RoadEndA, RoadType.Start, RoadEndB, RoadType.End | RoadType.EndCap);

        var cap = Assert.Single(network.Segments.OfType<EndCapRoadSegment>());
        Assert.Equal(RoadEndB, cap.EndPoint.Position);
    }

    [Fact]
    public void GeneratedEndCapFlag_AtEnd_ProducesNoCap()
    {
        var network = SingleRoad(generated: true, RoadEndA, RoadType.Start, RoadEndB, RoadType.End | RoadType.EndCap);

        Assert.Empty(network.Segments.OfType<EndCapRoadSegment>());
    }

    [Fact]
    public void RetailEndCapFlag_AtStart_ProjectsOneCapAtTheStartpoint()
    {
        var network = SingleRoad(generated: false, RoadEndA, RoadType.Start | RoadType.EndCap, RoadEndB, RoadType.End);

        var cap = Assert.Single(network.Segments.OfType<EndCapRoadSegment>());
        Assert.Equal(RoadEndA, cap.EndPoint.Position);
    }

    [Fact]
    public void GeneratedEndCapFlag_AtStart_ProducesNoCap()
    {
        var network = SingleRoad(generated: true, RoadEndA, RoadType.Start | RoadType.EndCap, RoadEndB, RoadType.End);

        Assert.Empty(network.Segments.OfType<EndCapRoadSegment>());
    }

    [Fact]
    public void RetailIsolatedSegment_WithCapFlagsAtBothEnds_ProjectsOneCap()
    {
        var network = SingleRoad(generated: false, RoadEndA, RoadType.Start | RoadType.EndCap, RoadEndB, RoadType.End | RoadType.EndCap);

        var cap = Assert.Single(network.Segments.OfType<EndCapRoadSegment>());
        Assert.Equal(RoadEndB, cap.EndPoint.Position);
    }

    [Fact]
    public void GeneratedIsolatedSegment_WithCapFlagsAtBothEnds_ProducesNoCapAndFlushEnds()
    {
        var network = SingleRoad(generated: true, RoadEndA, RoadType.Start | RoadType.EndCap, RoadEndB, RoadType.End | RoadType.EndCap);

        Assert.Empty(network.Segments.OfType<EndCapRoadSegment>());
        var road = Assert.Single(network.Segments.OfType<StraightRoadSegment>());
        Assert.Null(road.Start.To);
        Assert.Null(road.End.To);
    }

    [Fact]
    public void GeneratedEndCapFlag_MeshStaysWithinTheRoadEndpoints()
    {
        var network = SingleRoad(generated: true, RoadEndA, RoadType.Start, RoadEndB, RoadType.End | RoadType.EndCap);

        var vertices = new List<RoadShaderResources.RoadVertex>();
        var indices = new List<uint>();
        GeneratedRoadMesher.Build(network, new HeightMap(HeightMapData.Create(0, new ushort[64, 64])), vertices, indices);

        Assert.NotEmpty(indices);
        Assert.All(vertices, v => Assert.InRange(v.Position.X, RoadEndA.X - 0.001f, RoadEndB.X + 0.001f));
    }

    private static readonly Vector3 RoadEndA = new(10, 30, 0);
    private static readonly Vector3 RoadEndB = new(90, 30, 0);

    private static RoadNetwork SingleRoad(bool generated, Vector3 a, RoadType startType, Vector3 b, RoadType endType)
    {
        var template = new RoadTemplate("TwoLaneDarkDotted", RoadWidth, RoadWidthInTexture);
        var topology = new RoadTopology { IsGeneratedMap = generated };
        topology.AddSegment(template, Road(a, startType), Road(b, endType));
        return Assert.Single(RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template])));
    }

    [Theory]
    [InlineData("TwoLaneDarkDotted", 1f)]
    [InlineData("TwoLaneDarkDotted", 0.5f)]
    [InlineData("Sidewalk", 1f)]
    public void GeneratedOrdinaryTemplate_Bend_MatchesRetailSegments(string name, float scale)
    {
        var retail = DescribeNetwork(OrdinaryBend(name, scale, generated: false));
        Assert.Contains(retail, line => line.StartsWith(nameof(CurvedRoadSegment) + " ", StringComparison.Ordinal));

        Assert.Equal(retail, DescribeNetwork(OrdinaryBend(name, scale, generated: true)));
    }

    [Theory]
    [InlineData("TwoLaneDarkDotted", 1f)]
    [InlineData("TwoLaneDarkDotted", 0.5f)]
    [InlineData("Sidewalk", 1f)]
    public void GeneratedOrdinaryTemplate_Crossing_MatchesRetailSegments(string name, float scale)
    {
        var retail = DescribeNetwork(OrdinaryCrossing(name, scale, generated: false));
        Assert.Contains(retail, line => line.StartsWith(nameof(CrossingRoadSegment) + " ", StringComparison.Ordinal));

        Assert.Equal(retail, DescribeNetwork(OrdinaryCrossing(name, scale, generated: true)));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    public void RetailDirtPath_Bend_KeepsTheFixedCurve(float scale)
    {
        var network = OrdinaryBend("DirtPath1", scale, generated: false);

        Assert.Contains(network.Segments, s => s is CurvedRoadSegment);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    public void GeneratedDirtPath_Bend_DropsTheFixedCurveAndFitsTheSourceCorner(float scale)
    {
        var network = OrdinaryBend("DirtPath1", scale, generated: true);
        var corner = new Vector3(50, 30, 0);

        Assert.DoesNotContain(network.Segments, s => s is CurvedRoadSegment);
        var straights = network.Segments.OfType<StraightRoadSegment>().ToArray();
        Assert.Equal(2, straights.Length);
        Assert.Contains(straights, s => s.EndPosition == corner);
        Assert.Contains(straights, s => s.StartPosition == corner);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.5f)]
    public void GeneratedDirtPathBend_AtForeignJunction_MatchesRetailCurve(float scale)
    {
        var retailDirt = Assert.Single(ForeignJunction(generated: false, scale), n => n.Template.BaseTemplate?.Name is "DirtPath1" || n.Template.Name == "DirtPath1");
        var generatedDirt = Assert.Single(ForeignJunction(generated: true, scale), n => n.Template.BaseTemplate?.Name is "DirtPath1" || n.Template.Name == "DirtPath1");

        Assert.Contains(retailDirt.Segments, s => s is CurvedRoadSegment);
        Assert.Equal(DescribeNetwork(retailDirt), DescribeNetwork(generatedDirt));
    }

    [Fact]
    public void GeneratedDirtPathEnd_AtSingleForeignEdge_StaysFlushAsInRetail()
    {
        var retail = DescribeNetwork(Assert.Single(JoinedEndOnly(generated: false), n => n.Template.Name == "DirtPath1"));
        var generated = DescribeNetwork(Assert.Single(JoinedEndOnly(generated: true), n => n.Template.Name == "DirtPath1"));

        Assert.Equal(retail, generated);
    }

    private static RoadNetwork[] ForeignJunction(bool generated, float scale)
    {
        var dirt = Template("DirtPath1", scale);
        var asphalt = Template("TwoLaneDarkDotted", 1f);
        var topology = new RoadTopology { IsGeneratedMap = generated };
        var node = new Vector3(50, 30, 0);
        topology.AddSegment(dirt, Road(new(10, 30, 0), RoadType.Start), Road(node, RoadType.End));
        topology.AddSegment(dirt, Road(node, RoadType.Start), Road(new(90, 60, 0), RoadType.End));
        topology.AddSegment(asphalt, Road(new(50, 0, 0), RoadType.Start), Road(node, RoadType.End));
        return RoadNetwork.BuildNetworks(topology, new RoadTemplateList([dirt, asphalt])).ToArray();
    }

    private static RoadNetwork[] JoinedEndOnly(bool generated)
    {
        var dirt = Template("DirtPath1", 1f);
        var asphalt = Template("TwoLaneDarkDotted", 1f);
        var topology = new RoadTopology { IsGeneratedMap = generated };
        var node = new Vector3(50, 30, 0);
        topology.AddSegment(dirt, Road(new(10, 30, 0), RoadType.Start), Road(node, RoadType.End));
        topology.AddSegment(asphalt, Road(node, RoadType.Start), Road(new(90, 60, 0), RoadType.End));
        return RoadNetwork.BuildNetworks(topology, new RoadTemplateList([dirt, asphalt])).ToArray();
    }

    private static RoadTemplate Template(string name, float scale)
    {
        var template = new RoadTemplate(name, RoadWidth, RoadWidthInTexture);
        return scale == 1f ? template : template.WithWidthScale(scale);
    }

    private static RoadNetwork OrdinaryBend(string name, float scale, bool generated)
    {
        var template = Template(name, scale);
        var topology = new RoadTopology { IsGeneratedMap = generated };
        var corner = new Vector3(50, 30, 0);
        topology.AddSegment(template, Road(new(10, 30, 0), RoadType.Start), Road(corner, RoadType.End));
        topology.AddSegment(template, Road(corner, RoadType.Start), Road(new(90, 60, 0), RoadType.End));
        return Assert.Single(RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template])));
    }

    private static RoadNetwork OrdinaryCrossing(string name, float scale, bool generated)
    {
        var template = Template(name, scale);
        var topology = new RoadTopology { IsGeneratedMap = generated };
        var node = new Vector3(60, 60, 0);
        foreach (var end in new Vector3[] { new(20, 60, 0), new(100, 60, 0), new(80, 100, 0) })
        {
            topology.AddSegment(template, Road(node, RoadType.Start), Road(end, RoadType.End));
        }

        return Assert.Single(RoadNetwork.BuildNetworks(topology, new RoadTemplateList([template])));
    }

    // Order-independent description: segment type, its own endpoints, and what each endpoint connects to.
    private static string[] DescribeNetwork(RoadNetwork network) =>
        network.Segments
            .Select(s => $"{s.GetType().Name} {s.Type} {Format(s.StartPosition)} {Format(s.EndPosition)} "
                + string.Join(";", s.EndPoints.Select(p => $"{Format(p.Position)}->{p.To?.GetType().Name ?? "null"}")))
            .Order()
            .ToArray();

    private static string Format(Vector3 v) =>
        string.Join(",", v.X.ToString("R", CultureInfo.InvariantCulture), v.Y.ToString("R", CultureInfo.InvariantCulture), v.Z.ToString("R", CultureInfo.InvariantCulture));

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
