#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>
/// One structural section: a storey (or roof) of one building part inside one structure cell. Mesh ranges and mask cells are
/// copied at construction. Storey sections use storey indices 0 to StoreyCount - 1; roof sections use StoreyCount.
/// </summary>
public sealed record BuildingSection
{
    public BuildingSection(
        string id,
        BuildingSectionKind kind,
        int cellX,
        int cellY,
        int storey,
        IReadOnlyList<BuildingMeshRange> meshRanges,
        IReadOnlyList<BuildingLatticeCell> maskCells)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(meshRanges);
        ArgumentNullException.ThrowIfNull(maskCells);
        Id = id;
        Kind = kind;
        CellX = cellX;
        CellY = cellY;
        Storey = storey;
        MeshRanges = meshRanges.ToArray();
        MaskCells = maskCells.ToArray();
    }

    /// <summary>Stable identity: "&lt;partStableId&gt;/&lt;cellX&gt;,&lt;cellY&gt;/&lt;storey&gt;".</summary>
    public string Id { get; }

    public BuildingSectionKind Kind { get; }

    public int CellX { get; }

    public int CellY { get; }

    public int Storey { get; }

    /// <summary>Triangle ranges of this section within its chunk's segments, in the same form as part ranges.</summary>
    public IReadOnlyList<BuildingMeshRange> MeshRanges { get; }

    /// <summary>Lattice cells inside this section's cell that the part footprint intersects.</summary>
    public IReadOnlyList<BuildingLatticeCell> MaskCells { get; }
}
