#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsRmv2FileTests
{
    [Theory]
    [InlineData(7, 0, 32)]
    [InlineData(7, 3, 28)]
    [InlineData(7, 4, 32)]
    [InlineData(8, 0, 32)]
    [InlineData(8, 3, 32)]
    [InlineData(8, 4, 36)]
    public void DecodesEverySupportedVertexLayout(uint version, ushort format, int stride)
    {
        byte[] bytes = ThreeKingdomsRmv2Builder.Build(version, OneMesh(68, format, stride));
        ThreeKingdomsRmv2Mesh mesh = Read(bytes).Lods[0].Meshes[0];
        Assert.True(mesh.IsSupportedLayout);
        Assert.Equal(new Vector3(2, 4, 6), mesh.Vertices[0].Position);
        Assert.Equal(new Vector3(1, 2, 3), mesh.Vertices[1].Position);
        Assert.Equal(new Vector2(0.25f, 0.75f), mesh.Vertices[0].TextureCoordinates0);
        if (format == 0)
        {
            Assert.Equal(new Vector2(0.5f, 1), mesh.Vertices[0].TextureCoordinates1);
        }
        else
        {
            Assert.Null(mesh.Vertices[0].TextureCoordinates1);
        }

        bool reversed = format == 0;
        AssertVector(mesh.Vertices[0].Normal, 32, 64, 96, reversed);
        AssertVector(mesh.Vertices[0].Tangent, 128, 160, 192, reversed);
        AssertVector(mesh.Vertices[0].Bitangent, 16, 48, 80, reversed);
    }

    [Fact]
    public void ReadsLodsPivotAndMaterialNames()
    {
        var lods = new[]
        {
            new ThreeKingdomsRmv2Builder.LodSpec(80, 3, new[] { new ThreeKingdomsRmv2Builder.MeshSpec(65, 0, 32, attachmentCount: 1) }),
            new ThreeKingdomsRmv2Builder.LodSpec(40, 1, new[] { new ThreeKingdomsRmv2Builder.MeshSpec(68, 0, 32) })
        };
        ThreeKingdomsRmv2File file = Read(ThreeKingdomsRmv2Builder.Build(8, lods));
        Assert.Equal("test_skeleton", file.SkeletonName);
        Assert.Equal(2, file.Lods.Count);
        ThreeKingdomsRmv2Mesh mesh = file.Lods[0].Meshes[0];
        Assert.Equal(new Vector3(1.25f, 2.5f, 3.75f), mesh.Pivot);
        Assert.Equal(new Vector3(2, 4, 6), mesh.Vertices[0].Position);
        Assert.Equal("test_shader", mesh.ShaderName);
        Assert.Equal("test_model", mesh.ModelName);
        Assert.Equal("VariantMeshes/test", mesh.TextureDirectory);
        Assert.Equal((100u, "textures/tex0.dds"), mesh.Textures[0]);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(9)]
    public void RejectsUnknownVersion(uint version)
    {
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Read(ThreeKingdomsRmv2Builder.Build(version)));
        Assert.Contains("synthetic.rmv2", error.Message);
        Assert.Contains("offset 4", error.Message);
    }

    [Fact]
    public void RejectsLodVariantField()
    {
        byte[] bytes = ThreeKingdomsRmv2Builder.Build();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 0x00010002);
        NotSupportedException error = Assert.Throws<NotSupportedException>(() => Read(bytes));
        Assert.Contains("synthetic.rmv2", error.Message);
        Assert.Contains("0x00010002", error.Message);
    }

    [Theory]
    [InlineData("header")]
    [InlineData("lod table")]
    [InlineData("mesh header")]
    [InlineData("section")]
    [InlineData("texture block")]
    [InlineData("stride")]
    [InlineData("index range")]
    [InlineData("index count")]
    public void MalformedFilesNamePath(string failure)
    {
        byte[] bytes = ThreeKingdomsRmv2Builder.Build();
        switch (failure)
        {
            case "header":
                bytes = bytes[..50];
                break;
            case "lod table":
                bytes = bytes[..150];
                break;
            case "mesh header":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(152), 100000);
                break;
            case "section":
                int sectionBase = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(152)));
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(sectionBase + 4), 9000);
                break;
            case "texture block":
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(176), 940);
                break;
            case "stride":
                int meshBase = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(152)));
                uint vertexOffset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(meshBase + 8));
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(meshBase + 16), vertexOffset + 95);
                break;
            case "index range":
                int indexMeshBase = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(152)));
                uint indexBlockOffset = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(indexMeshBase + 16));
                BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(indexMeshBase + (int)indexBlockOffset), 8);
                break;
            case "index count":
                int countMeshBase = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(152)));
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(countMeshBase + 20), 2);
                break;
        }

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => Read(bytes));
        Assert.Contains("synthetic.rmv2", error.Message);
    }

    [Fact]
    public void EveryPrefixFailsOnlyWithFormatExceptions()
    {
        byte[] valid = ThreeKingdomsRmv2Builder.Build();
        for (int length = 0; length < valid.Length; length++)
        {
            Exception error = Record.Exception(() => Read(valid[..length]))!;
            Assert.True(error is InvalidDataException or NotSupportedException, $"Prefix {length} threw {error.GetType().Name}.");
        }
    }

    [Fact]
    public void UnsupportedMaterialAndLayoutAreReported()
    {
        ThreeKingdomsRmv2Mesh unknownMaterial = Read(ThreeKingdomsRmv2Builder.Build(8, OneMesh(2, 0, 32))).Lods[0].Meshes[0];
        Assert.False(unknownMaterial.IsSupportedLayout);
        Assert.Empty(unknownMaterial.Vertices);
        ThreeKingdomsRmv2Mesh unknownLayout = Read(ThreeKingdomsRmv2Builder.Build(8, OneMesh(68, 2, 32))).Lods[0].Meshes[0];
        Assert.False(unknownLayout.IsSupportedLayout);
        Assert.Empty(unknownLayout.Vertices);
        ThreeKingdomsRmv2Mesh unknownStride = Read(ThreeKingdomsRmv2Builder.Build(8, OneMesh(68, 0, 30))).Lods[0].Meshes[0];
        Assert.False(unknownStride.IsSupportedLayout);
        Assert.Empty(unknownStride.Vertices);
    }

    private static ThreeKingdomsRmv2Builder.LodSpec[] OneMesh(ushort material, ushort format, int stride)
    {
        return new[]
        {
            new ThreeKingdomsRmv2Builder.LodSpec(
                10,
                0,
                new[] { new ThreeKingdomsRmv2Builder.MeshSpec(material, format, stride) })
        };
    }

    private static ThreeKingdomsRmv2File Read(byte[] bytes)
    {
        return ThreeKingdomsRmv2File.Read(new MemoryStream(bytes), "synthetic.rmv2");
    }

    private static void AssertVector(Vector3 actual, byte x, byte y, byte z, bool reversed)
    {
        Vector3 expected = new(x / 255f * 2 - 1, y / 255f * 2 - 1, z / 255f * 2 - 1);
        if (reversed)
        {
            expected = new(expected.Z, expected.Y, expected.X);
        }
        Assert.Equal(expected, actual);
    }
}
