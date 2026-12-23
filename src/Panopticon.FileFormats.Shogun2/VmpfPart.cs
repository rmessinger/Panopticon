#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Bind-pose geometry of one skinned VMPF part in model space (deep dive section 4, "Skinning storage").
/// Arrays align with the part's vertices.
/// </summary>
public sealed class VmpfBindPose
{
    public VmpfBindPose(Vector3[] positions, Vector3[] normals, Vector3[] tangents, Vector3[] binormals)
    {
        Positions = positions;
        Normals = normals;
        Tangents = tangents;
        Binormals = binormals;
    }

    public IReadOnlyList<Vector3> Positions { get; }

    public IReadOnlyList<Vector3> Normals { get; }

    public IReadOnlyList<Vector3> Tangents { get; }

    public IReadOnlyList<Vector3> Binormals { get; }
}

/// <summary>
/// One skinned vertex split per influence, in model space at bind. Position0 and Normal0 are in the bind of
/// <see cref="BoneIndex0"/>; Position1 and Normal1 in the bind of <see cref="BoneIndex1"/>. A single-influence
/// vertex repeats influence 0 in the second slot with <see cref="Weight0"/> 1. Tangent and binormal are the
/// weight-blended bind directions.
/// </summary>
public readonly record struct VmpfInfluenceVertex(
    Vector3 Position0,
    Vector3 Position1,
    Vector3 Normal0,
    Vector3 Normal1,
    Vector3 Tangent,
    Vector3 Binormal,
    byte BoneIndex0,
    byte BoneIndex1,
    float Weight0,
    bool SingleInfluence);

/// <summary>
/// One VMPF part: vertex block and 16-bit index block. Format 2 parts also carry a name, a bone
/// index (-1 when absent), and three material names; formats 0 and 1 leave them empty or -1.
/// </summary>
public sealed class VmpfPart
{
    private readonly string _path;

    internal VmpfPart(
        string path,
        int index,
        uint version,
        uint vertexFormat,
        string name,
        int boneIndex,
        IReadOnlyList<string> materialNames,
        IReadOnlyList<VmpfVertex> vertices,
        ushort[] indices)
    {
        _path = path;
        Index = index;
        Version = version;
        VertexFormat = vertexFormat;
        Name = name;
        BoneIndex = boneIndex;
        MaterialNames = materialNames;
        Vertices = vertices;
        Indices = indices;
    }

    /// <summary>Zero-based part index within the file.</summary>
    public int Index { get; }

    /// <summary>File version (0, 2, or 3), needed to interpret the skinned second-frame fields.</summary>
    public uint Version { get; }

    public uint VertexFormat { get; }

    /// <summary>Prop name for format 2 parts; empty otherwise.</summary>
    public string Name { get; }

    /// <summary>Reference clip bone index for format 2 parts; -1 when absent or for other formats.</summary>
    public int BoneIndex { get; }

    /// <summary>Three material names for format 2 parts; empty otherwise.</summary>
    public IReadOnlyList<string> MaterialNames { get; }

    public int VertexCount => Vertices.Count;

    public int IndexCount => Indices.Count;

    public IReadOnlyList<VmpfVertex> Vertices { get; }

    public IReadOnlyList<ushort> Indices { get; }

