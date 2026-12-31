using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Terrain.Overlays;
using Vertex = Panopticon.Graphics.Shaders.RoadShaderResources.RoadVertex;

namespace Panopticon.Terrain.Roads;

internal static class GeneratedRoadMesher
{
    internal static void Build(RoadNetwork network, HeightMap map, List<Vertex> vertices, List<uint> indices)
    {
        var source = new List<Vertex>();
        var triangles = new List<ushort>();
        var phases = new Dictionary<StraightRoadSegment, float>();
        var repeat = 4 * network.Template.RoadWidth;
        // AlignOrientation orders each chain. Accumulate texture distance from the open end
        // first, then start any remaining closed loops at their first source edge.
        var straights = network.Segments.OfType<StraightRoadSegment>();
        foreach (var first in straights.OrderBy(s => s.Start.To is StraightRoadSegment))
        {
            var phase = 0f;
            for (var s = first; s != null && phases.TryAdd(s, phase); s = s.End.To as StraightRoadSegment)
            {
                phase += Vector2.Distance(XY(s.StartPosition), XY(s.EndPosition)) / repeat;
            }
        }

        foreach (var segment in network.Segments.OrderBy(s => s.Type))
        {
            source.Clear();
            triangles.Clear();
            if (segment is CrossingRoadSegment crossing)
            {
                AddCorners(crossing, network.Template, source, triangles);
            }
            else if (segment is StraightRoadSegment straight && XY(straight.StartPosition) != XY(straight.EndPosition))
            {
                AddRibbon(straight, network.Template, phases[straight], source, triangles);
            }
            else
            {
                segment.CreateMesher(network.Template).GenerateMesh(map, source, triangles);
            }

            for (var i = 0; i < triangles.Count; i += 3)
            {
                var a = source[triangles[i]];
                var b = source[triangles[i + 1]];
                var c = source[triangles[i + 2]];
                var ab = XY(b.Position - a.Position);
                var ac = XY(c.Position - a.Position);
                var area = Cross(ab, ac);
                if (MathF.Abs(area) < 1e-8f)
                {
                    continue;
                }

                var piece = TerrainOverlayMesher.DrapeTriangle(map, a.Position, b.Position, c.Position);
                var offset = (uint)vertices.Count;
                foreach (var point in piece.Vertices)
                {
                    var v = point;
                    var ap = XY(v.Position - a.Position);
                    v.UV = a.UV + (b.UV - a.UV) * (Cross(ap, ac) / area) + (c.UV - a.UV) * (Cross(ab, ap) / area);
                    v.Position.Z += 0.03f;
                    vertices.Add(v);
                }

                foreach (var index in piece.Indices)
                {
                    indices.Add(offset + index);
                }
            }
        }
    }

    private static void AddCorners(CrossingRoadSegment crossing, RoadTemplate template,
        List<Vertex> vertices, List<ushort> indices)
    {
        var center = XY(crossing.Position);
        var half = template.RoadWidth * template.RoadWidthInTexture / 2;
        var tile = TextureAtlas.ForRoadWidth(template.RoadWidthInTexture)[RoadTextureType.Straight];
        var lane = float.Lerp(tile.TopLeft.Y, tile.BottomLeft.Y, 0.25f);
        var arms = crossing.EndPoints.Select(p => -XY(p.IncomingDirection))
            .Where(d => d.LengthSquared() > 0)
            .OrderBy(d => MathF.Atan2(d.Y, d.X)).ToArray();
        for (var i = 0; i < arms.Length; i++)
        {
            var first = arms[i];
            var next = arms[(i + 1) % arms.Length];
            var a = Vector2.Normalize(first);
            var b = Vector2.Normalize(next);
            var sine = Cross(a, b);
            if (sine <= 0.001f)
            {
                continue;
            }

            // Bevel the inside corner only where both road edges reach their intersection.
            var distance = half * (1 + Vector2.Dot(a, b)) / sine;
            var reach = MathF.Min(half * 0.8f, 0.45f * MathF.Min(first.Length(), next.Length()) - distance);
            if (reach <= 0)
            {
                continue;
            }

            var corner = center + a * distance + new Vector2(-a.Y, a.X) * half;
            Add(corner);
            Add(corner + a * reach);
            Add(corner + b * reach);
        }

        void Add(Vector2 position)
        {
            indices.Add((ushort)vertices.Count);
            vertices.Add(new Vertex { Position = new(position, 0), UV = new(0.25f, lane) });
        }
    }

