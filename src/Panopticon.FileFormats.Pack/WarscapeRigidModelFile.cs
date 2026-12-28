#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Legacy EMPIRE and NAPOLEON <c>.rigid_model</c>: a mesh count, mesh records, and six file-bounds floats.
/// Versions 4 and 5 share one layout; versions 1 to 3 are rejected. LODs are separate files, so a file holds one LOD.
/// </summary>
public sealed class WarscapeRigidModelFile
{
    /// <summary>Signature at offset 4 and at the start of every mesh record.</summary>
    public const uint Signature = 0x12345678;

    private const int BoundsBytes = 24;

    private WarscapeRigidModelFile(string path, IReadOnlyList<WarscapeRigidMesh> meshes, WarscapeRigidBounds bounds)
    {
        Path = path;
        Meshes = meshes;
        Bounds = bounds;
    }

    /// <summary>Source path supplied to the reader.</summary>
    public string Path { get; }

    /// <summary>Mesh records in file order.</summary>
    public IReadOnlyList<WarscapeRigidMesh> Meshes { get; }

    /// <summary>File bounds in source space. Vertices may lie inside them; they are not required to fill them.</summary>
    public WarscapeRigidBounds Bounds { get; }

    /// <summary>Reads a legacy rigid model. Throws <see cref="NotSupportedException"/> for a file without the signature or with an unestablished version; <see cref="InvalidDataException"/> for any other defect.</summary>
    public static WarscapeRigidModelFile Read(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(path);

        var reader = new WarscapeRigidByteReader(bytes, path);
        uint meshCount = reader.ReadUInt32();
        if (meshCount == 0)
        {
            throw reader.Invalid("mesh count is zero");
        }

        var meshes = new List<WarscapeRigidMesh>();
        for (uint meshIndex = 0; meshIndex < meshCount; meshIndex++)
        {
            meshes.Add(ReadMeshRecord(reader, meshIndex));
        }

        WarscapeRigidBounds bounds = ReadBounds(reader);
        if (reader.Remaining != 0)
        {
            throw reader.Invalid($"{reader.Remaining} trailing bytes follow the bounds");
        }

        return new WarscapeRigidModelFile(path, meshes, bounds);
    }

    private static WarscapeRigidMesh ReadMeshRecord(WarscapeRigidByteReader reader, uint meshIndex)
    {
        uint magic = reader.ReadUInt32();
        if (magic != Signature)
        {
            if (meshIndex == 0)
            {
                throw new NotSupportedException($"RIGID '{reader.SourcePath}' has no 0x12345678 signature at offset 4.");
            }

            throw reader.Invalid($"mesh {meshIndex} magic 0x{magic:X8} is not 0x12345678");
        }

        uint version = reader.ReadUInt32();
        if (version is not (4 or 5))
        {
            throw new NotSupportedException(
                $"RIGID '{reader.SourcePath}' mesh {meshIndex}: rigid_model version {version} layout is not established.");
        }

        return WarscapeRigidMesh.ReadBody(reader, version);
    }

    private static WarscapeRigidBounds ReadBounds(WarscapeRigidByteReader reader)
    {
        reader.Require(BoundsBytes, "bounds block");
        var min = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var max = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        return new WarscapeRigidBounds(min, max);
    }
}
