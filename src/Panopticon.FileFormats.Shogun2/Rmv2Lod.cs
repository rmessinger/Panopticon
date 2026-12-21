#nullable enable

using System.Collections.Generic;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// One RMV2 LOD: the 20-byte table entry and the meshes it walks from the first mesh offset.
/// The two byte totals are kept as declared; they are not validated (bow wave LODs declare 0).
/// </summary>
public sealed class Rmv2Lod
{
    public Rmv2Lod(
        uint meshCount,
        uint totalVertexBytes,
        uint totalIndexBytes,
        uint firstMeshOffset,
        float lodDistance,
        IReadOnlyList<Rmv2Mesh> meshes)
    {
        MeshCount = meshCount;
        TotalVertexBytes = totalVertexBytes;
        TotalIndexBytes = totalIndexBytes;
        FirstMeshOffset = firstMeshOffset;
        LodDistance = lodDistance;
        Meshes = meshes;
    }

    public uint MeshCount { get; }

    public uint TotalVertexBytes { get; }

    public uint TotalIndexBytes { get; }

    /// <summary>Absolute file offset of the first mesh.</summary>
    public uint FirstMeshOffset { get; }

    public float LodDistance { get; }

    public IReadOnlyList<Rmv2Mesh> Meshes { get; }
}
