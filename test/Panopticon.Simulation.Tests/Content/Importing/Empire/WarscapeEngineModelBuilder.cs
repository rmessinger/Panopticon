using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.FileFormats.Pack;
using Panopticon.Tests.Data.Dds;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Writes <c>.animatable_rigid_model</c> and <c>.rigid_model_animation</c> bytes from <see cref="WarscapeRigidMeshSpec"/>
/// records. Install-free. Part records reuse <see cref="WarscapeRigidBuilder"/> and drop its count and bounds block.
/// </summary>
internal static class WarscapeEngineModelBuilder
{
    /// <summary>Writes the count, then each part record, with no bounds block and no trailing bytes.</summary>
    public static byte[] BuildAnimatable(IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> parts, uint? countField = null)
    {
        return Concat(Count(countField ?? (uint)parts.Count), Records(parts));
    }

    /// <summary>Writes the count, the part records, then the clip bytes as the remainder of the file.</summary>
    public static byte[] BuildAnimation(
        IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> parts,
        byte[] clip,
        uint? countField = null)
    {
        return Concat(Count(countField ?? (uint)parts.Count), Records(parts), clip);
    }

    /// <summary>Writes a frame-rate-first <c>.anim</c> clip with <paramref name="boneCount"/> bones and one identity frame.</summary>
    public static byte[] BuildClip(uint boneCount)
    {
        var bones = new List<(string Name, int Parent)>();
        var frame = new List<(Vector3 Translation, Quaternion Rotation)>();
        for (int bone = 0; bone < boneCount; bone++)
        {
            bones.Add(($"bone_{bone}", -1));
            frame.Add((Vector3.Zero, Quaternion.Identity));
        }

        return WarscapeAnimBuilder.Build(bones, new[] { frame });
    }

    /// <summary>Writes a frame-rate-first <c>.anim</c> clip from authored bones and frames.</summary>
    public static byte[] BuildClip(
        IReadOnlyList<(string Name, int Parent)> bones,
        IReadOnlyList<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> frames)
    {
        return WarscapeAnimBuilder.Build(bones, frames);
    }

    /// <summary>A 4x4 DXT1 texture. Every texture file written by these tests is one of these.</summary>
    public static byte[] Dxt1Texture()
    {
        return SyntheticDdsBuilder.Build(4, 4, 0x31545844, SyntheticDdsBuilder.BuildPayload(4, 4, 8));
    }

    /// <summary>One part record: signature, version, mesh body, bone index.</summary>
    public static byte[] Record(WarscapeRigidMeshSpec mesh, uint boneIndex)
    {
        // A one-mesh rigid model is a 4-byte count, the record, and a 24-byte bounds block.
        byte[] rigid = WarscapeRigidBuilder.Build(new[] { mesh });
        byte[] body = rigid.AsSpan(4, rigid.Length - 4 - 24).ToArray();
        return Concat(body, U32(boneIndex));
    }

    private static byte[] Records(IReadOnlyList<(WarscapeRigidMeshSpec Mesh, uint BoneIndex)> parts)
    {
        return Concat(parts.Select(part => Record(part.Mesh, part.BoneIndex)).ToArray());
    }

    private static byte[] Count(uint value)
    {
        return U32(value);
    }

    private static byte[] U32(uint value)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(value);
        }

        return stream.ToArray();
    }

    private static byte[] Concat(params byte[][] parts)
    {
        using var stream = new MemoryStream();
        foreach (byte[] part in parts)
        {
            stream.Write(part, 0, part.Length);
        }

        return stream.ToArray();
    }
}
