#nullable enable

using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

public sealed record MapPackageBuildingPart(
    string PartStableId,
    MapPackageVectorGeometry Footprint,
    int ChunkX,
    int ChunkY,
    IReadOnlyList<MapPackageBuildingMeshRange>? MeshRanges = null)
{
    public static MapPackageBuildingPart FromModel(BuildingPart part) =>
        new(
            part.PartStableId,
            MapPackageVectorGeometry.FromModel(part.Footprint),
            part.ChunkX,
            part.ChunkY,
            part.MeshRanges?.Select(MapPackageBuildingMeshRange.FromModel).ToArray());

    public BuildingPart ToModel() =>
        new(
            PartStableId,
            Footprint.ToModel(),
            ChunkX,
            ChunkY,
            MeshRanges?.Select(range => range.ToModel()).ToArray());
}
