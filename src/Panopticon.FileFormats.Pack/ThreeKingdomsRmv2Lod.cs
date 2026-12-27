#nullable enable
using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

/// <summary>A level of detail in a THREE KINGDOMS RMV2 model.</summary>
public sealed class ThreeKingdomsRmv2Lod
{
    internal ThreeKingdomsRmv2Lod(float distance, uint authoredIndex, IReadOnlyList<ThreeKingdomsRmv2Mesh> meshes)
    {
        Distance = distance;
        AuthoredIndex = authoredIndex;
        Meshes = meshes;
    }

    /// <summary>Visibility distance.</summary>
    public float Distance { get; }

    /// <summary>Authored LOD index.</summary>
    public uint AuthoredIndex { get; }

    /// <summary>Meshes in this LOD.</summary>
    public IReadOnlyList<ThreeKingdomsRmv2Mesh> Meshes { get; }
}
