#nullable enable

using Panopticon.Content.Importing.Maps;

namespace Panopticon.Geospatial.Preview;

// One emitted building triangle. Section is the index of the owning section within its part; it orders
// triangles within a part's run and is zero when structure partitioning is off.
internal sealed record MeshTriangle(BuildingVertex A, BuildingVertex B, BuildingVertex C, int Section = 0);
