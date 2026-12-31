using System;
using System.Numerics;
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Graphics;

/// <summary>
/// Device-free checks of <see cref="SkinnedMeshBounds"/>: the posed box contains every position the skinning shader
/// draws, and uncertain inputs are reported as untrusted.
/// </summary>
public sealed class SkinnedMeshBoundsTests
{
    // Float rounding over coordinates of magnitude ~50 is far below this.
    private const float Tolerance = 1e-4f;

    private const int BoneCount = 6;
    private const int PoseCount = 60;
    private const int VertexCount = 180;

    [Fact]
    public void CpuSkinnedVertices_LieInsidePosedBounds_OverRandomPoses()
    {
        var random = new Random(1324);
        var vertices = RandomVertices(random, VertexCount);
        var bounds = SkinnedMeshBounds.Create(vertices);

        var skinning = new Matrix4x4[BoneCount];
        for (var pose = 0; pose < PoseCount; pose++)
        {
            for (var b = 0; b < BoneCount; b++)
            {
                skinning[b] = RandomSkinning(random);
            }

            Assert.True(bounds.TryGetPosedBounds(skinning, out var box), $"pose {pose} is not boundable");
            Assert.True(box.Max.X < 1e29f, $"pose {pose} returned the unbounded box");

            foreach (var vertex in vertices)
            {
                var drawn = ShaderSkinnedPosition(vertex, skinning);
                AssertInside(box, drawn, $"pose {pose}, drawn {drawn}");
            }
        }
    }

    [Fact]
    public void ZeroWeightMesh_IsTheOriginBox()
    {
        var vertices = new[]
        {
            Vertex(new Vector3(3f, 4f, 5f), 0, 0f),
            Vertex(new Vector3(-7f, 1f, 2f), 2, 0f),
        };
        var bounds = SkinnedMeshBounds.Create(vertices);

        Assert.True(bounds.TryGetPosedBounds(new Matrix4x4[1], out var box));
        Assert.True(box.Min.Length() < Tolerance && box.Max.Length() < Tolerance, $"box {box} is not at the origin");
    }

    [Fact]
    public void NaNMatrix_ReturnsUnbounded()
    {
        var bounds = SkinnedMeshBounds.Create(new[] { Vertex(new Vector3(1f, 2f, 3f), 0, 1f) });
        var skinning = new[] { Matrix4x4.Identity };
        skinning[0].M11 = float.NaN;

        Assert.False(bounds.TryGetPosedBounds(skinning, out var box));
        AssertUnbounded(box);
    }

    [Fact]
    public void NaNWeight_ReturnsUnbounded()
    {
        var bounds = SkinnedMeshBounds.Create(new[]
        {
            Vertex(new Vector3(1f, 2f, 3f), 0, 1f),
            Vertex(new Vector3(0f, 0f, 0f), 0, float.NaN),
        });

        Assert.False(bounds.TryGetPosedBounds(new[] { Matrix4x4.Identity }, out var box));
        AssertUnbounded(box);
    }

    [Fact]
    public void NonFinitePositionInWeightedSlot_ReturnsUnbounded()
    {
        var bounds = SkinnedMeshBounds.Create(new[]
        {
            Vertex(new Vector3(float.PositiveInfinity, 0f, 0f), 0, 1f),
        });

        Assert.False(bounds.TryGetPosedBounds(new[] { Matrix4x4.Identity }, out var box));
        AssertUnbounded(box);
    }

    [Fact]
    public void BoneBeyondTheSkinningMatrices_ReturnsUnbounded()
    {
        var bounds = SkinnedMeshBounds.Create(new[]
        {
            Vertex(new Vector3(1f, 0f, 0f), 0, 0.5f),
            Vertex(new Vector3(0f, 1f, 0f), 3, 0.5f),
        });

        Assert.False(bounds.TryGetPosedBounds(new Matrix4x4[2], out var box));
        AssertUnbounded(box);
    }

