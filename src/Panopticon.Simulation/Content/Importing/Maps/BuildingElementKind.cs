#nullable enable

namespace Panopticon.Content.Importing.Maps;

/// <summary>Load-bearing element kinds of a generated building structure. Foundation is the single support root.</summary>
public enum BuildingElementKind
{
    Foundation,
    Wall,
    Column,
    Slab,
    Roof,
}
