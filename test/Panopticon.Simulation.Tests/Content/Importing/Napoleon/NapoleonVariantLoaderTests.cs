using System;
using System.IO;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Content.Importing.Empire;
using Panopticon.Tests.Content.Importing.Shogun2;
using Panopticon.Tests.Data.Dds;
using Xunit;
using static Panopticon.Tests.Content.Importing.Napoleon.NapoleonSoldierSynthetic;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>Faults in NAPOLEON part and variant files. Each fails with the offending path in the message.</summary>
public sealed class NapoleonVariantLoaderTests
{
    private const int Seed = 1;

    [Fact]
    public void TruncatedPartFailsNamingUnitSlotAndPath()
    {
        var head = HeadBytes();
        ExpectFailure<InvalidDataException>(head[..^10], message =>
        {
            Assert.Contains("'Heads'", message);
            Assert.Contains("unitmodels/parts/head_", message);
            Assert.Contains("truncated", message);
        });
    }

    [Fact]
    public void BoneIndexOutOfRangeFailsNamingThePath()
    {
        var vertex = SyntheticVmpfBuilder.SkinnedVertex(new SkinnedVertexSpec
        {
            Position0 = System.Numerics.Vector3.Zero,
            Position1 = System.Numerics.Vector3.Zero,
            Bone0 = 9,
            Bone1 = 9,
            Weight0 = 255,
        }, version: 0);
        ExpectFailure<InvalidDataException>(Part(vertex, new ushort[] { 0, 0, 0 }), message =>
        {
            Assert.Contains("uses bone 9", message);
            Assert.Contains("unitmodels/parts/head_", message);
        });
    }

    [Fact]
    public void IndexOutOfRangeFailsNamingThePath()
    {
        ExpectFailure<InvalidDataException>(Part(VertexPair(), new ushort[] { 0, 7, 1 }), message =>
        {
            Assert.Contains("at or above the vertex count", message);
            Assert.Contains("unitmodels/parts/head_", message);
        });
    }

    [Fact]
    public void TrailingBytesFailNamingThePath()
    {
        var bytes = NapoleonVmpfBuilder.Build(0, 1, new[] { new NapoleonVmpfPart(VertexPair(), new ushort[] { 0, 1, 1 }) }, trailingBytes: 3);
        ExpectFailure<InvalidDataException>(bytes, message =>
        {
            Assert.Contains("3 trailing bytes", message);
            Assert.Contains("unitmodels/parts/head_", message);
        });
    }

    [Fact]
    public void UnknownVmpfVersionFailsNamingThePath()
    {
        var bytes = NapoleonVmpfBuilder.Build(5, 1, new[] { new NapoleonVmpfPart(VertexPair(), new ushort[] { 0, 1, 1 }) });
        ExpectFailure<InvalidDataException>(bytes, message =>
        {
            Assert.Contains("version 5 at offset 4", message);
            Assert.Contains("expected VMPF version 0", message);
            Assert.Contains("unitmodels/parts/head_", message);
        });
    }

    [Fact]
    public void VmpfVersionZeroFormatTwoIsRejectedBeforeParsing()
    {
        var bytes = NapoleonVmpfBuilder.Build(0, 2, new[] { new NapoleonVmpfPart(VertexPair(), new ushort[] { 0, 1, 1 }) });
        ExpectFailure<NotSupportedException>(bytes, message =>
        {
            Assert.Contains("equipment library (vertex format 2) is not composed; OP #1205", message);
            Assert.Contains("unitmodels/parts/head_", message);
        });
    }

    [Fact]
    public void UnknownVrntVersionFailsNamingTheVariantPath()
    {
        var raw = new byte[24];
        Encoding.ASCII.GetBytes("VRNT").CopyTo(raw, 0);
        BitConverter.GetBytes(3u).CopyTo(raw, 4);
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var error = Assert.Throws<InvalidDataException>(() =>
                new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed));

            Assert.Contains(VariantPath, error.Message);
            Assert.Contains("unsupported version 3", error.Message);
        }, SoldierContent(edit: c => c.AddBytes(VariantPath, raw)));
    }

    [Fact]
    public void TwoInfluenceDisagreementAboveQuarterMetreFailsTheJointFit()
    {
        ExpectFailure<InvalidDataException>(HeadBytes(secondPositionY: 0.5f), message =>
        {
            Assert.Contains("joint fit failed", message);
            Assert.Contains("0.25 m", message);
            Assert.Contains("unitmodels/parts/head_", message);
        });
    }

    private static byte[] Part(byte[] vertices, ushort[] indices)
    {
        return NapoleonVmpfBuilder.Build(0, 1, new[] { new NapoleonVmpfPart(vertices, indices) });
    }

    /// <summary>Two skinned vertices on bones 1 and 2 with the same bind point, as in the valid head.</summary>
    private static byte[] VertexPair()
    {
        var a = SyntheticVmpfBuilder.SkinnedVertex(new SkinnedVertexSpec { Bone0 = 2, Bone1 = 2, Weight0 = 255 }, version: 0);
        var b = SyntheticVmpfBuilder.SkinnedVertex(new SkinnedVertexSpec
        {
            Position0 = new System.Numerics.Vector3(0.25f, 0f, 0f),
            Position1 = new System.Numerics.Vector3(0.25f, -0.5f, 0f),
            Bone0 = 1,
            Bone1 = 2,
            Weight0 = 128,
        }, version: 0);
        return SyntheticVmpfBuilder.ConcatBlocks(a, b);
    }

    /// <summary>Composes with every head choice set to <paramref name="head"/> and expects the failure.</summary>
    private static void ExpectFailure<TException>(byte[] head, Action<string> assertMessage)
        where TException : Exception
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var error = Assert.IsType<TException>(Record.Exception(() =>
                new NapoleonSoldierComposer(fileSystem, new ExternalImportDiagnostics()).Compose(UnitKey, Faction, 0, Seed)));
            assertMessage(error.Message);
            Assert.Contains(UnitKey, error.Message);
        }, SoldierContent(headBytes: head));
    }
}