    /// <summary>
    /// Bind-pose geometry in model space for a skinned (format 1) part. <paramref name="boneWorlds"/> holds
    /// the world matrix of each reference clip bone in row-vector form (point * matrix).
    /// </summary>
    public VmpfBindPose GetBindPose(IReadOnlyList<Matrix4x4> boneWorlds)
    {
        ArgumentNullException.ThrowIfNull(boneWorlds);
        if (VertexFormat != 1)
        {
            throw new InvalidOperationException(
                $"VMPF '{_path}' part {Index} has vertex format {VertexFormat}; only format 1 is skinned.");
        }

        var hasSecondFrame = Version != 0;
        var count = Vertices.Count;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var tangents = new Vector3[count];
        var binormals = new Vector3[count];

        for (var i = 0; i < count; i++)
        {
            var v = Vertices[i];
            var bone0 = RequireBone(boneWorlds, i, v.BoneIndex0);
            var twoInfluences = v.Weight0 < 255;
            var w0 = v.Weight0 / 255.0f;

            if (!twoInfluences)
            {
                positions[i] = Vector3.Transform(v.Position0, bone0);
                normals[i] = NormalizeOr(Vector3.TransformNormal(v.Normal0, bone0), Vector3.UnitZ);
                tangents[i] = NormalizeOr(Vector3.TransformNormal(v.Tangent0, bone0), Vector3.UnitX);
                binormals[i] = NormalizeOr(Vector3.TransformNormal(v.Binormal0, bone0), Vector3.UnitY);
                continue;
            }

            var bone1 = RequireBone(boneWorlds, i, v.BoneIndex1);
            positions[i] = w0 * Vector3.Transform(v.Position0, bone0)
                + (1.0f - w0) * Vector3.Transform(v.Position1, bone1);
            normals[i] = NormalizeOr(
                w0 * Vector3.TransformNormal(v.Normal0, bone0)
                + (1.0f - w0) * Vector3.TransformNormal(v.Normal1, bone1),
                NormalizeOr(Vector3.TransformNormal(v.Normal0, bone0), Vector3.UnitZ));

            tangents[i] = BlendDirection(v.Tangent0, v.Tangent1, bone0, boneWorlds, i, v.BoneIndex1, w0, hasSecondFrame, Vector3.UnitX);
            binormals[i] = BlendDirection(v.Binormal0, v.Binormal1, bone0, boneWorlds, i, v.BoneIndex1, w0, hasSecondFrame, Vector3.UnitY);
        }

        return new VmpfBindPose(positions, normals, tangents, binormals);
    }

    /// <summary>
    /// Per-influence bind geometry in model space for a skinned (format 1) part, one entry per vertex. The same
    /// bone worlds as <see cref="GetBindPose"/>; its blended tangents and binormals are used unchanged.
    /// </summary>
    public IReadOnlyList<VmpfInfluenceVertex> GetInfluenceBindPose(IReadOnlyList<Matrix4x4> boneWorlds)
    {
        ArgumentNullException.ThrowIfNull(boneWorlds);
        var blend = GetBindPose(boneWorlds);
        var result = new VmpfInfluenceVertex[Vertices.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var v = Vertices[i];
            var bone0 = RequireBone(boneWorlds, i, v.BoneIndex0);
            var position0 = Vector3.Transform(v.Position0, bone0);
            var normal0 = NormalizeOr(Vector3.TransformNormal(v.Normal0, bone0), Vector3.UnitZ);
            if (v.Weight0 == 255)
            {
                result[i] = new VmpfInfluenceVertex(
                    position0, position0, normal0, normal0, blend.Tangents[i], blend.Binormals[i],
                    v.BoneIndex0, 0, 1.0f, SingleInfluence: true);
                continue;
            }

            var bone1 = RequireBone(boneWorlds, i, v.BoneIndex1);
            result[i] = new VmpfInfluenceVertex(
                position0,
                Vector3.Transform(v.Position1, bone1),
                normal0,
                NormalizeOr(Vector3.TransformNormal(v.Normal1, bone1), normal0),
                blend.Tangents[i],
                blend.Binormals[i],
                v.BoneIndex0,
                v.BoneIndex1,
                v.Weight0 / 255.0f,
                SingleInfluence: false);
        }

        return result;
    }

    private Vector3 BlendDirection(
        Vector3 first,
        Vector3? second,
        Matrix4x4 bone0,
        IReadOnlyList<Matrix4x4> boneWorlds,
        int vertexIndex,
        byte boneIndex1,
        float w0,
        bool hasSecondFrame,
        Vector3 fallback)
    {
        var direction = Vector3.TransformNormal(first, bone0);
        if (hasSecondFrame && second is { } other)
        {
            var bone1 = RequireBone(boneWorlds, vertexIndex, boneIndex1);
            direction = w0 * direction + (1.0f - w0) * Vector3.TransformNormal(other, bone1);
        }

        return NormalizeOr(direction, fallback);
    }

    private Matrix4x4 RequireBone(IReadOnlyList<Matrix4x4> boneWorlds, int vertexIndex, byte boneIndex)
    {
        if (boneIndex >= boneWorlds.Count)
        {
            throw new InvalidDataException(
                $"VMPF '{_path}' part {Index} vertex {vertexIndex} uses bone {boneIndex}, " +
                $"but the reference clip has {boneWorlds.Count} bones.");
        }

        return boneWorlds[boneIndex];
    }

    private static Vector3 NormalizeOr(Vector3 vector, Vector3 fallback)
    {
        var length = vector.Length();
        return length > 0.0f ? vector / length : fallback;
    }
}
