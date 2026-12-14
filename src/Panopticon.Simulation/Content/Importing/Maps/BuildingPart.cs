#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>One renderable part of a generated building: a stable part identity, the footprint geometry it was extruded from, its terrain chunk, and optionally the mesh ranges holding its triangles. Ranges are copied at construction.</summary>
public sealed record BuildingPart
{
    public BuildingPart(string partStableId, VectorGeometry footprint, int chunkX, int chunkY, IReadOnlyList<BuildingMeshRange>? meshRanges = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(partStableId);
        ArgumentNullException.ThrowIfNull(footprint);
        PartStableId = partStableId;
        Footprint = footprint;
        ChunkX = chunkX;
        ChunkY = chunkY;
        MeshRanges = meshRanges?.ToArray();
    }

    public string PartStableId { get; }

    public VectorGeometry Footprint { get; }

    public int ChunkX { get; }

    public int ChunkY { get; }

    /// <summary>Triangle ranges of this part within its chunk's segments; null when the layer carries no ranges (document version 1).</summary>
    public IReadOnlyList<BuildingMeshRange>? MeshRanges { get; }
}
