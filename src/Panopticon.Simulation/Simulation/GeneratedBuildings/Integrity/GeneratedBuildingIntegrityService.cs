#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Logic;
using Panopticon.Logic.Object;

namespace Panopticon.Simulation.GeneratedBuildings.Integrity;

/// <summary>
/// Per-game owner of generated building structure registration and of the integrity work queue. Buildings enter the queue
/// only when a load or a restore leaves work pending, so idle buildings cost nothing per frame. Each logic frame spends at
/// most <see cref="StepBudgetPerFrame"/> units across all buildings, in object order; the rest carries over.
/// </summary>
public sealed class GeneratedBuildingIntegrityService
{
    /// <summary>Support refreshes and section evaluations per logic frame, across all buildings.</summary>
    public const int StepBudgetPerFrame = 256;

    private static readonly Comparison<GeneratedBuildingBody> ByObjectId = (a, b) => a.BuildingObject.Id.Index.CompareTo(b.BuildingObject.Id.Index);

    private readonly Dictionary<string, RegisteredBuildingStructure> _structures = new(StringComparer.Ordinal);

    // Object ids are reused after a save restore (GameStateMap persists NextObjectId), so the queue is a list that is pruned
    // and sorted each tick rather than a set keyed by id.
    private readonly List<GeneratedBuildingBody> _active = new();

    /// <summary>Raised after each section collapse, before any destruction it causes.</summary>
    public event EventHandler<GeneratedBuildingSectionCollapsedEventArgs>? SectionCollapsed;

    /// <summary>Raised once when a building's last section collapses, before its object is destroyed.</summary>
    public event EventHandler<GeneratedBuildingDestroyedEventArgs>? BuildingDestroyed;

    /// <summary>Raised when a standing section's damage level changes, after the frame's steps. Only changes are reported.</summary>
    public event EventHandler<GeneratedBuildingSectionDamageChangedEventArgs>? SectionDamageLevelChanged;

    /// <summary>Live buildings with pending integrity work.</summary>
    public int ActiveBuildingCount => _active.Count(body => !body.BuildingObject.IsDestroyed && body.HasIntegrityWork);

    internal void Clear()
    {
        _structures.Clear();
        _active.Clear();
    }

    internal void Register(string sourceId, RegisteredBuildingStructure structure)
    {
        _structures[sourceId] = structure;
    }

    internal bool TryGetStructure(string sourceId, out RegisteredBuildingStructure? structure) =>
        _structures.TryGetValue(sourceId, out structure);

    /// <summary>Builds the integer index and a fresh model for a registered building; null when the building has no structure.</summary>
    internal BuildingIntegrityModel? CreateModel(string sourceId)
    {
        if (!_structures.TryGetValue(sourceId, out var registered))
        {
            return null;
        }

        return BuildingIntegrityModel.Create(new BuildingStructureIndex(registered));
    }

    internal void Activate(GeneratedBuildingBody body)
    {
        if (!_active.Contains(body))
        {
            _active.Add(body);
        }
    }

    internal void Tick(LogicFrame frame)
    {
        if (_active.Count == 0)
        {
            return;
        }

        _active.RemoveAll(body => body.BuildingObject.IsDestroyed || !body.HasIntegrityWork);
        _active.Sort(ByObjectId);

        var budget = StepBudgetPerFrame;
        foreach (var body in _active.ToArray())
        {
            if (budget <= 0)
            {
                break;
            }

            while (budget > 0 && body.HasStepWork && !body.BuildingObject.IsDestroyed)
            {
                budget--;
                var section = body.StepIntegrity();
                if (section < 0)
                {
                    continue;
                }

                var sourceId = body.SourceId;
                SectionCollapsed?.Invoke(this, new GeneratedBuildingSectionCollapsedEventArgs(body.BuildingObject, sourceId, section, body.SectionIdOf(section), frame));
                if (body.IsIntegrityDestroyed)
                {
                    BuildingDestroyed?.Invoke(this, new GeneratedBuildingDestroyedEventArgs(body.BuildingObject, sourceId, frame));
                    body.BuildingObject.FindBehavior<GeneratedBuildingGarrisonContain>()?.EjectForDestruction();
                    body.BuildingObject.Destroy();
                    break;
                }
            }
        }

        foreach (var body in _active.ToArray())
        {
            if (body.BuildingObject.IsDestroyed)
            {
                continue;
            }

            while (body.TryTakeDamageLevelChange(out var section, out var previous, out var current))
            {
                SectionDamageLevelChanged?.Invoke(this, new GeneratedBuildingSectionDamageChangedEventArgs(body.BuildingObject, body.SourceId, section, body.SectionIdOf(section), previous, current, frame));
            }
        }

        _active.RemoveAll(body => body.BuildingObject.IsDestroyed || !body.HasIntegrityWork);
    }
}
