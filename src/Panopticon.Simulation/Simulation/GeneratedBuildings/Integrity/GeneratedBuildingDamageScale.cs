#nullable enable

using Panopticon.Content.Importing.Maps;
using Panopticon.Logic.Object;

namespace Panopticon.Simulation.GeneratedBuildings.Integrity;

// Scale applied to damage before it is routed into a generated building's structure. Every value is provisional tuning,
// not calibrated against game balance. This file is the only place these values are defined.
internal static class GeneratedBuildingDamageScale
{
    public static float Scale(DamageType damageType, BuildingMaterialClass materialClass) => DamageTypeScale(damageType) * MaterialClassScale(materialClass);

    private static float DamageTypeScale(DamageType damageType) => damageType switch
    {
        DamageType.Explosion => 1.0f,
        DamageType.Crush => 1.5f,
        DamageType.ArmorPiercing => 0.6f,
        DamageType.SmallArms => 0.1f,
        DamageType.Gattling => 0.1f,
        DamageType.Flame => 0.2f,
        DamageType.Laser => 0.4f,
        DamageType.Sniper => 0.05f,
        DamageType.Unresistable => 1.0f,

        // Radiation, poison, water, deploy, surrender, hack, and healing do not load structures.
        _ => 0.0f,
    };

    private static float MaterialClassScale(BuildingMaterialClass materialClass) => materialClass switch
    {
        BuildingMaterialClass.HeavyMasonry => 0.8f,
        BuildingMaterialClass.ReinforcedConcrete => 0.7f,
        BuildingMaterialClass.Masonry => 1.0f,
        BuildingMaterialClass.SteelFrame => 0.9f,
        BuildingMaterialClass.Timber => 1.3f,
        _ => 1.0f,
    };
}
