#nullable enable

using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;

namespace Panopticon.DataStructures;

/// <summary>
/// Copy of the rough collider values that the quadtree predicate reads, plus the owner and type data the horde filters read.
/// </summary>
internal struct HordeNeighbourEntry
{
    internal BoundingSphere Sphere;
    internal RectangleF Bounds;
    internal AxisAlignedBoundingBox WorldBox;
    internal uint OwnerId;
    internal HordeNeighbourEntryFlags Flags;
    internal Player? Owner;
    internal ObjectDefinition Definition;
    internal HordeUpdate Horde;
    internal GameObject Object;
}
