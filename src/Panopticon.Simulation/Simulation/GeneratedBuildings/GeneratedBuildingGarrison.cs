#nullable enable

using System.Linq;
using System.Numerics;
using Panopticon.Logic;
using Panopticon.Logic.Object;

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>
/// Garrison of a generated building. Capacity is per building (from its footprint and height), so it is stored on the module
/// rather than in the shared definition. Occupants and ownership follow <see cref="GarrisonContain"/>: the building takes the
/// occupant's side while garrisoned and reverts to civilian when emptied.
/// </summary>
internal sealed class GeneratedBuildingGarrisonContain : GarrisonContain
{
    // Exit point sits this far outside the footprint's +X edge midpoint, at the base height.
    private const float ExitClearanceMeters = 1.5f;

    private int _capacity;

    internal GeneratedBuildingGarrisonContain(GameObject gameObject, IGameEngine gameEngine, OpenContainModuleData moduleData)
        : base(gameObject, gameEngine, moduleData)
    {
    }

    /// <summary>Slots for occupants. Zero for buildings below the garrison threshold.</summary>
    public override int TotalSlots => _capacity;

    internal void SetCapacity(int capacity)
    {
        _capacity = capacity;
    }

    /// <summary>Ejects every occupant at the exit point, as for a container whose parent dies. Damage to occupants follows DamagePercentToUnits, which is zero here.</summary>
    internal void EjectForDestruction()
    {
        var exit = ExitPoint();
        foreach (var unitId in ContainedObjectIds.ToArray())
        {
            RemoveUnit(unitId, exitDueToParentDeath: true);
            GameObjectForId(unitId).UpdateTransform(exit, GameObject.Transform.Rotation);
        }
    }

    protected override bool TryAssignExitPath(GameObject unit)
    {
        unit.UpdateTransform(ExitPoint(), GameObject.Transform.Rotation);
        return true;
    }

    protected override void OnContentsChanged() => SetWakeFrame(UpdateSleepTime.None);

    // Asleep while empty and owned by civilians. Ownership is restored on the update after the last occupant leaves, so the
    // module stays awake until that restore has run.
    protected override UpdateSleepTime SleepAfterUpdate()
    {
        var civilian = GameEngine.Game.PlayerManager.GetCivilianPlayer();
        return ContainedObjectIds.Count == 0 && GameObject.Owner == civilian ? UpdateSleepTime.Forever : UpdateSleepTime.None;
    }

    internal override void Load(StatePersister reader)
    {
        base.Load(reader);
        reader.PersistInt32(ref _capacity);
    }

    // Local +X is the box length axis; the exit is the midpoint of that end, just outside the footprint, on the terrain.
    // The building's base can sit below the ground outside its footprint, so the height is sampled at the exit.
    private Vector3 ExitPoint()
    {
        var shape = GameObject.Geometry.Shapes[0];
        var local = new Vector3(shape.MajorRadius + ExitClearanceMeters, 0f, 0f);
        var point = GameObject.Translation + Vector3.Transform(local, GameObject.Transform.Rotation);
        point.Z = GameEngine.Scene3D.Terrain.HeightMap.GetHeight(point.X, point.Y);
        return point;
    }
}

/// <summary>Garrison module data for generated buildings. Capacity is set per object after creation.</summary>
internal sealed class GeneratedBuildingGarrisonModuleData : GarrisonContainModuleData
{
    internal override BehaviorModule CreateModule(GameObject gameObject, IGameEngine gameEngine)
    {
        return new GeneratedBuildingGarrisonContain(gameObject, gameEngine, this);
    }
}
