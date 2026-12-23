using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

public sealed class VmpfFileTests
{
    private const string Path = "variantmodels/unitparts/test/mesh.variant_part_mesh";
    private const float Tolerance = 0.005f;

    private static readonly byte[] Up = { 128, 128, 255 };

    [Theory]
    [InlineData(0u)]
    [InlineData(2u)]
    [InlineData(3u)]
    public void RigidVertexDecodesPositionUvAndByteVectorsInZyxOrder(uint version)
    {
        // Bytes are stored as b0, b1, b2 = z, y, x. This normal is b0 = 0 (z = -1), b1 = 128 (y ~ 0), b2 = 255 (x = 1).
        var vertex = SyntheticVmpfBuilder.RigidVertex(
            new Vector3(1.5f, -2.0f, 3.0f),
            new byte[] { 0, 128, 255 },
            Up,
            Up,
            new Vector2(0.25f, 0.75f));
        var file = Read(new SyntheticVmpfFile
        {
            Version = version,
            VertexFormat = 0,
            Parts = new[] { Part(vertex) },
        });

        var part = Assert.Single(file.Parts);
        var decoded = part.Vertices[0];
        AssertVector(new Vector3(1.5f, -2.0f, 3.0f), decoded.Position0);
        AssertVector(new Vector3(1.0f, 0.0f, -1.0f), decoded.Normal0);
        Assert.Equal(new Vector2(0.25f, 0.75f), decoded.Uv);
        Assert.Equal(new ushort[] { 0, 0, 0 }, part.Indices.ToArray());
    }

    [Fact]
    public void Version0Format1UsesStride40AndHasNoSecondTangentGroup()
    {
        var spec = new SkinnedVertexSpec
        {
            Position0 = new Vector3(0.5f, -1.0f, 2.0f),
            Position1 = Vector3.Zero,
            Uv = new Vector2(0.125f, 0.25f),
            Normal0 = new byte[] { 0, 128, 255 },
            Bone0 = 14,
            Bone1 = 17,
            Weight0 = 255,
            Tangent0 = Up,
            Binormal0 = Up,
        };
        var vertex = SyntheticVmpfBuilder.SkinnedVertex(spec, version: 0);
        Assert.Equal(SyntheticVmpfBuilder.Format1Version0Stride, vertex.Length);

        var file = Read(new SyntheticVmpfFile
        {
            Version = 0,
            VertexFormat = 1,
            Parts = new[] { Part(vertex) },
        });

        var decoded = file.Parts[0].Vertices[0];
        AssertVector(new Vector3(0.5f, -1.0f, 2.0f), decoded.Position0);
        Assert.Equal(new Vector2(0.125f, 0.25f), decoded.Uv);
        Assert.Equal(14, decoded.BoneIndex0);
        Assert.Equal(17, decoded.BoneIndex1);
        Assert.Equal(255, decoded.Weight0);
        Assert.Null(decoded.Tangent1);
        Assert.Null(decoded.Binormal1);
    }

    [Fact]
    public void Version3Format1DecodesHalfPositionsBonesWeightAndSecondFrame()
    {
        var spec = new SkinnedVertexSpec
        {
            Position0 = new Vector3(0.5f, -1.0f, 2.0f),
            Position1 = new Vector3(0.25f, 0.0f, -4.0f),
            Uv = new Vector2(0.75f, 0.5f),
            Normal0 = new byte[] { 0, 128, 255 },
            Normal1 = Up,
            Bone0 = 21,
            Bone1 = 24,
            Weight0 = 200,
            Tangent0 = Up,
            Binormal0 = Up,
            Tangent1 = new byte[] { 255, 128, 0 },
            Binormal1 = Up,
        };
        var vertex = SyntheticVmpfBuilder.SkinnedVertex(spec, version: 3);
        Assert.Equal(SyntheticVmpfBuilder.Format1Stride, vertex.Length);

        var file = Read(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 1,
            Parts = new[] { Part(vertex) },
        });

