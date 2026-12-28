#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Reads NAPOLEON <c>.variant_part_mesh</c> files (VMPF version 0) and checks the skinned joint map against the human
/// reference pose. Format 2 files (equipment libraries) are rejected before parsing. Parsed files are cached per path.
/// </summary>
internal sealed class NapoleonVariantPartLoader
{
    private const uint SupportedVersion = 0;
    private const uint EquipmentLibraryFormat = 2;
    private const int VersionOffset = 4;
    private const int FormatOffset = 8;
    private const int MinimumHeader = 12;
    private const float JointToleranceMetres = 0.25f;
    private const double JointPercentile = 0.99;

    private readonly FileSystem _fileSystem;
    private readonly Dictionary<string, VmpfFile> _files = new(StringComparer.OrdinalIgnoreCase);

    public NapoleonVariantPartLoader(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Parses the part file at <paramref name="path"/>. Throws <see cref="NotSupportedException"/> for a version 0 equipment
    /// library, and <see cref="InvalidDataException"/> for a missing file, another version, a malformed layout, or trailing bytes.
    /// </summary>
    public VmpfFile Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (_files.TryGetValue(path, out var cached))
        {
            return cached;
        }

        var entry = _fileSystem.GetFile(path)
            ?? throw new InvalidDataException(WarscapePaths.MissingReason(path));
        byte[] data;
        using (var stream = entry.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            data = buffer.ToArray();
        }

        CheckHeader(path, data);
        var file = VmpfFile.Read(new MemoryStream(data), path);
        if (file.TrailingByteCount != 0)
        {
            throw new InvalidDataException(
                $"VMPF '{path}' has {file.TrailingByteCount} trailing bytes after its last field; the layout is not fully consumed.");
        }

        if (file.Parts.Count == 0)
        {
            throw new InvalidDataException($"VMPF '{path}' has no parts.");
        }

        _files[path] = file;
        return file;
    }

    /// <summary>
    /// Checks every influence bone index against <paramref name="referenceWorlds"/>, then the two-influence disagreement:
    /// the 99th percentile of the distance between the two influence positions, in the reference pose, must be at most
    /// 0.25 m. Returns the per-vertex influence geometry.
    /// </summary>
    public static IReadOnlyList<VmpfInfluenceVertex> SkinnedInfluences(
        string path,
        VmpfPart part,
        IReadOnlyList<Matrix4x4> referenceWorlds)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(referenceWorlds);

        var boneCount = referenceWorlds.Count;
        var distances = new List<float>(part.VertexCount);
        for (var i = 0; i < part.VertexCount; i++)
        {
            var v = part.Vertices[i];
            if (v.BoneIndex0 >= boneCount)
            {
                throw new InvalidDataException(
                    $"VMPF '{path}' part {part.Index} vertex {i} uses bone {v.BoneIndex0}; the human reference has {boneCount} bones.");
            }

            if (v.BoneIndex1 >= boneCount)
            {
                throw new InvalidDataException(
                    $"VMPF '{path}' part {part.Index} vertex {i} uses bone {v.BoneIndex1}; the human reference has {boneCount} bones.");
            }

            if (v.Weight0 >= byte.MaxValue)
            {
                continue;
            }

            var a = Vector3.Transform(v.Position0, referenceWorlds[v.BoneIndex0]);
            var b = Vector3.Transform(v.Position1, referenceWorlds[v.BoneIndex1]);
            distances.Add(Vector3.Distance(a, b));
        }

        if (distances.Count > 0)
        {
            distances.Sort();
            var index = Math.Min((int)(distances.Count * JointPercentile), distances.Count - 1);
            var percentile = distances[index];
            if (percentile > JointToleranceMetres)
            {
                throw new InvalidDataException(
                    $"VMPF '{path}' part {part.Index}: joint fit failed; the 99th percentile of the two-influence " +
                    $"disagreement is {percentile:F3} m, above {JointToleranceMetres:F2} m. The joint map does not match the reference skeleton.");
            }
        }

        return part.GetInfluenceBindPose(referenceWorlds);
    }

    private static void CheckHeader(string path, byte[] data)
    {
        if (data.Length < MinimumHeader)
        {
            return;
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(VersionOffset));
        if (version != SupportedVersion)
        {
            throw new InvalidDataException(
                $"VMPF '{path}' has version {version} at offset {VersionOffset}; expected VMPF version 0.");
        }

        var format = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(FormatOffset));
        if (format == EquipmentLibraryFormat)
        {
            throw new NotSupportedException(
                $"VMPF '{path}': equipment library (vertex format 2) is not composed; OP #1205.");
        }
    }
}
