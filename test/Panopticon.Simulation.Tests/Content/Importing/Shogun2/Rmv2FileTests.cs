using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Reader tests over synthetic RMV2 streams. Field offsets follow deep dive section 3.
/// </summary>
public sealed class Rmv2FileTests
{
    private const string Path = @"rigidmodels\test\synthetic.rigid_model_v2";

    [Fact]
    public void Version0_ReadsLodMeshAndDeclaredTail()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            12,
            SyntheticRmv2Builder.Concat(
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(1, 2, 3, 1), new Vector2(0.25f, 0.5f)),
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(4, 5, 6, 1), new Vector2(0.75f, 0.0f)),
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(7, 8, 9, 1), new Vector2(1.0f, 1.0f))),
            0, 1, 2) with
        {
            ModelName = "body",
            TextureSlots = new[] { "rigidmodels/test/textures/body" },
            Tail = SyntheticRmv2Builder.DeclaredTail("burning=off;"),
        };

        var file = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(0, "ignored", new[] { mesh })), Path);

        Assert.Equal(0u, file.Version);
        Assert.Equal(string.Empty, file.SkeletonName);
        Assert.Single(file.Lods);

        var lod = file.Lods[0];
        Assert.Equal(1u, lod.MeshCount);
        Assert.Equal(32u, lod.FirstMeshOffset);
        Assert.Equal(100.0f, lod.LodDistance);

        var read = lod.Meshes[0];
        Assert.Equal("body", read.ModelName);
        Assert.Equal("rigidmodels/test/textures/body", read.TextureSlots[0]);
        Assert.Equal("burning=off;", read.ConditionText);
        Assert.Equal(172, read.Tail.Length);
        Assert.Null(read.Pivot);
        Assert.Null(read.ShaderName);
        Assert.Equal(12, read.Stride);
        Assert.Equal(Rmv2VertexLayout.Half12, read.Layout);
        Assert.Equal(new ushort[] { 0, 1, 2 }, read.Indices);
        Assert.Equal(new Vector3(1, 2, 3), read.Vertices[0].Position);
        Assert.Equal(new Vector3(7, 8, 9), read.Vertices[2].Position);
        Assert.Equal(new Vector2(0.25f, 0.5f), read.Vertices[0].TextureCoordinates0);
        Assert.Null(read.Vertices[0].Normal);
    }

    [Fact]
    public void Version0_MaterialId7_IsOneTexturePathWithNoName()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            12,
            SyntheticRmv2Builder.Stride12Vertex(new Vector4(0, 0, 0, 1), Vector2.Zero),
            0, 0, 0) with
        {
            MaterialId = 7,
            TextureSlots = new[] { "rigidmodels/test/textures/path7" },
        };

        var file = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(0, "", new[] { mesh })), Path);
        var read = file.Lods[0].Meshes[0];

        Assert.Equal(7, read.MaterialId);
        Assert.Equal(string.Empty, read.ModelName);
        Assert.Equal("rigidmodels/test/textures/path7", read.TextureSlots[0]);
        Assert.Empty(read.Tail);
        Assert.Null(read.ConditionText);
    }

    [Fact]
    public void Version1_ReadsSkeletonNameAndPivotTail()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            32,
            SyntheticRmv2Builder.Stride32Vertex(
                new Vector3(0.5f, -1.0f, 2.0f),
                new Vector3(0.0f, 0.0f, 1.0f),
                new Vector3(1.0f, 0.0f, 0.0f),
                new Vector3(0.0f, 1.0f, 0.0f),
                new Vector2(0.125f, 0.875f),
                new Vector2(0.5f, 0.25f))) with
        {
            MaterialId = 54,
            ModelName = "pivoted",
            TextureSlots = new[] { "rigidmodels/test/textures/pivoted" },
            Tail = SyntheticRmv2Builder.PivotTail(new Vector3(10.0f, 20.0f, 30.0f)),
        };

        var file = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(1, "armstrong_gun.anim", new[] { mesh })), Path);

        Assert.Equal(1u, file.Version);
        Assert.Equal("armstrong_gun.anim", file.SkeletonName);
        Assert.Equal(548u, file.Lods[0].FirstMeshOffset);

        var read = file.Lods[0].Meshes[0];
        Assert.Equal("pivoted", read.ModelName);
        Assert.Null(read.ShaderName);
        Assert.Equal(new Vector3(10.0f, 20.0f, 30.0f), read.Pivot);
        Assert.Null(read.ConditionText);
        Assert.Equal(Rmv2VertexLayout.Half32, read.Layout);
        Assert.Equal(new Vector2(0.125f, 0.875f), read.Vertices[0].TextureCoordinates0);
        Assert.Equal(new Vector2(0.5f, 0.25f), read.Vertices[0].TextureCoordinates1);
        Assert.Equal(new Vector3(0.5f, -1.0f, 2.0f), read.Vertices[0].Position);
    }

    [Fact]
    public void FourByteTail_BindsBoneIndex_NegativeAndPivotTailsDoNot()
    {
        var vertex = SyntheticRmv2Builder.Stride32Vertex(
            new Vector3(0.5f, -1.0f, 2.0f),
            new Vector3(0.0f, 0.0f, 1.0f),
            new Vector3(1.0f, 0.0f, 0.0f),
            new Vector3(0.0f, 1.0f, 0.0f),
            new Vector2(0.125f, 0.875f),
            new Vector2(0.5f, 0.25f));
        SyntheticRmv2Mesh Mesh(string modelName, byte[] tail) => SyntheticRmv2Mesh.FromBlock(32, vertex) with
        {
            MaterialId = 54,
            ModelName = modelName,
            TextureSlots = new[] { $"rigidmodels/test/textures/{modelName}" },
            Tail = tail,
        };

        var meshes = new[]
        {
            Mesh("bound", SyntheticRmv2Builder.BoneTail(3)),
            Mesh("negative", SyntheticRmv2Builder.BoneTail(-1)),
            Mesh("pivot", SyntheticRmv2Builder.PivotTail(new Vector3(1.0f, 2.0f, 3.0f))),
        };

        var file = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(1, "armstrong_gun.anim", new[] { meshes })), Path);

        Assert.Equal(3, file.Lods[0].Meshes[0].BoneIndex);
        Assert.Null(file.Lods[0].Meshes[1].BoneIndex);
        Assert.Null(file.Lods[0].Meshes[2].BoneIndex);
        Assert.Equal(new Vector3(1.0f, 2.0f, 3.0f), file.Lods[0].Meshes[2].Pivot);
    }

    [Fact]
    public void Version2_ReadsShaderNameAndByteVectorsInZYXOrder()
    {
        var normal = new Vector3(0.6f, 0.8f, 0.0f);
        var mesh = SyntheticRmv2Mesh.FromBlock(
            32,
            SyntheticRmv2Builder.Stride32Vertex(
                new Vector3(1, 1, 1),
                normal,
                new Vector3(0.0f, 1.0f, 0.0f),
                new Vector3(0.0f, 0.0f, 1.0f),
                Vector2.Zero,
                Vector2.One),
            0, 0, 0) with
        {
            ModelName = "gun",
            TextureSlots = new[] { "rigidmodels/artillery/textures/armstrong_gun", string.Empty },
        };

        var file = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(2, "skel", new[] { mesh })), Path);

        Assert.Equal(2u, file.Version);
        Assert.Equal("skel", file.SkeletonName);

        var read = file.Lods[0].Meshes[0];
        Assert.Equal("rigid_default", read.ShaderName);
        Assert.Equal("gun", read.ModelName);
        Assert.Equal("rigidmodels/artillery/textures/armstrong_gun", read.TextureSlots[0]);
        Assert.Equal(string.Empty, read.TextureSlots[1]);
        Assert.Equal(2, read.TextureSlots.Count);
        AssertNear(normal, read.Vertices[0].Normal!.Value);
        Assert.Equal(Vector2.One, read.Vertices[0].TextureCoordinates1);
    }

    [Fact]
    public void HalfPosition_IsScaledByW()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            12,
            SyntheticRmv2Builder.Stride12Vertex(new Vector4(1, 2, 3, 2), Vector2.Zero),
            0, 0, 0);

        var file = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(1, "", new[] { mesh })), Path);

        Assert.Equal(new Vector3(2, 4, 6), file.Lods[0].Meshes[0].Vertices[0].Position);
    }

    [Fact]
    public void Version1_Stride44_ReadsFloatPositionAndBothUvSets()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            44,
            SyntheticRmv2Builder.Stride44Vertex(
                new Vector3(1.5f, -2.0f, 3.0f),
                new Vector3(0.0f, 0.0f, 1.0f),
                new Vector3(1.0f, 0.0f, 0.0f),
                new Vector3(0.0f, 1.0f, 0.0f),
                new Vector2(0.2f, 0.4f),
                new Vector2(0.6f, 0.8f)),
            0, 0, 0) with
        {
            MaterialId = 0,
        };

        var read = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(1, "s", new[] { mesh })), Path)
            .Lods[0].Meshes[0];

        Assert.Equal(Rmv2VertexLayout.Float44, read.Layout);
        Assert.Equal(new Vector3(1.5f, -2.0f, 3.0f), read.Vertices[0].Position);
        Assert.Equal(new Vector2(0.2f, 0.4f), read.Vertices[0].TextureCoordinates0);
        Assert.Equal(new Vector2(0.6f, 0.8f), read.Vertices[0].TextureCoordinates1);
    }

    [Fact]
    public void UnlistedStride_IsReportedAsUnknownAndKeepsRawBlock()
    {
        var block = new byte[2 * 28];
        for (var i = 0; i < block.Length; i++)
        {
            block[i] = (byte)i;
        }

        var mesh = SyntheticRmv2Mesh.FromBlock(28, block, 0, 1, 0) with { MaterialId = 8 };

        var read = Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(2, "", new[] { mesh })), Path)
            .Lods[0].Meshes[0];

        Assert.Equal(Rmv2VertexLayout.Unknown, read.Layout);
        Assert.Equal(28, read.Stride);
        Assert.Empty(read.Vertices);
        Assert.Equal(block, read.VertexBlock);
    }

    [Fact]
    public void ZeroLodVersion1File_IsSkeletonHeaderOnly()
    {
        var bytes = SyntheticRmv2Builder.Build(1, "empty.anim");

        var file = Rmv2File.Read(new MemoryStream(bytes), Path);

        Assert.Equal(528, bytes.Length);
        Assert.Empty(file.Lods);
        Assert.Equal("empty.anim", file.SkeletonName);
    }

    [Fact]
    public void RejectsLegacyRigidModelSignature()
    {
        var bytes = new byte[] { 0x78, 0x56, 0x34, 0x12, 0, 0, 0, 0, 0, 0, 0, 0 };

        var ex = Assert.Throws<NotSupportedException>(() => Rmv2File.Read(new MemoryStream(bytes), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("legacy .rigid_model", ex.Message);
    }

    [Fact]
    public void RejectsOtherSignature()
    {
        var bytes = new byte[] { (byte)'A', (byte)'B', (byte)'C', (byte)'D', 0, 0, 0, 0, 0, 0, 0, 0 };

        var ex = Assert.Throws<NotSupportedException>(() => Rmv2File.Read(new MemoryStream(bytes), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("signature", ex.Message);
    }

    [Fact]
    public void RejectsVersion3()
    {
        var bytes = SyntheticRmv2Builder.Build(2, "skel");
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 3);

        var ex = Assert.Throws<NotSupportedException>(() => Rmv2File.Read(new MemoryStream(bytes), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("version 3", ex.Message);
        Assert.Contains("offset 4", ex.Message);
    }

    [Fact]
    public void RejectsTruncatedStream()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            12,
            SyntheticRmv2Builder.Stride12Vertex(new Vector4(0, 0, 0, 1), Vector2.Zero),
            0, 0, 0);
        var bytes = SyntheticRmv2Builder.Build(2, "skel", new[] { mesh });
        var truncated = bytes[..^10];

        var ex = Assert.Throws<InvalidDataException>(() => Rmv2File.Read(new MemoryStream(truncated), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("LOD 0 mesh 0", ex.Message);
        Assert.Contains("past the end of the file", ex.Message);
    }

    [Fact]
    public void RejectsStrideThatIsNotWhole()
    {
        var mesh = new SyntheticRmv2Mesh
        {
            VertexCount = 4,
            VertexBlock = new byte[49],
            Indices = new ushort[] { 0, 1, 2 },
        };

        var ex = Assert.Throws<InvalidDataException>(() =>
            Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(2, "skel", new[] { mesh })), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("stride", ex.Message);
    }

    [Fact]
    public void RejectsIndexCountThatIsNotMultipleOfThree()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            12,
            SyntheticRmv2Builder.Concat(
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(0, 0, 0, 1), Vector2.Zero),
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(1, 0, 0, 1), Vector2.Zero),
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(0, 1, 0, 1), Vector2.Zero)),
            0, 1, 2, 0);

        var ex = Assert.Throws<InvalidDataException>(() =>
            Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(2, "skel", new[] { mesh })), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("multiple of 3", ex.Message);
    }

    [Fact]
    public void RejectsIndexBeyondVertexCount()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            12,
            SyntheticRmv2Builder.Concat(
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(0, 0, 0, 1), Vector2.Zero),
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(1, 0, 0, 1), Vector2.Zero),
                SyntheticRmv2Builder.Stride12Vertex(new Vector4(0, 1, 0, 1), Vector2.Zero)),
            0, 1, 3);

        var ex = Assert.Throws<InvalidDataException>(() =>
            Rmv2File.Read(new MemoryStream(SyntheticRmv2Builder.Build(2, "skel", new[] { mesh })), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("at or above the vertex count 3", ex.Message);
    }

    [Fact]
    public void RejectsFirstMeshOffsetBeyondFile()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(
            12,
            SyntheticRmv2Builder.Stride12Vertex(new Vector4(0, 0, 0, 1), Vector2.Zero),
            0, 0, 0);
        var bytes = SyntheticRmv2Builder.Build(2, "skel", new[] { mesh });

        // The first LOD entry starts at 12; its first mesh offset field is 12 bytes further.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), (uint)(bytes.Length + 100));

        var ex = Assert.Throws<InvalidDataException>(() => Rmv2File.Read(new MemoryStream(bytes), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("first mesh offset", ex.Message);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = 0.01f)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        Assert.InRange(actual.Z, expected.Z - tolerance, expected.Z + tolerance);
    }
}
