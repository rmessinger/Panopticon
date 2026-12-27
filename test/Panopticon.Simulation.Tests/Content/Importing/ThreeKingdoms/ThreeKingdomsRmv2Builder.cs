#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

internal sealed class ThreeKingdomsRmv2Builder
{
    internal readonly struct MeshSpec
    {
        public MeshSpec(
            ushort material,
            ushort format,
            int stride,
            int vertexCount = 3,
            ushort[]? indices = null,
            int attachmentCount = 0,
            int textureCount = 1,
            byte[]? skin = null)
        {
            Material = material;
            Format = format;
            Stride = stride;
            VertexCount = vertexCount;
            Indices = indices;
            AttachmentCount = attachmentCount;
            TextureCount = textureCount;
            Skin = skin;
        }

        public ushort Material { get; }
        public ushort Format { get; }
        public int Stride { get; }
        public int VertexCount { get; }
        public ushort[]? Indices { get; }
        public int AttachmentCount { get; }
        public int TextureCount { get; }

        /// <summary>
        /// Influence block written at +8 of every vertex for formats 3 (4 bytes: two bone indices, weight0, stored weight1)
        /// and 4 (8 bytes: four bone indices, four weights). Null leaves the bytes zero.
        /// </summary>
        public byte[]? Skin { get; }
    }

    internal readonly struct LodSpec
    {
        public LodSpec(float distance, uint authoredIndex, IReadOnlyList<MeshSpec> meshes)
        {
            Distance = distance;
            AuthoredIndex = authoredIndex;
            Meshes = meshes;
        }

        public float Distance { get; }
        public uint AuthoredIndex { get; }
        public IReadOnlyList<MeshSpec> Meshes { get; }
    }

    public static byte[] Build(uint version = 8, IReadOnlyList<LodSpec>? lods = null)
    {
        lods ??= new[] { new LodSpec(75, 4, new[] { new MeshSpec(68, 0, 32) }) };
        int tableEnd = 140 + lods.Count * 28;
        int cursor = tableEnd;
        var sections = new List<byte[]>();
        var firstOffsets = new int[lods.Count];
        for (int l = 0; l < lods.Count; l++)
        {
            firstOffsets[l] = cursor;
            foreach (MeshSpec spec in lods[l].Meshes)
            {
                byte[] section = BuildSection(spec);
                sections.Add(section);
                cursor += section.Length;
            }
        }

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RMV2"));
        writer.Write(version);
        writer.Write((uint)lods.Count);
        WriteString(writer, "test_skeleton", 128);
        for (int l = 0; l < lods.Count; l++)
        {
            LodSpec lod = lods[l];
            writer.Write((uint)lod.Meshes.Count);
            writer.Write((uint)0);
            writer.Write((uint)0);
            writer.Write((uint)firstOffsets[l]);
            writer.Write(lod.Distance);
            writer.Write(lod.AuthoredIndex);
            writer.Write((uint)0);
        }

        foreach (byte[] section in sections)
        {
            writer.Write(section);
        }

        return output.ToArray();
    }

    // Weights sum to 255 so format 4 layout tests get a valid, non-zero influence block by default.
    private static readonly byte[] DefaultFormat4Skin = { 0, 1, 2, 3, 64, 64, 64, 63 };

    private static byte[] BuildSection(MeshSpec spec)
    {
        ushort[] indices = spec.Indices ?? new ushort[] { 0, 1, 2 };
        int textureStart = 940 + spec.AttachmentCount * 84;
        int vertexOffset = textureStart + spec.TextureCount * 260;
        int indexOffset = vertexOffset + spec.VertexCount * spec.Stride;
        int size = indexOffset + indices.Length * 2;
        byte[] section = new byte[size];
        Put16(section, 0, spec.Material);
        Put32(section, 4, (uint)size);
        Put32(section, 8, (uint)vertexOffset);
        Put32(section, 12, (uint)spec.VertexCount);
        Put32(section, 16, (uint)indexOffset);
        Put32(section, 20, (uint)indices.Length);
        WriteField(section, 48, 12, "test_shader");
        Put16(section, 80, spec.Format);
        WriteField(section, 82, 32, "test_model");
        WriteField(section, 114, 256, "VariantMeshes/test");
        PutF32(section, 628, 1.25f);
        PutF32(section, 632, 2.5f);
        PutF32(section, 636, 3.75f);
        Put32(section, 792, (uint)spec.AttachmentCount);
        Put32(section, 796, (uint)spec.TextureCount);
        for (int texture = 0; texture < spec.TextureCount; texture++)
        {
            int p = textureStart + texture * 260;
            Put32(section, p, (uint)(100 + texture));
            WriteField(section, p + 4, 256, $"textures/tex{texture}.dds");
        }

        for (int vertex = 0; vertex < spec.VertexCount; vertex++)
        {
            int p = vertexOffset + vertex * spec.Stride;
            PutHalf(section, p, 1);
            PutHalf(section, p + 2, 2);
            PutHalf(section, p + 4, 3);
            PutHalf(section, p + 6, vertex == 0 ? 2 : 0);
            int normalOffset = spec.Format switch { 0 => 16, 3 => 12, _ => 16 };
            int uvOffset = spec.Format switch { 0 => 8, 3 => 16, _ => 20 };
            int bitangentOffset = spec.Format switch { 0 => 24, 3 => 20, _ => 24 };
            int tangentOffset = spec.Format switch { 0 => 20, 3 => 24, _ => 28 };
            PutHalf(section, p + uvOffset, 0.25f);
            PutHalf(section, p + uvOffset + 2, 0.75f);
            if (spec.Format == 0)
            {
                PutHalf(section, p + 12, 0.5f);
                PutHalf(section, p + 14, 1f);
            }

            PutBytes(section, p + normalOffset, new byte[] { 32, 64, 96, 0 });
            PutBytes(section, p + tangentOffset, new byte[] { 128, 160, 192, 0 });
            PutBytes(section, p + bitangentOffset, new byte[] { 16, 48, 80, 0 });
            byte[]? skin = spec.Skin ?? (spec.Format == 4 ? DefaultFormat4Skin : null);
            if (skin != null && spec.Format is 3 or 4)
            {
                PutBytes(section, p + 8, skin);
            }
        }

        for (int i = 0; i < indices.Length; i++)
        {
            Put16(section, indexOffset + i * 2, indices[i]);
        }

        return section;
    }

    private static void PutBytes(byte[] data, int offset, byte[] bytes)
    {
        bytes.CopyTo(data, offset);
    }

    private static void Put16(byte[] data, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);
    }

    private static void Put32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private static void PutF32(byte[] data, int offset, float value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(offset), value);
    }

    private static void PutHalf(byte[] data, int offset, float value)
    {
        Put16(data, offset, BitConverter.HalfToUInt16Bits((Half)value));
    }

    private static void WriteString(BinaryWriter writer, string value, int width)
    {
        writer.Write(Encoding.UTF8.GetBytes(value.PadRight(width, '\0'))[..width]);
    }

    private static void WriteField(byte[] data, int offset, int width, string value)
    {
        Encoding.UTF8.GetBytes(value).AsSpan(0, Math.Min(value.Length, width)).CopyTo(data.AsSpan(offset));
    }
}
