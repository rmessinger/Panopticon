using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// One synthetic RMV2 mesh. The vertex count is written as given, so a test can declare a block
/// whose length does not divide by the count. Use <see cref="FromBlock"/> for consistent meshes.
/// </summary>
internal sealed record SyntheticRmv2Mesh
{
    public ushort MaterialId { get; init; }

    public string ModelName { get; init; } = "model";

    public string ShaderName { get; init; } = "rigid_default";

    public IReadOnlyList<string> TextureSlots { get; init; } = Array.Empty<string>();

    public byte[] Tail { get; init; } = Array.Empty<byte>();

    public uint VertexCount { get; init; }

    public byte[] VertexBlock { get; init; } = Array.Empty<byte>();

    public IReadOnlyList<ushort> Indices { get; init; } = Array.Empty<ushort>();

    public Vector3 BoundsMin { get; init; }

    public Vector3 BoundsMax { get; init; }

    public static SyntheticRmv2Mesh FromBlock(int stride, byte[] vertexBlock, params ushort[] indices)
    {
        return new SyntheticRmv2Mesh
        {
            VertexCount = (uint)(vertexBlock.Length / stride),
            VertexBlock = vertexBlock,
            Indices = indices,
        };
    }
}

/// <summary>
/// Builds RMV2 byte streams for install-free tests, following the measured layout in deep dive
/// section 3. Offsets are written from the mesh contents, so tests can change a single field or
/// patch bytes afterwards to reach a rejection path.
/// </summary>
internal static class SyntheticRmv2Builder
{
    public const int SkeletonNameBytes = 512;

    public static byte[] Build(uint version, string skeletonName, params IReadOnlyList<SyntheticRmv2Mesh>[] lods)
    {
        var sections = lods
            .Select(lod => lod.Select(mesh => BuildSection(version, mesh)).ToArray())
            .ToArray();

        var headerSize = 12 + 20 * lods.Length + (version >= 1 ? 4 + SkeletonNameBytes : 0);

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RMV2"));
            writer.Write(version);
            writer.Write((uint)lods.Length);

            var offset = headerSize;
            for (var i = 0; i < lods.Length; i++)
            {
                var lod = lods[i];
                writer.Write((uint)lod.Count);
                writer.Write((uint)lod.Sum(mesh => mesh.VertexBlock.Length));
                writer.Write((uint)lod.Sum(mesh => mesh.Indices.Count * 2));
                writer.Write((uint)offset);
                writer.Write(100.0f * (i + 1));
                offset += sections[i].Sum(section => section.Length);
            }

            if (version >= 1)
            {
                writer.Write(0u);
                writer.Write(Utf16Field(skeletonName, SkeletonNameBytes));
            }

            foreach (var lodSections in sections)
            {
                foreach (var section in lodSections)
                {
                    writer.Write(section);
                }
            }
        }