    private static void AddRibbon(StraightRoadSegment road, RoadTemplate template, float phase,
        List<Vertex> vertices, List<ushort> indices)
    {
        var a = XY(road.StartPosition);
        var b = XY(road.EndPosition);
        var length = Vector2.Distance(a, b);
        var tangent = (b - a) / length;
        var normal = new Vector2(-tangent.Y, tangent.X);
        var half = template.RoadWidth * template.RoadWidthInTexture / 2;
        var repeat = 4 * template.RoadWidth;
        var tile = TextureAtlas.ForRoadWidth(template.RoadWidthInTexture)[RoadTextureType.Straight];
        var start = Corner(road.Start, tangent);
        var end = Corner(road.End, -tangent);
        var from = road.Start.To is CrossingRoadSegment ? MathF.Min(length * 0.45f, half * 1.5f) : 0;
        var to = road.End.To is CrossingRoadSegment ? MathF.Min(length * 0.45f, half * 1.5f) : 0;
        var leftA = a + from * tangent + start;
        var rightA = a + from * tangent - start;
        var leftB = b - to * tangent + end;
        var rightB = b - to * tangent - end;
        var u0 = phase + from / repeat;
        var u1 = phase + (length - to) / repeat;
        var top = tile.TopLeft.Y;
        var bottom = tile.BottomLeft.Y;
        Add(leftA, u0, top);
        Add(rightA, u0, bottom);
        Add(leftB, u1, top);
        Add(rightB, u1, bottom);
        // A diagonal across the full width would shift the stripe on an asymmetric miter.
        Add(a + from * tangent, u0, (top + bottom) / 2);
        Add(b - to * tangent, u1, (top + bottom) / 2);
        indices.AddRange([0, 4, 5, 0, 5, 2, 4, 1, 3, 4, 3, 5]);
        if (from > 0)
        {
            Mouth(a, tangent, leftA, rightA, u0);
        }

        if (to > 0)
        {
            Mouth(b, -tangent, rightB, leftB, u1);
        }

        Vector2 Corner(RoadSegmentEndPoint point, Vector2 outward)
        {
            if (point.To is StraightRoadSegment other)
            {
                var away = XY(other.StartPosition == point.Position ? other.EndPosition : other.StartPosition) - XY(point.Position);
                var direction = Vector2.Normalize(away);
                var denominator = 1 - Vector2.Dot(outward, direction);
                if (denominator > 0.0001f)
                {
                    var miter = normal + outward * (Vector2.Dot(direction, normal) / denominator);
                    // Both sides of a join use the shorter link to prevent inverted inner edges.
                    var reach = MathF.Abs(Vector2.Dot(miter, outward)) * half;
                    var limit = 0.45f * MathF.Min(length, away.Length());
                    var scale = MathF.Min(1, 2 / miter.Length());
                    if (reach > limit)
                    {
                        scale = MathF.Min(scale, limit / reach);
                    }

                    return half * scale * miter;
                }
            }

            return half * normal;
        }

        void Mouth(Vector2 center, Vector2 outward, Vector2 left, Vector2 right, float u)
        {
            // Stop markings at the junction. The unmarked surface extends to the source node.
            var across = new Vector2(-outward.Y, outward.X) * half;
            var index = (ushort)vertices.Count;
            var lane = top + (bottom - top) * 0.25f;
            Add(left, u, lane);
            Add(right, u, lane);
            Add(center + across, u + half / repeat, lane);
            Add(center - across, u + half / repeat, lane);
            indices.AddRange([index, (ushort)(index + 1), (ushort)(index + 3), index, (ushort)(index + 3), (ushort)(index + 2)]);
        }

        void Add(Vector2 p, float u, float v) => vertices.Add(new Vertex { Position = new(p, 0), UV = new(u, v) });
    }

    private static Vector2 XY(Vector3 v) => new(v.X, v.Y);
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
