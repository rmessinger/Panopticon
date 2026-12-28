using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of the <c>.variant_weighted_mesh</c> reader on synthetic bytes.</summary>
public sealed class WarscapeWeightedReaderTests
{
    private const string Path = "models/test/unit.variant_weighted_mesh";

    private const string HighEntropyObservation = "no magic, not the headerless layout, high-entropy payload";

    private const string UnrecognisedObservation = "no magic, not the headerless layout, unrecognised payload";

    [Fact]
    public void MagicLayoutRoundTripKeepsParametersPartsInfluencesIndicesAndEquipment()
    {
        var spec = new WarscapeWeightedFileSpec
        {
            FloatParameters = [("gloss_scale", 0.5f)],
            VectorParameters = [("tint", new Vector4(1, 2, 3, 4))],
            Parts =
            [
                new WarscapeWeightedPartSpec
                {
                    Name = "body",
                    Vertices =
                    [
                        new WarscapeWeightedVertexSpec
                        {
                            TextureCoordinates = new Vector2(0.25f, 0.75f),
                            VectorA = new Vector3(0.1f, 0.2f, 0.3f),
                            VectorB = new Vector3(0.4f, 0.5f, 0.6f),
                            Influences = [Influence(3, 0.25f), Influence(7, 0.5f), Influence(0, 0.25f)],
                        },
                        Single(),
                        Single(),
                    ],
                    Indices = [0, 1, 2, 2, 1, 0],
                },
                new WarscapeWeightedPartSpec
                {
                    Name = "trim",
                    Vertices = [Single(), Single(), Single()],
                    Indices = [2, 1, 0],
                },
            ],
            Equipment = [new WarscapeWeightedEquipmentSpec()],
        };

        WarscapeWeightedMeshFile file = WarscapeWeightedMeshFile.Read(WarscapeWeightedBuilder.Build(spec), Path);

        Assert.Equal(Path, file.Path);
        Assert.Equal(WarscapeWeightedLayout.Magic, file.Layout);
        Assert.Equal(new[] { new WarscapeRigidFloatParameter("gloss_scale", 0.5f) }, file.FloatParameters);
        Assert.Equal(new[] { new WarscapeRigidVectorParameter("tint", new Vector4(1, 2, 3, 4)) }, file.VectorParameters);

        Assert.Equal(2, file.Parts.Count);
        WarscapeWeightedPart body = file.Parts[0];
        Assert.Equal("body", body.Name);
        Assert.Equal(new uint[] { 0, 1, 2, 2, 1, 0 }, body.Indices);
        Assert.Equal(3, body.Vertices.Count);

        WarscapeWeightedVertex first = body.Vertices[0];
        Assert.Equal(new Vector2(0.25f, 0.75f), first.TextureCoordinates);
        Assert.Equal(new Vector3(0.1f, 0.2f, 0.3f), first.VectorA);
        Assert.Equal(new Vector3(0.4f, 0.5f, 0.6f), first.VectorB);
        Assert.Equal(new uint[] { 3, 7, 0 }, first.Influences.Select(influence => influence.Joint).ToArray());
        Assert.Equal(new float[] { 0.25f, 0.5f, 0.25f }, first.Influences.Select(influence => influence.Weight).ToArray());
        Assert.Equal(new Vector3(3, 1, 2), first.Influences[0].Position);
        Assert.Equal(new Vector3(0, 0, 1), first.Influences[0].Normal);

        Assert.Equal("trim", file.Parts[1].Name);
        Assert.Equal(new uint[] { 2, 1, 0 }, file.Parts[1].Indices);

        WarscapeWeightedEquipment equipment = Assert.Single(file.Equipment);
        Assert.Equal("eq_helmet", equipment.Name);
        Assert.Equal(42u, equipment.Code);
        Assert.Equal(new WarscapeRigidTexture(true, @"RigidModels\DummyTextures\eq_diffuse"), equipment.Mesh.Diffuse);
        Assert.Equal(3, equipment.Mesh.Vertices.Count);
        Assert.Equal(new uint[] { 0, 1, 2 }, equipment.Mesh.Indices);
    }

    [Fact]
    public void HeaderlessRoundTripReadsPartsWithoutParameters()
    {
        var spec = new WarscapeWeightedFileSpec
        {
            Magic = false,
            Parts = [TriangleOnlyPart()],
        };

        WarscapeWeightedMeshFile file = WarscapeWeightedMeshFile.Read(WarscapeWeightedBuilder.Build(spec), Path);

        Assert.Equal(WarscapeWeightedLayout.Headerless, file.Layout);
        Assert.Empty(file.FloatParameters);
        Assert.Empty(file.VectorParameters);
        Assert.Empty(file.Equipment);
        WarscapeWeightedPart part = Assert.Single(file.Parts);
        Assert.Equal("body", part.Name);
        Assert.Equal(new uint[] { 0, 1, 2 }, part.Indices);
    }

