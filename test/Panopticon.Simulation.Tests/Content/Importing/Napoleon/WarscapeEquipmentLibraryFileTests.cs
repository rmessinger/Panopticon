using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>Reader checks on hand-built NAPOLEON equipment library bytes. No game data is read.</summary>
public sealed class WarscapeEquipmentLibraryFileTests
{
    private const string Path = "synthetic/mesh.variant_part_mesh";

    [Fact]
    public void RoundTripsHandBuiltPartsAndParameters()
    {
        var bytes = Build(
            new[]
            {
                new SyntheticPart("rigid_equip_test_musket01_lod1", 1, Triangle(), new ushort[] { 0, 1, 2 }),
                new SyntheticPart("Reference", -1, Quad(), new ushort[] { 0, 1, 2, 0, 2, 3 }),
            },
            floatParameters: new[] { ("alpha", 0.5f), ("gloss", 2.0f) },
            vectorParameters: new[] { ("tint", "hue", new Vector4(1f, 2f, 3f, 4f)), ("wear", "", new Vector4(0f, 0f, 0f, 1f)) });

        var file = WarscapeEquipmentLibraryFile.Read(bytes, Path);

        Assert.Equal(Path, file.Path);
        Assert.Equal(2, file.Parts.Count);
        var first = file.Parts[0];
        Assert.Equal("rigid_equip_test_musket01_lod1", first.Name);
        Assert.Equal(1, first.BoneIndex);
        Assert.Equal(new ushort[] { 0, 1, 2 }, first.Indices);
        Assert.Equal(new Vector3(0f, 0f, 0f), first.Vertices[0].Position);
        Assert.Equal(new Vector3(0f, 0f, 1f), first.Vertices[0].Normal);
        Assert.Equal(new Vector2(0.25f, 0.75f), first.Vertices[0].TextureCoordinates);
        Assert.Equal(new Vector3(1f, 0f, 0f), first.Vertices[1].Position);

        var reference = file.Parts[1];
        Assert.Equal("Reference", reference.Name);
        Assert.Equal(-1, reference.BoneIndex);
        Assert.Equal(4, reference.Vertices.Count);
        Assert.Equal(6, reference.Indices.Count);

        Assert.Equal(new[] { "alpha", "gloss" }, file.FloatParameters.Select(p => p.Name));
        Assert.Equal(new[] { 0.5f, 2.0f }, file.FloatParameters.Select(p => p.Value));
        Assert.Equal(new[] { "tint", "wear" }, file.VectorParameters.Select(p => p.Name));
        Assert.Equal(new[] { "hue", "" }, file.VectorParameters.Select(p => p.Text));
        Assert.Equal(new Vector4(1f, 2f, 3f, 4f), file.VectorParameters[0].Value);
    }

    [Fact]
    public void RejectsWrongFormat()
    {
        var bytes = Build(new[] { new SyntheticPart("a", 1, Triangle(), new ushort[] { 0, 1, 2 }) }, format: 0);

        AssertRejected(bytes, "format 0");
    }

    [Fact]
    public void RejectsTruncation()
    {
        var bytes = Build(new[] { new SyntheticPart("a", 1, Triangle(), new ushort[] { 0, 1, 2 }) });
        var truncated = bytes[..^5];

        AssertRejected(truncated, "needs");
    }

    [Fact]
    public void RejectsHugePartCountBeforeAllocating()
    {
        var bytes = Build(new[] { new SyntheticPart("a", 1, Triangle(), new ushort[] { 0, 1, 2 }) });
        WriteU32(bytes, 16, 500_000_000);

        AssertRejected(bytes, "parts");
    }

    [Fact]
    public void RejectsHugeVertexCountBeforeAllocating()
    {
        var bytes = Build(new[] { new SyntheticPart("a", 1, Triangle(), new ushort[] { 0, 1, 2 }) });
        // The first part's vertex count sits after the 80-byte name and the 4-byte bone index.
        WriteU32(bytes, HeaderBytes + 84, uint.MaxValue - 2);

        AssertRejected(bytes, "vertices");
    }

    [Fact]
    public void RejectsIndexOutOfRange()
    {
        var bytes = Build(new[] { new SyntheticPart("a", 1, Triangle(), new ushort[] { 0, 1, 3 }) });

        AssertRejected(bytes, "index 3");
    }

