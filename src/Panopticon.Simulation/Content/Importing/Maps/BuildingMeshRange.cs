#nullable enable

namespace Panopticon.Content.Importing.Maps;

/// <summary>Contiguous triangle run of one building part inside a segment of its mesh chunk: indices [FirstIndex, FirstIndex + IndexCount) of segment SegmentIndex.</summary>
public sealed record BuildingMeshRange(int SegmentIndex, int FirstIndex, int IndexCount);