    [Fact]
    public void Queries_AllocateNothing()
    {
        var random = new Random(7);
        var vertices = RandomVertices(random, VertexCount);
        var bounds = SkinnedMeshBounds.Create(vertices);
        var skinning = new Matrix4x4[BoneCount];
        for (var b = 0; b < BoneCount; b++)
        {
            skinning[b] = RandomSkinning(random);
        }

        // Tiered JIT can allocate once on the measuring thread while a method is promoted. Measure in windows until one
        // is clean. A per-call allocation never produces a clean window.
        var sink = 0f;
        long allocated = long.MaxValue;
        for (var window = 0; window < 20 && allocated != 0; window++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++)
            {
                bounds.TryGetPosedBounds(skinning, out var box);
                sink += box.Max.X;
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.True(float.IsFinite(sink));
        Assert.Equal(0, allocated);
    }

    private static MeshShaderResources.MeshVertex.Basic[] RandomVertices(Random random, int count)
    {
        var vertices = new MeshShaderResources.MeshVertex.Basic[count];
        for (var i = 0; i < count; i++)
        {
            var position0 = RandomPoint(random);
            var position1 = RandomPoint(random);
            var bones = new uint[4];
            for (var k = 0; k < 4; k++)
            {
                bones[k] = (uint)random.Next(BoneCount);
            }

            // Influence patterns: four bones summing to 1.0, 0.8 and 1.2; a negative weight; all zero; two bones with
            // a secondary Position1.
            float[] weights = (i % 6) switch
            {
                0 => [0.4f, 0.3f, 0.2f, 0.1f],
                1 => [0.3f, 0.2f, 0.2f, 0.1f],
                2 => [0.5f, 0.4f, 0.2f, 0.1f],
                3 => [1.2f, -0.2f, 0f, 0f],
                4 => [0f, 0f, 0f, 0f],
                _ => [0.6f, 0.4f, 0f, 0f],
            };

            vertices[i] = new MeshShaderResources.MeshVertex.Basic
            {
                Position0 = position0,
                Position1 = position1,
                BoneIndex0 = bones[0],
                BoneIndex1 = bones[1],
                BoneIndex2 = bones[2],
                BoneIndex3 = bones[3],
                BoneWeight0 = weights[0],
                BoneWeight1 = weights[1],
                BoneWeight2 = weights[2],
                BoneWeight3 = weights[3],
            };
        }

        return vertices;
    }

    private static Matrix4x4 RandomSkinning(Random random)
    {
        var scale = new Vector3(
            Range(random, 0.5f, 1.5f),
            Range(random, 0.5f, 1.5f),
            Range(random, 0.5f, 1.5f));
        var rotation = Quaternion.CreateFromYawPitchRoll(
            Range(random, -MathF.PI, MathF.PI),
            Range(random, -MathF.PI, MathF.PI),
            Range(random, -MathF.PI, MathF.PI));
        var translation = new Vector3(
            Range(random, -20f, 20f),
            Range(random, -20f, 20f),
            Range(random, -20f, 20f));
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
    }

    // The skinning shader's sum, row-vector: the weights are not normalised.
    private static Vector3 ShaderSkinnedPosition(MeshShaderResources.MeshVertex.Basic vertex, Matrix4x4[] skinning)
    {
        return Vector3.Transform(vertex.Position0, skinning[vertex.BoneIndex0]) * vertex.BoneWeight0
            + Vector3.Transform(vertex.Position1, skinning[vertex.BoneIndex1]) * vertex.BoneWeight1
            + Vector3.Transform(vertex.Position0, skinning[vertex.BoneIndex2]) * vertex.BoneWeight2
            + Vector3.Transform(vertex.Position0, skinning[vertex.BoneIndex3]) * vertex.BoneWeight3;
    }

    private static void AssertInside(AxisAlignedBoundingBox box, Vector3 point, string context)
    {
        Assert.True(
            point.X >= box.Min.X - Tolerance && point.X <= box.Max.X + Tolerance &&
            point.Y >= box.Min.Y - Tolerance && point.Y <= box.Max.Y + Tolerance &&
            point.Z >= box.Min.Z - Tolerance && point.Z <= box.Max.Z + Tolerance,
            $"{context} outside [{box.Min}, {box.Max}]");
    }

    private static void AssertUnbounded(AxisAlignedBoundingBox box)
    {
        Assert.Equal(SkinnedMeshBounds.Unbounded.Min, box.Min);
        Assert.Equal(SkinnedMeshBounds.Unbounded.Max, box.Max);
    }

    private static MeshShaderResources.MeshVertex.Basic Vertex(Vector3 position, uint bone, float weight)
    {
        return new MeshShaderResources.MeshVertex.Basic
        {
            Position0 = position,
            Position1 = position,
            BoneIndex0 = bone,
            BoneWeight0 = weight,
        };
    }

    private static Vector3 RandomPoint(Random random)
    {
        return new Vector3(Range(random, -2f, 2f), Range(random, -2f, 2f), Range(random, -2f, 2f));
    }

    private static float Range(Random random, float min, float max)
    {
        return min + (float)random.NextDouble() * (max - min);
    }
}