    [Fact]
    public void RejectsNonFinitePosition()
    {
        var triangle = Triangle();
        triangle[1] = (new Vector3(float.NaN, 0f, 0f), new Vector3(0f, 0f, 1f), new Vector2(0f, 0f));
        var bytes = Build(new[] { new SyntheticPart("a", 1, triangle, new ushort[] { 0, 1, 2 }) });

        AssertRejected(bytes, "non-finite");
    }

    [Fact]
    public void RejectsTrailingBytes()
    {
        var bytes = Build(new[] { new SyntheticPart("a", 1, Triangle(), new ushort[] { 0, 1, 2 }) });
        var padded = bytes.Concat(new byte[] { 0, 0, 0 }).ToArray();

        AssertRejected(padded, "3 trailing bytes");
    }

    private const int HeaderBytes = 36;

    private static void AssertRejected(byte[] bytes, string reason)
    {
        var error = Assert.Throws<InvalidDataException>(() => WarscapeEquipmentLibraryFile.Read(bytes, Path));
        Assert.Contains(Path, error.Message);
        Assert.Contains(reason, error.Message);
    }

    private static (Vector3 Position, Vector3 Normal, Vector2 Uv)[] Triangle()
    {
        return new[]
        {
            (new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f), new Vector2(0.25f, 0.75f)),
            (new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 1f), new Vector2(0.5f, 0.5f)),
            (new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f), new Vector2(0f, 1f)),
        };
    }

    private static (Vector3 Position, Vector3 Normal, Vector2 Uv)[] Quad()
    {
        return new[]
        {
            (new Vector3(0f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector2(0f, 0f)),
            (new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector2(1f, 0f)),
            (new Vector3(1f, 1f, 0f), new Vector3(0f, 1f, 0f), new Vector2(1f, 1f)),
            (new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f), new Vector2(0f, 1f)),
        };
    }

    private static void WriteU32(byte[] bytes, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    private sealed record SyntheticPart(
        string Name,
        int Bone,
        (Vector3 Position, Vector3 Normal, Vector2 Uv)[] Vertices,
        ushort[] Indices);

    /// <summary>Writes a format 2 library: header, parts, float parameters, then vector parameters.</summary>
    private static byte[] Build(
        IReadOnlyList<SyntheticPart> parts,
        uint format = 2,
        IReadOnlyList<(string Name, float Value)>? floatParameters = null,
        IReadOnlyList<(string Name, string Text, Vector4 Value)>? vectorParameters = null)
    {
        floatParameters ??= Array.Empty<(string, float)>();
        vectorParameters ??= Array.Empty<(string, string, Vector4)>();
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("VMPF"));
            writer.Write(0u);
            writer.Write(format);
            writer.Write(0u);
            writer.Write((uint)parts.Count);
            writer.Write((uint)parts.Sum(p => p.Vertices.Length));
            writer.Write((uint)parts.Sum(p => p.Indices.Length));
            writer.Write((uint)floatParameters.Count);
            writer.Write((uint)vectorParameters.Count);

            foreach (var part in parts)
            {
                WriteField(writer, part.Name, 80);
                writer.Write(part.Bone);
                writer.Write((uint)part.Vertices.Length);
                writer.Write((uint)part.Indices.Length);
                foreach (var vertex in part.Vertices)
                {
                    writer.Write(vertex.Position.X);
                    writer.Write(vertex.Position.Y);
                    writer.Write(vertex.Position.Z);
                    writer.Write(vertex.Normal.X);
                    writer.Write(vertex.Normal.Y);
                    writer.Write(vertex.Normal.Z);
                    writer.Write(0f);
                    writer.Write(vertex.Uv.X);
                    writer.Write(vertex.Uv.Y);
                    writer.Write(new byte[VertexTail]);
                }

                foreach (var index in part.Indices)
                {
                    writer.Write(index);
                }
            }

            foreach (var (name, value) in floatParameters)
            {
                WriteField(writer, name, 64);
                writer.Write(value);
            }

            foreach (var (name, text, value) in vectorParameters)
            {
                WriteField(writer, name, 64);
                var chars = Encoding.Unicode.GetBytes(text);
                writer.Write((ushort)text.Length);
                writer.Write(chars);
                writer.Write(value.X);
                writer.Write(value.Y);
                writer.Write(value.Z);
                writer.Write(value.W);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Bytes 36 to 63 of a vertex: the part of the record the reader does not decode.</summary>
    private const int VertexTail = 28;

    private static void WriteField(BinaryWriter writer, string text, int size)
    {
        var bytes = new byte[size];
        Encoding.Unicode.GetBytes(text).CopyTo(bytes, 0);
        writer.Write(bytes);
    }
}
