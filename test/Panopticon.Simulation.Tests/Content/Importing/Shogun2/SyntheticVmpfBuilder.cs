using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>One synthetic part: raw vertex bytes, indices, and format 2 naming fields.</summary>
internal sealed record SyntheticVmpfPart
{
    public string Name { get; init; } = string.Empty;

    public int Bone { get; init; } = -1;

    public IReadOnlyList<string> Materials { get; init; } = new[] { string.Empty, string.Empty, string.Empty };

    public byte[] VertexBlock { get; init; } = Array.Empty<byte>();

    public IReadOnlyList<ushort> Indices { get; init; } = Array.Empty<ushort>();
}

/// <summary>Synthetic VMPF file description; defaults give a version 3 format 0 file with no trailer.</summary>
internal sealed record SyntheticVmpfFile
{
    public uint Version { get; init; } = 3;

    public uint VertexFormat { get; init; }

    public bool Attachment { get; init; }

    public IReadOnlyList<SyntheticVmpfPart> Parts { get; init; } = Array.Empty<SyntheticVmpfPart>();

    public IReadOnlyList<(string Name, float Value)> FloatParameters { get; init; } = Array.Empty<(string, float)>();

    public IReadOnlyList<(string Name, Vector4 Value)> Vector4Parameters { get; init; } = Array.Empty<(string, Vector4)>();

    public string SkeletonName { get; init; } = "man_shogun";

    public IReadOnlyList<string> MaterialSets { get; init; } = new[] { "mat_a", "mat_b", "mat_c" };

    public int ExtraTrailingBytes { get; init; }
}

/// <summary>
/// Builds VMPF byte streams following deep dive section 4. Vertex bytes are supplied raw through the
/// helpers so tests can pin exact encodings (half floats, byte vectors, weight bytes).
/// </summary>
internal static class SyntheticVmpfBuilder
{
    public const int Format0Stride = 64;
    public const int Format1Stride = 48;
    public const int Format1Version0Stride = 40;

    public static byte[] Build(SyntheticVmpfFile file)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var totalVertices = 0u;
        var totalIndices = 0u;
        foreach (var part in file.Parts)
        {
            totalVertices += (uint)(part.VertexBlock.Length / StrideFor(file));
            totalIndices += (uint)part.Indices.Count;
        }

        writer.Write("VMPF"u8.ToArray());
        writer.Write(file.Version);
        writer.Write(file.VertexFormat);
        writer.Write(file.Attachment ? 1u : 0u);
        writer.Write((uint)file.Parts.Count);
        writer.Write(totalVertices);
        writer.Write(totalIndices);
        writer.Write((uint)file.FloatParameters.Count);
        writer.Write((uint)file.Vector4Parameters.Count);

        foreach (var part in file.Parts)
        {
            if (file.VertexFormat == 2)
            {
                WriteFixed(writer, part.Name, 80);
                writer.Write(part.Bone);
                foreach (var material in part.Materials)
                {
                    WriteFixed(writer, material, 64);
                }
            }

            writer.Write((uint)(part.VertexBlock.Length / StrideFor(file)));
            writer.Write((uint)part.Indices.Count);
            writer.Write(part.VertexBlock);
            foreach (var index in part.Indices)
            {
                writer.Write(index);
            }
        }

        if (file.Attachment && file.VertexFormat != 2)
        {
            WriteFixed(writer, "attach_root", 32);
            for (var i = 0; i < 16; i++)
            {
                writer.Write(i == 0 || i == 5 || i == 10 || i == 15 ? 1.0f : 0.0f);
            }

            writer.Write(7u);
        }

        foreach (var (name, value) in file.FloatParameters)
        {
            WriteFixed(writer, name, 64);
            writer.Write(value);
        }

        foreach (var (name, value) in file.Vector4Parameters)
        {
            if (file.Version == 0)
            {
                WriteFixed(writer, name, 64);
                writer.Write((ushort)name.Length);
                writer.Write(Encoding.Unicode.GetBytes(name));
            }
            else
            {
                WriteFixed(writer, name, 64);
            }

            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
            writer.Write(value.W);
        }

