#nullable enable

namespace Panopticon.DataStructures;

/// <summary>
/// Entries of one grid cell, or of the overflow list. <see cref="MaxRadius"/> bounds every entry's sphere radius.
/// </summary>
internal struct HordeNeighbourCell
{
    internal HordeNeighbourEntry[]? Entries;
    internal int Count;
    internal float MaxRadius;
}
