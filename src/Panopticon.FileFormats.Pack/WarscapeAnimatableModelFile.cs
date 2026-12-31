#nullable enable
using System;
using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// EMPIRE and NAPOLEON <c>.animatable_rigid_model</c>: a non-zero part count, then part records that end exactly at EOF.
/// Each part is a rigid mesh bound to one bone. There is no bounds block.
/// </summary>
public sealed class WarscapeAnimatableModelFile
{
    private WarscapeAnimatableModelFile(string path, IReadOnlyList<WarscapeRigidPart> parts)
    {
        Path = path;
        Parts = parts;
    }

    /// <summary>Source path supplied to the reader.</summary>
    public string Path { get; }

    /// <summary>Parts in file order.</summary>
    public IReadOnlyList<WarscapeRigidPart> Parts { get; }

    /// <summary>Reads an animatable rigid model. Throws <see cref="NotSupportedException"/> for a file without the signature or with an unestablished version; <see cref="InvalidDataException"/> for any other defect.</summary>
    public static WarscapeAnimatableModelFile Read(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(path);

        var reader = new WarscapeRigidByteReader(bytes, path);
        uint count = reader.ReadUInt32();
        if (count == 0)
        {
            throw reader.Invalid("part count is zero");
        }

        IReadOnlyList<WarscapeRigidPart> parts = WarscapeRigidPartRecords.Read(reader, count);
        if (reader.Remaining != 0)
        {
            throw reader.Invalid($"{reader.Remaining} trailing bytes follow the last part");
        }

        return new WarscapeAnimatableModelFile(path, parts);
    }
}
