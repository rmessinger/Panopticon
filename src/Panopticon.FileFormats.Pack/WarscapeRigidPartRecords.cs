#nullable enable
using System;
using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Reads the part records shared by <c>.animatable_rigid_model</c> and <c>.rigid_model_animation</c>: signature,
/// version, the <c>.rigid_model</c> mesh body, then a bone index. The count is read by the caller.
/// </summary>
internal static class WarscapeRigidPartRecords
{
    public static List<WarscapeRigidPart> Read(WarscapeRigidByteReader reader, uint count)
    {
        // No up-front capacity: the count comes from the file and the loop stops when the bytes run out.
        var parts = new List<WarscapeRigidPart>();
        for (uint index = 0; index < count; index++)
        {
            parts.Add(ReadRecord(reader, index));
        }

        return parts;
    }

    private static WarscapeRigidPart ReadRecord(WarscapeRigidByteReader reader, uint index)
    {
        uint magic = reader.ReadUInt32();
        if (magic != WarscapeRigidModelFile.Signature)
        {
            if (index == 0)
            {
                throw new NotSupportedException($"RIGID '{reader.SourcePath}' has no 0x12345678 signature at offset 4.");
            }

            throw reader.Invalid($"part {index} magic 0x{magic:X8} is not 0x12345678");
        }

        uint version = reader.ReadUInt32();
        if (version is not (4 or 5))
        {
            throw new NotSupportedException(
                $"RIGID '{reader.SourcePath}' part {index}: rigid_model version {version} layout is not established.");
        }

        WarscapeRigidMesh mesh = WarscapeRigidMesh.ReadBody(reader, version);
        uint boneIndex = reader.ReadUInt32();
        return new WarscapeRigidPart(mesh, boneIndex);
    }
}
