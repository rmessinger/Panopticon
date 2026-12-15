using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

internal static class SedanBuildingTexturesProofSurfaces
{
    private const int FrameSize = 1600;
    private const byte WallClass = 1;
    private const byte RoofClass = 2;

    // Mesh chunks are package geometry in legacy game units; the camera takes meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    public static byte[] Classify(
        IReadOnlyList<BuildingMeshChunk> chunks,
        Matrix4x4 viewProjection,
        Func<Vector3, Vector3> worldToScreen,
        out bool manualProjectionAgrees)
    {
        var classes = new byte[FrameSize * FrameSize];
        var depth = Enumerable.Repeat(float.PositiveInfinity, classes.Length).ToArray();
        var sanityCount = 0;
        manualProjectionAgrees = true;

        foreach (var segment in chunks.SelectMany(chunk => chunk.Segments))
        {
            var category = segment.MaterialVariant < 4 ? WallClass : RoofClass;
            foreach (var vertex in segment.Vertices)
            {
                if (category == WallClass && sanityCount < 50)
                {
                    var point = new Vector3((float)vertex.X * S, (float)vertex.Y * S, (float)vertex.Z * S);
                    var clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
                    if (clip.W > 0.01f)
                    {
                        var screen = worldToScreen(point);
                        var manualX = ((clip.X / clip.W * 0.5f) + 0.5f) * FrameSize;
                        var manualY = (1f - ((clip.Y / clip.W * 0.5f) + 0.5f)) * FrameSize;
                        manualProjectionAgrees &= MathF.Abs(screen.X - manualX) <= 0.01f
                            && MathF.Abs(screen.Y - manualY) <= 0.01f;
                        sanityCount++;
                    }
                }
            }

            for (var index = 0; index < segment.Indices.Count; index += 3)
            {
                var a = Project(segment.Vertices[(int)segment.Indices[index]], viewProjection, worldToScreen);
                var b = Project(segment.Vertices[(int)segment.Indices[index + 1]], viewProjection, worldToScreen);
                var c = Project(segment.Vertices[(int)segment.Indices[index + 2]], viewProjection, worldToScreen);
                if (!a.Valid || !b.Valid || !c.Valid)
                {
                    continue;
                }

                Rasterize(classes, depth, a, b, c, category);
            }
        }

        Assert.Equal(50, sanityCount);
        Assert.True(manualProjectionAgrees, "Manual viewport projection did not agree with WorldToScreenPoint within 0.01 pixels.");
        return classes;
    }

    private static Projected Project(BuildingVertex vertex, Matrix4x4 viewProjection, Func<Vector3, Vector3> worldToScreen)
    {
        var point = new Vector3((float)vertex.X * S, (float)vertex.Y * S, (float)vertex.Z * S);
        var clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
        var screen = worldToScreen(point);
        return new Projected(screen.X, screen.Y, screen.Z, clip.W, clip.W > 0.01f && screen.Z is >= 0f and <= 1f);
    }

    private static void Rasterize(byte[] classes, float[] depth, Projected a, Projected b, Projected c, byte category)
    {
        var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
        var maxX = Math.Min(FrameSize - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
        var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
        var maxY = Math.Min(FrameSize - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
        if (minX > maxX || minY > maxY)
        {
            return;
        }

        var area = Edge(a.X, a.Y, b.X, b.Y, c.X, c.Y);
        if (MathF.Abs(area) < 1e-8f)
        {
            return;
        }

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var px = x + 0.5f;
                var py = y + 0.5f;
                var wa = Edge(b.X, b.Y, c.X, c.Y, px, py) / area;
                var wb = Edge(c.X, c.Y, a.X, a.Y, px, py) / area;
                var wc = Edge(a.X, a.Y, b.X, b.Y, px, py) / area;
                if (wa < -1e-4f || wb < -1e-4f || wc < -1e-4f)
                {
                    continue;
                }

                var reciprocalW = (wa / a.W) + (wb / b.W) + (wc / c.W);
                if (reciprocalW <= 0f)
                {
                    continue;
                }

                var z = 1f / reciprocalW;
                var pixel = (y * FrameSize) + x;
                if (z < depth[pixel])
                {
                    depth[pixel] = z;
                    classes[pixel] = category;
                }
            }
        }
    }

    private static float Edge(float ax, float ay, float bx, float by, float px, float py) =>
        ((px - ax) * (by - ay)) - ((py - ay) * (bx - ax));

    private readonly record struct Projected(float X, float Y, float Z, float W, bool Valid);
}