    [Fact]
    public void HighEntropyNoMagicFileIsNotSupportedWithObservationOnly()
    {
        // Random bytes: no signature, and the first part count is far beyond the file length.
        byte[] bytes = new byte[4096];
        new Random(1234).NextBytes(bytes);

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeWeightedMeshFile.Read(bytes, Path));

        Assert.Contains(Path, exception.Message, StringComparison.Ordinal);
        Assert.Contains(HighEntropyObservation, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("encrypt", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LowEntropyNoMagicFileIsNotSupportedAsUnrecognised()
    {
        byte[] bytes = new byte[64];

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeWeightedMeshFile.Read(bytes, Path));

        Assert.Contains(Path, exception.Message, StringComparison.Ordinal);
        Assert.Contains(UnrecognisedObservation, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HeaderlessFileWithTrailingByteIsNotHeaderlessAndIsNotSupported()
    {
        byte[] bytes = WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Magic = false,
            Parts = [TriangleOnlyPart()],
            TrailingBytes = [0],
        });

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => WarscapeWeightedMeshFile.Read(bytes, Path));

        // A file this short cannot reach the 7.5 bits-per-byte threshold, so the observation is always "unrecognised".
        Assert.Contains(UnrecognisedObservation, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WeightsWithinToleranceOfOneAreAccepted()
    {
        byte[] bytes = WarscapeWeightedBuilder.Build(WithFirstVertexInfluences(
            Influence(0, 0.3333f),
            Influence(1, 0.3333f),
            Influence(2, 0.3334f)));

        WarscapeWeightedMeshFile file = WarscapeWeightedMeshFile.Read(bytes, Path);

        Assert.Equal(3, file.Parts[0].Vertices[0].Influences.Count);
    }

    [Fact]
    public void UnsupportedMagicVersionIsInvalidData()
    {
        AssertInvalid(new WarscapeWeightedFileSpec { Version = 2, Parts = [TriangleOnlyPart()] }, "unsupported magic layout version 2");
    }

    [Fact]
    public void VertexCountFieldMismatchIsInvalidData()
    {
        AssertInvalid(WithPart(part => part with { VertexCountField = 2 }), "vertex count 2 does not match the table count 3");
    }

    [Fact]
    public void TableVertexCountMismatchIsInvalidData()
    {
        AssertInvalid(WithPart(part => part with { TableVertexCount = 4 }), "vertex count 3 does not match the table count 4");
    }

    [Fact]
    public void IndexCountFieldMismatchIsInvalidData()
    {
        AssertInvalid(WithPart(part => part with { IndexCountField = 6 }), "index count 6 does not match the table count 3");
    }

    [Fact]
    public void ZeroInfluenceCountIsInvalidData()
    {
        AssertInvalid(
            WithFirstVertex(new WarscapeWeightedVertexSpec { InfluenceCountField = 0 }),
            "influence count 0 is outside 1 to 8");
    }

    [Fact]
    public void NineInfluencesIsInvalidDataWithTheCount()
    {
        AssertInvalid(
            WithFirstVertex(new WarscapeWeightedVertexSpec { InfluenceCountField = 9 }),
            "influence count 9 is outside 1 to 8");
    }

    [Fact]
    public void IndexAtOrAboveVertexCountIsInvalidDataWithPartContext()
    {
        InvalidDataException exception = AssertInvalid(
            WithPart(part => part with { Indices = [0, 1, 3] }),
            "index 3 at position 2 is not below the vertex count 3");

        Assert.Contains("part 0 'body'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IndexCountNotDivisibleByThreeIsInvalidData()
    {
        AssertInvalid(WithPart(part => part with { Indices = [0, 1] }), "index count 2 is not divisible by 3");
    }

    [Fact]
    public void NegativeWeightIsInvalidData()
    {
        AssertInvalid(WithFirstVertexInfluences(Influence(0, -0.5f), Influence(1, 1.5f)), "is negative or not finite");
    }

    [Fact]
    public void NaNWeightIsInvalidData()
    {
        AssertInvalid(WithFirstVertexInfluences(Influence(0, float.NaN)), "is negative or not finite");
    }

    [Fact]
    public void WeightsNotSummingToOneIsInvalidData()
    {
        AssertInvalid(WithFirstVertexInfluences(Influence(0, 0.5f), Influence(1, 0.4f)), "not 1 within 0.001");
    }

    [Fact]
    public void NonzeroTailIsInvalidData()
    {
        byte[] tail = new byte[16];
        tail[3] = 1;

        AssertInvalid(WithFirstVertex(new WarscapeWeightedVertexSpec { Tail = tail }), "tail is not 16 zero bytes");
    }

    [Fact]
    public void TruncatedMagicFileIsInvalidData()
    {
        byte[] bytes = WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec { Parts = [TriangleOnlyPart()] });

        AssertInvalidBytes(bytes[..^4], "needs");
    }

    [Fact]
    public void TrailingBytesAfterEquipmentAreInvalidData()
    {
        AssertInvalid(new WarscapeWeightedFileSpec { Parts = [TriangleOnlyPart()], TrailingBytes = [0] }, "1 trailing bytes");
    }

    [Fact]
    public void AbsurdFloatParameterCountIsRejectedBeforeAllocation()
    {
        AssertInvalid(new WarscapeWeightedFileSpec { FloatCountField = uint.MaxValue }, "float parameter block needs");
    }

    [Fact]
    public void AbsurdPartCountIsRejectedBeforeAllocation()
    {
        AssertInvalid(new WarscapeWeightedFileSpec { PartCountField = uint.MaxValue }, "part table needs");
    }

    [Fact]
    public void AbsurdVertexCountIsRejectedBeforeAllocation()
    {
        AssertInvalid(
            WithPart(part => part with { TableVertexCount = uint.MaxValue, VertexCountField = uint.MaxValue }),
            "vertex block needs");
    }

    [Fact]
    public void AbsurdIndexCountIsRejectedBeforeAllocation()
    {
        AssertInvalid(
            WithPart(part => part with { TableIndexCount = 0x3000_0000, IndexCountField = 0x3000_0000 }),
            "index block needs");
    }

    [Fact]
    public void EquipmentWithBadMagicIsInvalidData()
    {
        AssertInvalid(
            new WarscapeWeightedFileSpec
            {
                Parts = [TriangleOnlyPart()],
                Equipment = [new WarscapeWeightedEquipmentSpec { Magic = 0 }],
            },
            "magic 0x00000000 is not 0x12345678");
    }

    [Fact]
    public void EquipmentWithVersionOtherThanFiveIsInvalidData()
    {
        AssertInvalid(
            new WarscapeWeightedFileSpec
            {
                Parts = [TriangleOnlyPart()],
                Equipment = [new WarscapeWeightedEquipmentSpec { Version = 4 }],
            },
            "version 4 is not 5");
    }

    [Fact]
    public void EquipmentWithInvalidMeshBodyIsInvalidDataNamingTheBody()
    {
        InvalidDataException exception = AssertInvalid(
            new WarscapeWeightedFileSpec
            {
                Parts = [TriangleOnlyPart()],
                Equipment = [new WarscapeWeightedEquipmentSpec { Mesh = new WarscapeRigidMeshSpec { DiffuseFlag = 2 } }],
            },
            "mesh body failed");

        Assert.Contains("texture flag 2", exception.Message, StringComparison.Ordinal);
    }

    private static WarscapeWeightedInfluenceSpec Influence(uint joint, float weight)
    {
        return new WarscapeWeightedInfluenceSpec(joint, new Vector3(joint, 1, 2), new Vector3(0, 0, 1), weight);
    }

    private static WarscapeWeightedVertexSpec Single()
    {
        return new WarscapeWeightedVertexSpec();
    }

    private static WarscapeWeightedPartSpec TriangleOnlyPart()
    {
        return new WarscapeWeightedPartSpec { Name = "body", Vertices = [Single(), Single(), Single()], Indices = [0, 1, 2] };
    }

    /// <summary>One triangle part whose first vertex has the given influences.</summary>
    private static WarscapeWeightedFileSpec WithFirstVertexInfluences(params WarscapeWeightedInfluenceSpec[] influences)
    {
        return WithFirstVertex(new WarscapeWeightedVertexSpec { Influences = influences });
    }

    /// <summary>One triangle part whose first vertex is <paramref name="first"/>.</summary>
    private static WarscapeWeightedFileSpec WithFirstVertex(WarscapeWeightedVertexSpec first)
    {
        return new WarscapeWeightedFileSpec
        {
            Parts =
            [
                new WarscapeWeightedPartSpec
                {
                    Name = "body",
                    Vertices = [first, Single(), Single()],
                    Indices = [0, 1, 2],
                },
            ],
        };
    }

    /// <summary>One triangle part with <paramref name="modify"/> applied.</summary>
    private static WarscapeWeightedFileSpec WithPart(Func<WarscapeWeightedPartSpec, WarscapeWeightedPartSpec> modify)
    {
        return new WarscapeWeightedFileSpec { Parts = [modify(TriangleOnlyPart())] };
    }

    private static InvalidDataException AssertInvalid(WarscapeWeightedFileSpec spec, string fragment)
    {
        return AssertInvalidBytes(WarscapeWeightedBuilder.Build(spec), fragment);
    }

    private static InvalidDataException AssertInvalidBytes(byte[] bytes, string fragment)
    {
        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => WarscapeWeightedMeshFile.Read(bytes, Path));

        Assert.Contains(Path, exception.Message, StringComparison.Ordinal);
        Assert.Contains("offset", exception.Message, StringComparison.Ordinal);
        Assert.Contains(fragment, exception.Message, StringComparison.Ordinal);
        return exception;
    }
}
