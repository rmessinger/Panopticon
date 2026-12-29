#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// EMPIRE and NAPOLEON <c>.rigid_model_animation</c>: part records followed by one embedded <c>.anim</c> clip that
/// fills the rest of the file. A zero part count is valid; the file is then the clip alone.
/// </summary>
public sealed class WarscapeRigidAnimationFile
{
    private const int ClipBoneCountOffset = 8;

    private WarscapeRigidAnimationFile(string path, IReadOnlyList<WarscapeRigidPart> parts, uint boneCount, ReadOnlyMemory<byte> clipBytes)
    {
        Path = path;
        Parts = parts;
        BoneCount = boneCount;
        ClipBytes = clipBytes;
    }

    /// <summary>Source path supplied to the reader.</summary>
    public string Path { get; }

    /// <summary>Parts in file order. Empty when the file is a clip only.</summary>
    public IReadOnlyList<WarscapeRigidPart> Parts { get; }

    /// <summary>Bone count of the embedded clip. Every part bone index is below it.</summary>
    public uint BoneCount { get; }

    /// <summary>Copy of the embedded <c>.anim</c> clip bytes, from the end of the part records to EOF.</summary>
    public ReadOnlyMemory<byte> ClipBytes { get; }

    /// <summary>Reads a rigid model animation. Throws <see cref="NotSupportedException"/> for a missing signature, an unestablished version, or a clip in a layout other than frame-rate-first with names; <see cref="InvalidDataException"/> for any other defect.</summary>
    public static WarscapeRigidAnimationFile Read(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(path);

        var reader = new WarscapeRigidByteReader(bytes, path);
        uint count = reader.ReadUInt32();
        IReadOnlyList<WarscapeRigidPart> parts = WarscapeRigidPartRecords.Read(reader, count);

        ReadOnlySpan<byte> clip = bytes.AsSpan(reader.Position);
        WarscapeAnimLayoutKind layout = WarscapeAnimLayout.Detect(clip);
        switch (layout)
        {
            case WarscapeAnimLayoutKind.Records40:
                break;
            case WarscapeAnimLayoutKind.Records28:
            case WarscapeAnimLayoutKind.NoBoneNames:
                throw new NotSupportedException(
                    $"RIGID animation '{path}' embedded clip uses the {layout} layout; only Records40 is established.");
            default:
                throw reader.Invalid("embedded clip matches no known layout");
        }

        uint boneCount = BinaryPrimitives.ReadUInt32LittleEndian(clip.Slice(ClipBoneCountOffset));
        foreach (WarscapeRigidPart part in parts)
        {
            if (part.BoneIndex >= boneCount)
            {
                throw new InvalidDataException(
                    $"RIGID animation '{path}': bone index {part.BoneIndex} is not below the clip bone count {boneCount}.");
            }
        }

        return new WarscapeRigidAnimationFile(path, parts, boneCount, clip.ToArray());
    }
}