        if (file.VertexFormat == 2)
        {
            WriteFixed(writer, file.SkeletonName, 80);
        }
        else
        {
            var slots = file.Version switch
            {
                3 => new[] { file.SkeletonName }.Concat(file.MaterialSets),
                2 => new[] { file.SkeletonName },
                _ => Array.Empty<string>(),
            };
            foreach (var slot in slots)
            {
                WriteFixed(writer, slot, 64);
            }
        }

        for (var i = 0; i < file.ExtraTrailingBytes; i++)
        {
            writer.Write((byte)0xEE);
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Stride of a vertex in the given file, by format and version (deep dive section 4).</summary>
    public static int StrideFor(SyntheticVmpfFile file)
    {
        return file.VertexFormat switch
        {
            1 => file.Version == 0 ? Format1Version0Stride : Format1Stride,
            _ => Format0Stride,
        };
    }

    /// <summary>One format 0 or format 2 vertex: float position, byte normal, tangent, binormal, and uv.</summary>
    public static byte[] RigidVertex(Vector3 position, byte[] normal, byte[] tangent, byte[] binormal, Vector2 uv)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(position.X);
        writer.Write(position.Y);
        writer.Write(position.Z);
        writer.Write(0.0f);
        writer.Write(Pad(normal, 4));
        writer.Write(Pad(tangent, 4));
        writer.Write(Pad(binormal, 4));
        writer.Write(uv.X);
        writer.Write(uv.Y);
        writer.Write(new byte[8]);
        writer.Write(new byte[4]);
        writer.Write(new byte[8]);
        writer.Write(1.0f);
        writer.Write(1.0f);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>
    /// One skinned vertex. Each 3-byte vector is written as stored bytes (z, y, x order is the caller's
    /// choice). Version 0 omits the tangent 1 and binormal 1 group, so the stride is 40 bytes.
    /// </summary>
    public static byte[] SkinnedVertex(SkinnedVertexSpec spec, uint version)
    {
        var bytes = new byte[version == 0 ? Format1Version0Stride : Format1Stride];
        WriteHalf3(bytes, 0, spec.Position0);
        WriteHalf(bytes, 6, spec.Uv.X);
        WriteHalf3(bytes, 8, spec.Position1);
        WriteHalf(bytes, 14, spec.Uv.Y);
        WriteHalf(bytes, 16, 0.0f);
        WriteHalf(bytes, 18, 1.0f);
        WriteHalf(bytes, 20, 0.0f);
        WriteHalf(bytes, 22, 1.0f);
        spec.Normal0.CopyTo(bytes, 24);
        bytes[27] = spec.Bone0;
        spec.Normal1.CopyTo(bytes, 28);
        bytes[31] = spec.Bone1;
        spec.Tangent0.CopyTo(bytes, 32);
        bytes[35] = spec.Weight0;
        spec.Binormal0.CopyTo(bytes, 36);
        if (version != 0)
        {
            spec.Tangent1.CopyTo(bytes, 40);
            spec.Binormal1.CopyTo(bytes, 44);
        }

        return bytes;
    }

    public static byte[] Half3Bytes(Vector3 value)
    {
        var bytes = new byte[6];
        WriteHalf3(bytes, 0, value);
        return bytes;
    }

    public static byte[] ConcatBlocks(params byte[][] blocks)
    {
        using var stream = new MemoryStream();
        foreach (var block in blocks)
        {
            stream.Write(block);
        }

        return stream.ToArray();
    }

    public static byte[] IndexBytes(params ushort[] indices)
    {
        var bytes = new byte[indices.Length * 2];
        for (var i = 0; i < indices.Length; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(2 * i), indices[i]);
        }

        return bytes;
    }

    /// <summary>Engine world of each skeleton bone at its bind local transform (parents first, row-vector).</summary>
    public static Matrix4x4[] BindWorlds(ImportedSkeleton skeleton)
    {
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (var b = 0; b < worlds.Length; b++)
        {
            var bone = skeleton.Bones[b];
            worlds[b] = bone.ParentIndex < 0 ? bone.BindLocalMatrix : bone.BindLocalMatrix * worlds[bone.ParentIndex];
        }

        return worlds;
    }

