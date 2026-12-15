#nullable enable

using System;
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

    // Edge midpoints in the box's local frame, outside the footprint, in preference order: +X, -X, +Y, -Y. The first one on
    // the map and passable is the exit. When none is, the +X point is used. The footprint itself is impassable, so the
    // candidates lie outside it. The height is sampled from the terrain: the building base can sit below the ground.
    private Vector3 ExitPoint()
    {
        var shape = GameObject.Geometry.Shapes[0];
        var rotation = GameObject.Transform.Rotation;
        var reach = ExitClearanceMeters;
        Span<Vector3> locals =
        [
            new Vector3(shape.MajorRadius + reach, 0f, 0f),
            new Vector3(-shape.MajorRadius - reach, 0f, 0f),
            new Vector3(0f, shape.MinorRadius + reach, 0f),
            new Vector3(0f, -shape.MinorRadius - reach, 0f),
        ];

        foreach (var local in locals)
        {
            var point = OnTerrain(GameObject.Translation + Vector3.Transform(local, rotation));
            if (GameEngine.Navigation.IsPassable(point))
            {
                return point;
            }
        }

        return OnTerrain(GameObject.Translation + Vector3.Transform(locals[0], rotation));
    }

    private Vector3 OnTerrain(Vector3 point)
    {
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