        return stream.ToArray();
    }

    /// <summary>Version 0 tail: 124 bytes of UTF-16 condition text, then 12 f32 of 1.0.</summary>
    public static byte[] DeclaredTail(string condition)
    {
        return Concat(
            Utf16Field(condition, 124),
            Pack(writer =>
            {
                for (var i = 0; i < 12; i++)
                {
                    writer.Write(1.0f);
                }
            }));
    }

    /// <summary>Version 1 and 2 64-byte tail holding condition text.</summary>
    public static byte[] ConditionTail(string condition)
    {
        return Utf16Field(condition, 64);
    }

    /// <summary>One i32 bone index tail (4 bytes): the mesh is bound to that bone.</summary>
    public static byte[] BoneTail(int bone)
    {
        return Pack(writer => writer.Write(bone));
    }

    /// <summary>Three f32 pivot tail (12 bytes).</summary>
    public static byte[] PivotTail(Vector3 pivot)
    {
        return Pack(writer =>
        {
            writer.Write(pivot.X);
            writer.Write(pivot.Y);
            writer.Write(pivot.Z);
        });
    }

    /// <summary>Stride 12: half4 position at 0, half2 uv at 8.</summary>
    public static byte[] Stride12Vertex(Vector4 halfPosition, Vector2 uv0)
    {
        return Pack(writer =>
        {
            WriteHalf4(writer, halfPosition);
            WriteHalf2(writer, uv0);
        });
    }

    /// <summary>Stride 32: half4 position, half2 uv0 and uv1, byte normal, tangent, and binormal, colour.</summary>
    public static byte[] Stride32Vertex(
        Vector3 position,
        Vector3 normal,
        Vector3 tangent,
        Vector3 binormal,
        Vector2 uv0,
        Vector2 uv1)
    {
        return Pack(writer =>
        {
            WriteHalf4(writer, new Vector4(position, 1.0f));
            WriteHalf2(writer, uv0);
            WriteHalf2(writer, uv1);
            WriteByteVector(writer, normal);
            WriteByteVector(writer, tangent);
            WriteByteVector(writer, binormal);
            writer.Write(0xFF000000u);
        });
    }

    /// <summary>Stride 44: f32 position, f32 uv0 at 12, f32 uv2 at 20, byte vectors, colour.</summary>
    public static byte[] Stride44Vertex(
        Vector3 position,
        Vector3 normal,
        Vector3 tangent,
        Vector3 binormal,
        Vector2 uv0,
        Vector2 uv1)
    {
        return Pack(writer =>
        {
            writer.Write(position.X);
            writer.Write(position.Y);
            writer.Write(position.Z);
            writer.Write(uv0.X);
            writer.Write(uv0.Y);
            writer.Write(uv1.X);
            writer.Write(uv1.Y);
            WriteByteVector(writer, normal);
            WriteByteVector(writer, tangent);
            WriteByteVector(writer, binormal);
            writer.Write(0xFF000000u);
        });
    }

    public static byte[] Concat(params byte[][] parts)
    {
        using var stream = new MemoryStream();
        foreach (var part in parts)
        {
            stream.Write(part);
        }

        return stream.ToArray();
    }

    private static byte[] BuildSection(uint version, SyntheticRmv2Mesh mesh)
    {
        var material = BuildMaterial(version, mesh);
        var vertexOffset = 48 + material.Length;
        var indexOffset = vertexOffset + mesh.VertexBlock.Length;
        var sectionSize = indexOffset + 2 * mesh.Indices.Count;

        return Pack(writer =>
        {
            writer.Write(mesh.MaterialId);
            writer.Write((ushort)0);
            writer.Write((uint)sectionSize);
            writer.Write((uint)vertexOffset);
            writer.Write(mesh.VertexCount);
            writer.Write((uint)indexOffset);
            writer.Write((uint)mesh.Indices.Count);
            writer.Write(mesh.BoundsMin.X);
            writer.Write(mesh.BoundsMin.Y);
            writer.Write(mesh.BoundsMin.Z);
            writer.Write(mesh.BoundsMax.X);
            writer.Write(mesh.BoundsMax.Y);
            writer.Write(mesh.BoundsMax.Z);
            writer.Write(material);
            writer.Write(mesh.VertexBlock);
            foreach (var index in mesh.Indices)
            {
                writer.Write(index);
            }
        });
    }

    private static byte[] BuildMaterial(uint version, SyntheticRmv2Mesh mesh)
    {
        if (version == 0 && mesh.MaterialId == 7)
        {
            return Concat(
                Utf16Field(mesh.TextureSlots.FirstOrDefault() ?? string.Empty, 512),
                mesh.Tail);
        }

        var parts = new List<byte[]>();
        if (version == 2)
        {
            parts.Add(Utf16Field(mesh.ShaderName, 64));
        }

        parts.Add(Utf16Field(mesh.ModelName, 64));
        foreach (var slot in mesh.TextureSlots)
        {
            parts.Add(Utf16Field(slot, 512));
        }

        parts.Add(mesh.Tail);
        return Concat(parts.ToArray());
    }

    private static byte[] Utf16Field(string text, int byteCount)
    {
        var field = new byte[byteCount];
        Encoding.Unicode.GetBytes(text).AsSpan(0, Math.Min(byteCount, Encoding.Unicode.GetByteCount(text)))
            .CopyTo(field);
        return field;
    }

    private static void WriteHalf4(BinaryWriter writer, Vector4 value)
    {
        WriteHalf(writer, value.X);
        WriteHalf(writer, value.Y);
        WriteHalf(writer, value.Z);
        WriteHalf(writer, value.W);
    }

    private static void WriteHalf2(BinaryWriter writer, Vector2 value)
    {
        WriteHalf(writer, value.X);
        WriteHalf(writer, value.Y);
    }

    private static void WriteHalf(BinaryWriter writer, float value)
    {
        writer.Write(BitConverter.HalfToUInt16Bits((Half)value));
    }

    private static void WriteByteVector(BinaryWriter writer, Vector3 value)
    {
        // Stored as z, y, x bytes with a zero fourth byte.
        writer.Write(ToByte(value.Z));
        writer.Write(ToByte(value.Y));
        writer.Write(ToByte(value.X));
        writer.Write((byte)0);
    }

    private static byte ToByte(float component)
    {
        return (byte)Math.Clamp(MathF.Round((component + 1.0f) * 0.5f * 255.0f), 0.0f, 255.0f);
    }

    private static byte[] Pack(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            write(writer);
        }

        return stream.ToArray();
    }
}
