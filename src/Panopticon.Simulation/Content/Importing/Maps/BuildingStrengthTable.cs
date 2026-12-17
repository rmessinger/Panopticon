#nullable enable

using System;

namespace Panopticon.Content.Importing.Maps;

/// <summary>
/// Relative integer strength per material class and element kind (Wall, Column, Slab, Roof). Units are relative only and
/// carry no physical meaning. Foundation strength is 0 and unused. This table is the single definition; change it here.
/// </summary>
public static class BuildingStrengthTable
{
    public static int Strength(BuildingMaterialClass materialClass, BuildingElementKind kind)
    {
        if (kind == BuildingElementKind.Foundation)
        {
            return 0;
        }

        return (materialClass, kind) switch
        {
            (BuildingMaterialClass.HeavyMasonry, BuildingElementKind.Wall) => 400,
            (BuildingMaterialClass.HeavyMasonry, BuildingElementKind.Column) => 300,
            (BuildingMaterialClass.HeavyMasonry, BuildingElementKind.Slab) => 250,
            (BuildingMaterialClass.HeavyMasonry, BuildingElementKind.Roof) => 150,
            (BuildingMaterialClass.ReinforcedConcrete, BuildingElementKind.Wall) => 350,
            (BuildingMaterialClass.ReinforcedConcrete, BuildingElementKind.Column) => 400,
            (BuildingMaterialClass.ReinforcedConcrete, BuildingElementKind.Slab) => 300,
            (BuildingMaterialClass.ReinforcedConcrete, BuildingElementKind.Roof) => 200,
            (BuildingMaterialClass.Masonry, BuildingElementKind.Wall) => 200,
            (BuildingMaterialClass.Masonry, BuildingElementKind.Column) => 150,
            (BuildingMaterialClass.Masonry, BuildingElementKind.Slab) => 150,
            (BuildingMaterialClass.Masonry, BuildingElementKind.Roof) => 100,
            (BuildingMaterialClass.SteelFrame, BuildingElementKind.Wall) => 150,
            (BuildingMaterialClass.SteelFrame, BuildingElementKind.Column) => 250,
            (BuildingMaterialClass.SteelFrame, BuildingElementKind.Slab) => 120,
            (BuildingMaterialClass.SteelFrame, BuildingElementKind.Roof) => 60,
            (BuildingMaterialClass.Timber, BuildingElementKind.Wall) => 80,
            (BuildingMaterialClass.Timber, BuildingElementKind.Column) => 60,
            (BuildingMaterialClass.Timber, BuildingElementKind.Slab) => 60,
            (BuildingMaterialClass.Timber, BuildingElementKind.Roof) => 40,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No strength is defined for this element kind."),
        };
    }
}