        var decoded = file.Parts[0].Vertices[0];
        AssertVector(new Vector3(0.5f, -1.0f, 2.0f), decoded.Position0);
        AssertVector(new Vector3(0.25f, 0.0f, -4.0f), decoded.Position1);
        Assert.Equal(new Vector2(0.75f, 0.5f), decoded.Uv);
        Assert.Equal(21, decoded.BoneIndex0);
        Assert.Equal(24, decoded.BoneIndex1);
        Assert.Equal(200, decoded.Weight0);
        // Bytes (b0, b1, b2) = (255, 128, 0) decode as z = 1, y ~ 0, x = -1.
        AssertVector(new Vector3(-1.0f, 0.0f, 1.0f), decoded.Tangent1!.Value);
        Assert.NotNull(decoded.Binormal1);
    }

    [Fact]
    public void Format2PrefixCarriesNameBoneAndThreeMaterialNames()
    {
        var part = new SyntheticVmpfPart
        {
            Name = "ashigaru_head_lod0",
            Bone = 21,
            Materials = new[] { "mat_one", "mat_two", "mat_three" },
            VertexBlock = SyntheticVmpfBuilder.RigidVertex(Vector3.One, Up, Up, Up, Vector2.Zero),
            Indices = new ushort[] { 0, 0, 0 },
        };
        var file = Read(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 2,
            Parts = new[] { part },
            SkeletonName = "man_shogun",
        });

        var parsed = Assert.Single(file.Parts);
        Assert.Equal("ashigaru_head_lod0", parsed.Name);
        Assert.Equal(21, parsed.BoneIndex);
        Assert.Equal(new[] { "mat_one", "mat_two", "mat_three" }, parsed.MaterialNames);
        Assert.Equal("man_shogun", file.SkeletonName);
        Assert.Empty(file.MaterialNames);
    }

    [Fact]
    public void Format2NegativeBoneIsKeptAsMinusOne()
    {
        var file = Read(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 2,
            Parts = new[]
            {
                new SyntheticVmpfPart
                {
                    Name = "free",
                    Bone = -1,
                    VertexBlock = SyntheticVmpfBuilder.RigidVertex(Vector3.One, Up, Up, Up, Vector2.Zero),
                    Indices = new ushort[] { 0, 0, 0 },
                },
            },
        });

        Assert.Equal(-1, file.Parts[0].BoneIndex);
    }

    [Fact]
    public void Version3ReadsAttachmentFloatsVec4AndNameSlots()
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, Up, Up, Up, Vector2.Zero);
        var file = Read(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 0,
            Attachment = true,
            Parts = new[] { Part(vertex) },
            FloatParameters = new[] { ("wind", 0.5f), ("sway", 2.0f) },
            Vector4Parameters = new[] { ("tint", new Vector4(1, 2, 3, 4)) },
            SkeletonName = "horse",
            MaterialSets = new[] { "set_a", "set_b", "set_c" },
        });

        Assert.NotNull(file.Attachment);
        Assert.Equal("attach_root", file.Attachment!.Name);
        Assert.Equal(7u, file.Attachment.Bone);
        Assert.Equal(1.0f, file.Attachment.Matrix.M11);
        Assert.Equal(new[] { ("wind", 0.5f), ("sway", 2.0f) }, file.FloatParameters.Select(p => (p.Name, p.Value)));
        Assert.Equal(new Vector4(1, 2, 3, 4), file.Vector4Parameters[0].Value);
        Assert.Equal("horse", file.SkeletonName);
        Assert.Equal(new[] { "set_a", "set_b", "set_c" }, file.MaterialNames);
    }

    [Fact]
    public void Version2HasOneNameSlotAndNoMaterialSets()
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, Up, Up, Up, Vector2.Zero);
        var file = Read(new SyntheticVmpfFile
        {
            Version = 2,
            VertexFormat = 0,
            Parts = new[] { Part(vertex) },
            SkeletonName = "man_shogun",
        });

        Assert.Equal("man_shogun", file.SkeletonName);
        Assert.Empty(file.MaterialNames);
    }

    [Fact]
    public void Version0HasNoNameSlotSoSkeletonIsEmpty()
    {
        var vertex = SyntheticVmpfBuilder.SkinnedVertex(new SkinnedVertexSpec(), version: 0);
        var file = Read(new SyntheticVmpfFile
        {
            Version = 0,
            VertexFormat = 1,
            Parts = new[] { Part(vertex) },
        });

        Assert.Equal(string.Empty, file.SkeletonName);
        Assert.Empty(file.MaterialNames);
    }

    [Fact]
    public void Version0Vector4ParameterUsesCountedNameForm()
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, Up, Up, Up, Vector2.Zero);
        var file = Read(new SyntheticVmpfFile
        {
            Version = 0,
            VertexFormat = 0,
            Parts = new[] { Part(vertex) },
            Vector4Parameters = new[] { ("colour_a", new Vector4(0.1f, 0.2f, 0.3f, 0.4f)), ("colour_b", Vector4.One) },
        });

        Assert.Equal(2, file.Vector4Parameters.Count);
        Assert.Equal("colour_a", file.Vector4Parameters[0].Name);
        Assert.Equal(new Vector4(0.1f, 0.2f, 0.3f, 0.4f), file.Vector4Parameters[0].Value);
        Assert.Equal(Vector4.One, file.Vector4Parameters[1].Value);
    }

    [Fact]
    public void UnknownVersionIsNotSupportedWithVersionAndOffset()
    {
        var bytes = SyntheticVmpfBuilder.Build(new SyntheticVmpfFile { Version = 1 });

        var ex = Assert.Throws<NotSupportedException>(() => VmpfFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("version 1", ex.Message);
        Assert.Contains("offset 4", ex.Message);
    }

    [Fact]
    public void UnknownVertexFormatIsNotSupported()
    {
        var bytes = SyntheticVmpfBuilder.Build(new SyntheticVmpfFile { VertexFormat = 3 });

        var ex = Assert.Throws<NotSupportedException>(() => VmpfFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("vertex format 3", ex.Message);
    }

    [Fact]
    public void WrongSignatureIsNotSupported()
    {
        var bytes = SyntheticVmpfBuilder.Build(new SyntheticVmpfFile());
        bytes[0] = (byte)'X';

        var ex = Assert.Throws<NotSupportedException>(() => VmpfFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains("offset 0", ex.Message);
    }

    [Fact]
    public void IndexAtOrAboveVertexCountIsRejectedWithPartIndex()
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, Up, Up, Up, Vector2.Zero);
        var bytes = SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Parts = new[] { Part(vertex), PartWithIndices(vertex, 0, 0, 5) },
        });

        var ex = Assert.Throws<InvalidDataException>(() => VmpfFile.Read(new MemoryStream(bytes), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("part 1", ex.Message);
        Assert.Contains("vertex count 1", ex.Message);
    }

    [Fact]
    public void PartOverrunIsRejectedWithPathAndOffset()
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, Up, Up, Up, Vector2.Zero);
        var bytes = SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Parts = new[] { Part(vertex) },
        });
        var truncated = bytes.AsSpan(0, bytes.Length - 40).ToArray();

        var ex = Assert.Throws<InvalidDataException>(() => VmpfFile.Read(new MemoryStream(truncated), Path));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("offset", ex.Message);
    }

    [Fact]
    public void HeaderTotalsAreIgnoredAndPartSumsAreUsed()
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, Up, Up, Up, Vector2.Zero);
        var bytes = SyntheticVmpfBuilder.Build(new SyntheticVmpfFile { Parts = new[] { Part(vertex) } });
        BitConverter.TryWriteBytes(bytes.AsSpan(20), 0u);
        BitConverter.TryWriteBytes(bytes.AsSpan(24), 0u);

        var file = VmpfFile.Read(new MemoryStream(bytes), Path);

        Assert.Equal(1, file.Parts[0].VertexCount);
        Assert.Equal(3, file.Parts[0].IndexCount);
    }

    private static VmpfFile Read(SyntheticVmpfFile description)
    {
        return VmpfFile.Read(new MemoryStream(SyntheticVmpfBuilder.Build(description)), Path);
    }

    /// <summary>A part whose single vertex block is indexed by three zeros.</summary>
    private static SyntheticVmpfPart Part(byte[] vertexBlock)
    {
        return PartWithIndices(vertexBlock, 0, 0, 0);
    }

    private static SyntheticVmpfPart PartWithIndices(byte[] vertexBlock, ushort a, ushort b, ushort c)
    {
        return new SyntheticVmpfPart
        {
            VertexBlock = vertexBlock,
            Indices = new[] { a, b, c },
        };
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(actual.X, expected.X - Tolerance, expected.X + Tolerance);
        Assert.InRange(actual.Y, expected.Y - Tolerance, expected.Y + Tolerance);
        Assert.InRange(actual.Z, expected.Z - Tolerance, expected.Z + Tolerance);
    }
}
