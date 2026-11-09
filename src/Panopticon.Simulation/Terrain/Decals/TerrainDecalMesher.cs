using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Graphics.Shaders;

namespace Panopticon.Terrain.Decals;

internal static class TerrainDecalMesher
{
    internal static TerrainDecalMesh BuildShadow(HeightMap heightMap, Vector2 center, Vector2 halfExtents)
    {
        var vertices = new List<RoadShaderResources.RoadVertex>();
        var indices = new List<uint>();
        var origin = heightMap.GetPosition(0, 0);
        var minX = Math.Max(center.X - halfExtents.X, origin.X);
        var minY = Math.Max(center.Y - halfExtents.Y, origin.Y);
        var maxX = Math.Min(center.X + halfExtents.X, origin.X + (heightMap.Width - 1) * HeightMap.HorizontalScale);
        var maxY = Math.Min(center.Y + halfExtents.Y, origin.Y + (heightMap.Height - 1) * HeightMap.HorizontalScale);
        if (minX >= maxX || minY >= maxY)
        {
            return new TerrainDecalMesh([], []);
        }

        var xCoordinates = GetCoordinates(minX, maxX, origin.X, heightMap.Width);
        var yCoordinates = GetCoordinates(minY, maxY, origin.Y, heightMap.Height);
        var width = (uint)xCoordinates.Length;
        for (var y = 0; y < yCoordinates.Length; y++)
        {
            for (var x = 0; x < xCoordinates.Length; x++)
            {
                var worldX = xCoordinates[x];
                var worldY = yCoordinates[y];
                var position = new Vector3(worldX, worldY,
                    heightMap.GetHeight(worldX, worldY) + heightMap.VerticalScale / 10f);
                vertices.Add(new RoadShaderResources.RoadVertex
                {
                    Position = position,
                    Normal = heightMap.GetNormal(worldX, worldY),
                    UV = new Vector2((position.X - center.X + halfExtents.X) / (2 * halfExtents.X),
                        (position.Y - center.Y + halfExtents.Y) / (2 * halfExtents.Y)),
                });
            }
        }

        for (var y = 0; y < yCoordinates.Length - 1; y++)
        {
            for (var x = 0; x < xCoordinates.Length - 1; x++)
            {
                var index = (uint)y * width + (uint)x;
                indices.AddRange([index + 1, index + width, index, index + 1, index + width + 1, index + width]);
            }
        }

        return new TerrainDecalMesh(vertices.ToArray(), indices.ToArray());
    }

    private static float[] GetCoordinates(float min, float max, float origin, int count)
    {
        var coordinates = new List<float> { min };
        var firstGridIndex = (int)MathF.Floor((min - origin) / HeightMap.HorizontalScale) + 1;
        for (var index = firstGridIndex; index < count; index++)
        {
            var coordinate = origin + index * HeightMap.HorizontalScale;
            if (coordinate >= max)
            {
                break;
            }

            coordinates.Add(coordinate);
        }

        coordinates.Add(max);
        return coordinates.ToArray();
    }

    internal static TerrainDecalMesh Build(HeightMap heightMap, IReadOnlyList<TerrainDecal> decals, Func<int, int, bool> flipped = null)
    {
        var vertices = new List<RoadShaderResources.RoadVertex>();
        var indices = new List<uint>();
        var origin = heightMap.GetPosition(0, 0);
        // Newest first matches the original alpha-overlay ordering.
        for (var decalIndex = decals.Count - 1; decalIndex >= 0; decalIndex--)
        {
            var decal = decals[decalIndex];
            var radius = decal.Radius;
            var minX = Math.Max(0, (int)MathF.Floor(SnapToTile((decal.Position.X - radius - origin.X) / HeightMap.HorizontalScale)));
            var minY = Math.Max(0, (int)MathF.Floor(SnapToTile((decal.Position.Y - radius - origin.Y) / HeightMap.HorizontalScale)));
            var maxX = Math.Min(heightMap.Width - 1, (int)MathF.Ceiling(SnapToTile((decal.Position.X + radius - origin.X) / HeightMap.HorizontalScale)));
            var maxY = Math.Min(heightMap.Height - 1, (int)MathF.Ceiling(SnapToTile((decal.Position.Y + radius - origin.Y) / HeightMap.HorizontalScale)));
            if (minX >= maxX || minY >= maxY)
            {
                continue;
            }

            var start = (uint)vertices.Count;
            var width = (uint)(maxX - minX + 1);
            var cell = new Vector2(decal.Cell % decal.Template.CellsPerRow, decal.Cell / decal.Template.CellsPerRow);
            for (var y = minY; y <= maxY; y++)
            {
                for (var x = minX; x <= maxX; x++)
                {
                    var position = heightMap.GetPosition(x, y);
                    var uv = (cell * decal.Template.CellSpacing + new Vector2(0.5f)
                        + new Vector2(position.X - decal.Position.X, position.Y - decal.Position.Y) / (2 * radius))
                        / (decal.Template.CellsPerRow + 1);
                    position.Z += heightMap.VerticalScale / 10f;
                    vertices.Add(new RoadShaderResources.RoadVertex
                    {
                        Position = position,
                        Normal = heightMap.Normals[x, y],
                        UV = uv,
                    });
                }
            }

            for (var y = minY; y < maxY; y++)
            {
                for (var x = minX; x < maxX; x++)
                {
                    var index = start + (uint)(y - minY) * width + (uint)(x - minX);
                    // Panopticon's terrain currently uses the flipped split for every cell.
                    if (flipped?.Invoke(x, y) ?? true)
                    {
                        indices.AddRange([index + 1, index + width, index, index + 1, index + width + 1, index + width]);
                    }
                    else
                    {
                        indices.AddRange([index, index + width + 1, index + width, index, index + 1, index + width + 1]);
                    }
                }
            }
        }

        return new TerrainDecalMesh(vertices.ToArray(), indices.ToArray());
    }

    // float32 conversion of exact tile multiples lands an ulp low; snapping preserves legacy tile alignment.
    private static float SnapToTile(float tile)
    {
        var nearest = MathF.Round(tile);
        return MathF.Abs(tile - nearest) <= MathF.Abs(tile) * 1e-6f ? nearest : tile;
    }
}

internal sealed record TerrainDecalMesh(RoadShaderResources.RoadVertex[] Vertices, uint[] Indices);
