#nullable enable

using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// One RMV2 mesh section. Positions are source space with the pivot not applied; <see cref="Pivot"/>
/// carries the 12-byte material tail for the caller. <see cref="VertexBlock"/> keeps the raw bytes
/// for layouts the reader does not decode.
/// </summary>
public sealed class Rmv2Mesh
{
    public Rmv2Mesh(
        int index,
        long offset,
        ushort materialId,
        ushort renderFlags,
        uint sectionSize,
        uint vertexCount,
        int stride,
        Rmv2VertexLayout layout,
        Vector3 boundsMin,
        Vector3 boundsMax,
        string modelName,
        string? shaderName,
        IReadOnlyList<string> textureSlots,
        byte[] tail,
        string? conditionText,
        Vector3? pivot,
        byte[] vertexBlock,
        IReadOnlyList<Rmv2Vertex> vertices,
        ushort[] indices,
        int? boneIndex)
    {
        Index = index;
        Offset = offset;
        MaterialId = materialId;
        RenderFlags = renderFlags;
        SectionSize = sectionSize;
        VertexCount = vertexCount;
        Stride = stride;
        Layout = layout;
        BoundsMin = boundsMin;
        BoundsMax = boundsMax;
        ModelName = modelName;
        ShaderName = shaderName;
        TextureSlots = textureSlots;
        Tail = tail;
        ConditionText = conditionText;
        Pivot = pivot;
        VertexBlock = vertexBlock;
        Vertices = vertices;
        Indices = indices;
        BoneIndex = boneIndex;
    }

    public int Index { get; }

    /// <summary>Absolute file offset of the mesh section.</summary>
    public long Offset { get; }

    public ushort MaterialId { get; }

    public ushort RenderFlags { get; }

    public uint SectionSize { get; }

    public uint VertexCount { get; }

    public uint IndexCount => (uint)Indices.Length;

    /// <summary>Bytes per vertex, or 0 when the mesh has no vertex block.</summary>
    public int Stride { get; }

    public Rmv2VertexLayout Layout { get; }

    public Vector3 BoundsMin { get; }

    public Vector3 BoundsMax { get; }

    /// <summary>Model name from the material block; empty when the block has none.</summary>
    public string ModelName { get; }

    /// <summary>Shader name; present in version 2 only.</summary>
    public string? ShaderName { get; }

    /// <summary>Every 512-byte texture slot; empty slots hold an empty string.</summary>
    public IReadOnlyList<string> TextureSlots { get; }

    /// <summary>Material tail bytes after the texture slots.</summary>
    public byte[] Tail { get; }

    /// <summary>Condition text from the tail, or null when the tail size carries none.</summary>
    public string? ConditionText { get; }

    /// <summary>Pivot from a 12-byte material tail; added to every position by the importer.</summary>
    public Vector3? Pivot { get; }

    public byte[] VertexBlock { get; }

    /// <summary>Decoded vertices; empty when the layout is unknown or the mesh has no vertices.</summary>
    public IReadOnlyList<Rmv2Vertex> Vertices { get; }

    public ushort[] Indices { get; }

    /// <summary>
    /// Skeleton bone that owns the mesh: the i32 of a 4-byte material tail when it is 0 or more, otherwise
    /// null. Bound vertices are stored in that bone's space; the importer poses them on the clip's frame 0.
    /// </summary>
    public int? BoneIndex { get; }

    /// <summary>
    /// Layout for a mesh of the given version, material id, and stride. Table: deep dive section 3,
    /// "Vertex stride". Stride 16 and 40 are version 2 only; stride 44 is versions 0 and 1 only.
    /// </summary>
    internal static Rmv2VertexLayout ResolveLayout(uint version, ushort materialId, int stride)
    {
        return stride switch
        {
            12 => Rmv2VertexLayout.Half12,
            16 when version == 2 && materialId == 14 => Rmv2VertexLayout.Half16,
            28 when materialId is 29 or 30 => Rmv2VertexLayout.Half28Flags,
            32 => Rmv2VertexLayout.Half32,
            40 when version == 2 && materialId == 62 => Rmv2VertexLayout.Half40,
            44 when version < 2 => Rmv2VertexLayout.Float44,
            52 => Rmv2VertexLayout.Half52Vegetation,
            _ => Rmv2VertexLayout.Unknown,
        };
    }
}
