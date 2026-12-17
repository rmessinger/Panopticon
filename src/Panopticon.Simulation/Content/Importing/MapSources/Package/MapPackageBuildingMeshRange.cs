#nullable enable

using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

public sealed record MapPackageBuildingMeshRange(int SegmentIndex, int FirstIndex, int IndexCount)
{
    public static MapPackageBuildingMeshRange FromModel(BuildingMeshRange range) =>
        new(range.SegmentIndex, range.FirstIndex, range.IndexCount);

    public BuildingMeshRange ToModel() => new(SegmentIndex, FirstIndex, IndexCount);
}
