#nullable enable

using System;
using Panopticon.Content;
using Panopticon.Logic.Object;

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>Builds and registers the synthetic structure definition shared by all generated building objects.</summary>
internal static class GeneratedBuildingObjectDefinition
{
    public const string Name = "GeneratedBuildingStructure";

    public const string BodyTag = "ModuleTag_GeneratedBuildingBody";

    public const string GarrisonTag = "ModuleTag_GeneratedBuildingGarrison";

    /// <summary>Registers the definition in the current asset scope and returns the registered instance.</summary>
    public static ObjectDefinition Register(ScopedAssetCollection<ObjectDefinition> definitions)
    {
        definitions.Add(Create());
        return definitions.GetByName(Name) ?? throw new InvalidOperationException($"Object definition '{Name}' is not registered.");
    }

    private static ObjectDefinition Create()
    {
        var definition = new ObjectDefinition(Name)
        {
            ExcludedFromAreaPassability = true,
            // Generated structures have no INI-authored scale, so preserve unit scale.
            Scale = 1f,
            SkipIdleObjectLogicTicks = true,
        };

        // Selectable and force-attackable, not auto-acquired: the owner is civilian, which no
        // player lists as an enemy, so idle units skip these objects.
        definition.KindOf.Set(ObjectKinds.Structure, true);
        definition.KindOf.Set(ObjectKinds.Immobile, true);
        definition.KindOf.Set(ObjectKinds.Selectable, true);
        definition.KindOf.Set(ObjectKinds.ForceAttackable, true);

        definition.Behaviors[BodyTag] = new ModuleDataContainer(
            BodyTag,
            new GeneratedBuildingBodyModuleData(),
            ModuleInheritanceMode.Default,
            false);

        // Every building carries the garrison; buildings below the threshold get zero slots in Materialize.
        definition.Behaviors[GarrisonTag] = new ModuleDataContainer(
            GarrisonTag,
            new GeneratedBuildingGarrisonModuleData(),
            ModuleInheritanceMode.Default,
            false);

        return definition;
    }
}
