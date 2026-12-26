namespace Panopticon.DataStructures;

/// <summary>
/// Geometry class of an indexed object. <see cref="None"/> and <see cref="Box"/> entries are tested from copied
/// values alone; <see cref="Slow"/> entries read the live colliders.
/// </summary>
internal enum HordeNeighbourEntryFlags : byte
{
    None,
    Box,
    Slow,
}
