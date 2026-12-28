using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of the legacy <c>.rigid_model</c> reader on synthetic bytes.</summary>
public sealed class WarscapeRigidModelReaderTests
{
    private const string Path = "rigidmodels/test/unit_lod0.rigid_model";

    private static readonly (Vector3 Min, Vector3 Max) Bounds = (new Vector3(-1, -2, -3), new Vector3(10, 20, 30));

    [Theory]
    [InlineData(4u)]
    [InlineData(5u)]
    public void RoundTripReadsTwoMeshesWithParametersAndBounds(uint version)
    {
        var first = new WarscapeRigidMeshSpec
        {
            Version = version,
            DiffuseFlag = 1,
            Diffuse = @"RigidModels\DummyTextures\dummy_diffuse",
            Normal = "dummy_normal",
            Gloss = "dummy_gloss",
            UnknownName = "test_white",
            FloatParameters = [("gloss_scale", 0.5f), ("alpha_ref", 0.25f)],
            VectorParameters = [("tint", new Vector4(1, 2, 3, 4))],
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(1, 2, 3), new Vector3(0, 0, 1), new Vector2(0.25f, 0.75f)),
                RigidVertexSpec.At(new Vector3(4, 5, 6), new Vector3(0, 0, 1), new Vector2(0.5f, 0.5f)),
                RigidVertexSpec.At(new Vector3(7, 8, 9), new Vector3(0, 0, 1), new Vector2(1f, 0f)),
            ],
            Indices = [0, 1, 2],
        };
        var second = new WarscapeRigidMeshSpec
        {
            Version = version,
            Diffuse = "second_diffuse",
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(0, 0, 0), new Vector3(1, 0, 0), Vector2.Zero),
                RigidVertexSpec.At(new Vector3(1, 0, 0), new Vector3(1, 0, 0), Vector2.Zero),
                RigidVertexSpec.At(new Vector3(0, 1, 0), new Vector3(1, 0, 0), Vector2.Zero),
            ],
            Indices = [2, 1, 0],
        };

        WarscapeRigidModelFile file = WarscapeRigidModelFile.Read(
            WarscapeRigidBuilder.Build([first, second], Bounds),
            Path);

        Assert.Equal(Path, file.Path);
        Assert.Equal(new Vector3(-1, -2, -3), file.Bounds.Min);
        Assert.Equal(new Vector3(10, 20, 30), file.Bounds.Max);
        Assert.Equal(2, file.Meshes.Count);

        WarscapeRigidMesh read = file.Meshes[0];
        Assert.Equal(version, read.Version);
        Assert.Equal(new WarscapeRigidTexture(true, @"RigidModels\DummyTextures\dummy_diffuse"), read.Diffuse);
        Assert.Equal(new WarscapeRigidTexture(false, "dummy_normal"), read.Normal);
        Assert.Equal(new WarscapeRigidTexture(false, "dummy_gloss"), read.Gloss);
        Assert.Equal("test_white", read.UnknownName);
        Assert.Equal(
            new[] { new WarscapeRigidFloatParameter("gloss_scale", 0.5f), new WarscapeRigidFloatParameter("alpha_ref", 0.25f) },
            read.FloatParameters);
        Assert.Equal(new[] { new WarscapeRigidVectorParameter("tint", new Vector4(1, 2, 3, 4)) }, read.VectorParameters);
        Assert.Equal(new uint[] { 0, 1, 2 }, read.Indices);
        Assert.Equal(new Vector3(4, 5, 6), read.Vertices[1].Position);
        Assert.Equal(new Vector3(0, 0, 1), read.Vertices[1].Normal);
        Assert.Equal(new Vector2(0.25f, 0.75f), read.Vertices[0].TextureCoordinates);
        Assert.Equal(new Vector3(1, 0, 0), read.Vertices[0].Tangent);
        Assert.Equal(new Vector3(0, 1, 0), read.Vertices[0].Binormal);

        WarscapeRigidMesh secondRead = file.Meshes[1];
        Assert.Equal(version, secondRead.Version);
        Assert.Equal(new WarscapeRigidTexture(false, "second_diffuse"), secondRead.Diffuse);
        Assert.Empty(secondRead.FloatParameters);
        Assert.Empty(secondRead.VectorParameters);
        Assert.Equal(new uint[] { 2, 1, 0 }, secondRead.Indices);
        Assert.Equal(3, secondRead.Vertices.Count);
    }

    [Fact]
    public void NoSignatureAtOffsetFourIsNotSupported()
    {
        byte[] bytes = WarscapeRigidBuilder.Build([new WarscapeRigidMeshSpec { Magic = 0 }]);

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeRigidModelFile.Read(bytes, Path));

        Assert.Contains("no 0x12345678 signature", exception.Message, StringComparison.Ordinal);
        Assert.Contains(Path, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    public void UnestablishedVersionIsNotSupported(uint version)
    {
        byte[] bytes = WarscapeRigidBuilder.Build([new WarscapeRigidMeshSpec { Version = version }]);

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeRigidModelFile.Read(bytes, Path));

        Assert.Contains($"rigid_model version {version} layout is not established", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BadSecondMeshMagicIsInvalidData()
    {
        byte[] bytes = WarscapeRigidBuilder.Build([new WarscapeRigidMeshSpec(), new WarscapeRigidMeshSpec { Magic = 0 }]);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => WarscapeRigidModelFile.Read(bytes, Path));

        Assert.Contains(Path, exception.Message, StringComparison.Ordinal);
        Assert.Contains("offset", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TextureFlagAboveOneIsInvalidData()
    {
        AssertInvalid(new WarscapeRigidMeshSpec { DiffuseFlag = 2 });
    }

    [Fact]
    public void StringLengthPastEndOfFileIsInvalidData()
    {
        AssertInvalid(new WarscapeRigidMeshSpec { DiffuseCharCountField = 1000 });
    }

    [Fact]
    public void HugeVertexCountIsInvalidData()
    {
        AssertInvalid(new WarscapeRigidMeshSpec
        {
            VertexCountField = uint.MaxValue,
            Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero)],
        });
    }

    [Fact]
    public void HugeIndexCountIsInvalidData()
    {
        AssertInvalid(new WarscapeRigidMeshSpec
        {
            IndexCountField = 0x3000_0000,
            Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero)],
            Indices = [0, 0, 0],
        });
    }

    [Fact]
    public void IndexCountNotMultipleOfThreeIsInvalidData()
    {
        AssertInvalid(new WarscapeRigidMeshSpec
        {
            Vertices = [RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero)],
            Indices = [0, 0],
        });
    }

    [Fact]
    public void IndexAtOrAboveVertexCountIsInvalidData()
    {
        AssertInvalid(new WarscapeRigidMeshSpec
        {
            Vertices =
            [
                RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero),
            ],
            Indices = [0, 1, 3],
        });
    }

    [Fact]
    public void TruncatedBoundsAreInvalidData()
    {
        byte[] bytes = WarscapeRigidBuilder.Build([new WarscapeRigidMeshSpec()]);
        byte[] truncated = bytes[..^4];

        Assert.Throws<InvalidDataException>(() => WarscapeRigidModelFile.Read(truncated, Path));
    }

    [Fact]
    public void TrailingBytesAfterBoundsAreInvalidData()
    {
        byte[] bytes = WarscapeRigidBuilder.Build([new WarscapeRigidMeshSpec()]);
        byte[] padded = bytes.Concat(new byte[] { 0 }).ToArray();

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => WarscapeRigidModelFile.Read(padded, Path));

        Assert.Contains("trailing", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ZeroMeshCountIsInvalidData()
    {
        Assert.Throws<InvalidDataException>(() => WarscapeRigidModelFile.Read(new byte[] { 0, 0, 0, 0 }, Path));
    }

    private static void AssertInvalid(WarscapeRigidMeshSpec mesh)
    {
        byte[] bytes = WarscapeRigidBuilder.Build([mesh]);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => WarscapeRigidModelFile.Read(bytes, Path));

        Assert.Contains(Path, exception.Message, StringComparison.Ordinal);
    }
}