    /// <summary>
    /// World of each bone as the runtime composes it: AnimatedOffset * bind from the channels (identity when a bone
    /// has none), then the parent world. Channels are matched by canonical bone name.
    /// </summary>
    public static Matrix4x4[] ComposeRuntimeWorlds(ImportedAnimation animation, ImportedSkeleton bind, int frame)
    {
        var worlds = new Matrix4x4[bind.Bones.Count];
        for (var b = 0; b < bind.Bones.Count; b++)
        {
            var bone = bind.Bones[b];
            var translation = new Vector3(
                FloatAt(animation, bone.Name, ImportedAnimationChannelType.TranslationX, frame),
                FloatAt(animation, bone.Name, ImportedAnimationChannelType.TranslationY, frame),
                FloatAt(animation, bone.Name, ImportedAnimationChannelType.TranslationZ, frame));
            var rotation = QuaternionAt(animation, bone.Name, frame);
            var offset = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
            var animated = offset * bone.BindLocalMatrix;
            worlds[b] = bone.ParentIndex < 0 ? animated : animated * worlds[bone.ParentIndex];
        }

        return worlds;
    }

    /// <summary>One point skinned by one bone: the runtime skin matrix InverseBind * world, row-vector.</summary>
    public static Vector3 SkinPoint(ImportedSkeleton skeleton, IReadOnlyList<Matrix4x4> worlds, uint boneIndex, Vector3 point)
    {
        var bone = skeleton.Bones[(int)boneIndex];
        return Vector3.Transform(point, bone.InverseBindMatrix * worlds[(int)boneIndex]);
    }

    /// <summary>Vertex position as the shader blends it: w0 * skin(BoneIndex0, Position) + w1 * skin(BoneIndex1, Position1).</summary>
    public static Vector3 SkinVertex(ImportedSkeleton skeleton, IReadOnlyList<Matrix4x4> worlds, ImportedVertex vertex)
    {
        var secondary = vertex.SecondaryPosition ?? vertex.Position;
        return SkinPoint(skeleton, worlds, vertex.BoneIndex0, vertex.Position) * vertex.BoneWeight0
            + SkinPoint(skeleton, worlds, vertex.BoneIndex1, secondary) * vertex.BoneWeight1;
    }

    private static float FloatAt(ImportedAnimation animation, string bone, ImportedAnimationChannelType type, int frame)
    {
        var channel = animation.Channels.FirstOrDefault(c => c.Target.BoneName == bone && c.ChannelType == type);
        return channel is null ? 0.0f : channel.Keyframes[frame].FloatValue;
    }

    private static Quaternion QuaternionAt(ImportedAnimation animation, string bone, int frame)
    {
        var channel = animation.Channels.FirstOrDefault(
            c => c.Target.BoneName == bone && c.ChannelType == ImportedAnimationChannelType.Quaternion);
        return channel is null ? Quaternion.Identity : channel.Keyframes[frame].QuaternionValue;
    }

    private static void WriteHalf3(byte[] bytes, int offset, Vector3 value)
    {
        WriteHalf(bytes, offset, value.X);
        WriteHalf(bytes, offset + 2, value.Y);
        WriteHalf(bytes, offset + 4, value.Z);
    }

    private static void WriteHalf(byte[] bytes, int offset, float value)
    {
        BitConverter.TryWriteBytes(bytes.AsSpan(offset), (Half)value);
    }

    private static byte[] Pad(byte[] bytes, int length)
    {
        var padded = new byte[length];
        bytes.CopyTo(padded, 0);
        return padded;
    }

    private static void WriteFixed(BinaryWriter writer, string text, int length)
    {
        var bytes = new byte[length];
        Encoding.Unicode.GetBytes(text).AsSpan(0, Math.Min(length, text.Length * 2)).CopyTo(bytes);
        writer.Write(bytes);
    }
}

/// <summary>One skinned vertex as stored: half positions per influence, uv, bone and weight bytes, and vectors.</summary>
internal sealed record SkinnedVertexSpec
{
    public Vector3 Position0 { get; init; }

    public Vector3 Position1 { get; init; }

    public Vector2 Uv { get; init; }

    public byte[] Normal0 { get; init; } = new byte[3];

    public byte[] Normal1 { get; init; } = new byte[3];

    public byte Bone0 { get; init; }

    public byte Bone1 { get; init; }

    public byte Weight0 { get; init; } = 255;

    public byte[] Tangent0 { get; init; } = new byte[3];

    public byte[] Binormal0 { get; init; } = new byte[3];

    public byte[] Tangent1 { get; init; } = new byte[3];

    public byte[] Binormal1 { get; init; } = new byte[3];
}
