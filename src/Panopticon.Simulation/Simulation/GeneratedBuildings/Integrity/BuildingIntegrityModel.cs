#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Panopticon.Content.Importing.Maps;
using Panopticon.Logic.Object;

namespace Panopticon.Simulation.GeneratedBuildings.Integrity;

/// <summary>
/// Runtime integrity state of one generated building: remaining strength per element, support per element, and collapse
/// per section, with the work still pending. Load is applied synchronously; support and collapse are resolved one step at a
/// time by <see cref="Step"/>, so the caller bounds the work per frame. Element and section order is the package order, so
/// every run over the same inputs takes the same steps. Has no engine dependency, so headless callers can drive it directly.
/// </summary>
public sealed class BuildingIntegrityModel
{
    /// <summary>A section stands while at least this fraction of its wall and column elements is standing and supported.</summary>
    public const float MinimumSupportedLoadBearingRatio = 0.5f;

    /// <summary>Returned by <see cref="Step"/> when the step collapsed no section.</summary>
    public const int NoCollapse = BuildingStructureIndex.NoIndex;

    private readonly BuildingStructureIndex _index;
    private readonly float[] _remaining;
    private readonly byte[] _supported;
    private readonly byte[] _sectionCollapsed;
    private readonly float[] _sectionWeight;
    private readonly byte[] _scratch;
    private readonly int[] _queue;
    private readonly SortedSet<int> _pending = new();
    private bool _supportStale;
    private int _failedElements;
    private int _collapsedSections;

    private BuildingIntegrityModel(BuildingStructureIndex index)
    {
        _index = index;
        _remaining = new float[index.ElementCount];
        _supported = new byte[index.ElementCount];
        _sectionCollapsed = new byte[index.SectionCount];
        _sectionWeight = new float[index.SectionCount];
        _scratch = new byte[index.ElementCount];
        _queue = new int[index.ElementCount];
    }

    /// <summary>
    /// Model with every element at full strength and every section standing. Base height and storey height are converted
    /// to runtime meters with <paramref name="metersPerGameUnit"/>; structure cells are absolute map cells.
    /// </summary>
    public static BuildingIntegrityModel Create(BuildingStructure structure, double baseZMeters, double metersPerGameUnit) =>
        Create(new BuildingStructureIndex(new RegisteredBuildingStructure(structure, baseZMeters, metersPerGameUnit)));

    internal static BuildingIntegrityModel Create(BuildingStructureIndex index)
    {
        var model = new BuildingIntegrityModel(index);
        Array.Copy(index.InitialStrength, model._remaining, index.ElementCount);
        model.ComputeSupport();
        Array.Copy(model._scratch, model._supported, index.ElementCount);
        return model;
    }

    public int SectionCount => _index.SectionCount;

    public int CollapsedSectionCount => _collapsedSections;

    /// <summary>Default reach of a load with no shock wave radius: half a structure cell.</summary>
    public float DefaultReachMeters => (float)(_index.CellSizeMeters * 0.5);

    public bool HasPendingWork => !IsDestroyed && (_supportStale || _pending.Count > 0);

    public bool IsDestroyed => _index.SectionCount > 0 && _collapsedSections == _index.SectionCount;

    public GeneratedBuildingState State
    {
        get
        {
            if (IsDestroyed)
            {
                return GeneratedBuildingState.Destroyed;
            }

            return _failedElements > 0 || _collapsedSections > 0 ? GeneratedBuildingState.Partial : GeneratedBuildingState.Standing;
        }
    }

    public GeneratedSectionState SectionState(int section) =>
        _sectionCollapsed[section] != 0 ? GeneratedSectionState.Collapsed : GeneratedSectionState.Standing;

    public string SectionId(int section) => _index.Structure.Sections[section].Id;

    /// <summary>
    /// Routes an amount of already-scaled damage to the structure. Sections within reach of the impact share it by proximity,
    /// with a larger share for sections on the source side. With no section in reach, the nearest standing section takes it all.
    /// </summary>
    public void ApplyLoad(float amount, Vector3 impact, Vector3? source, float reachMeters)
    {
        if (!(amount > 0f) || IsDestroyed)
        {
            return;
        }

        var reach = reachMeters > 0f ? reachMeters : DefaultReachMeters;
        var total = 0d;
        var nearest = NoCollapse;
        var nearestDistance = float.MaxValue;
        for (var s = 0; s < _index.SectionCount; s++)
        {
            _sectionWeight[s] = 0f;
            if (_sectionCollapsed[s] != 0 || !HasStandingElement(s))
            {
                continue;
            }

            var distance = DistanceToSection(s, impact);
            if (distance < nearestDistance)
            {
                nearest = s;
                nearestDistance = distance;
            }

            if (distance <= reach)
            {
                var weight = (1f - (0.5f * distance / reach)) * FacingFactor(s, impact, source);
                _sectionWeight[s] = weight;
                total += weight;
            }
        }

        if (total <= 0d)
        {
            if (nearest == NoCollapse)
            {
                return;
            }

            _sectionWeight[nearest] = FacingFactor(nearest, impact, source);
            total = _sectionWeight[nearest];
        }

        for (var s = 0; s < _index.SectionCount; s++)
        {
            if (_sectionWeight[s] > 0f)
            {
                DistributeToSection(s, (float)(amount * (_sectionWeight[s] / total)));
            }
        }
    }

    /// <summary>
    /// Resolves one unit of pending work: refreshes support when it is stale, otherwise evaluates the lowest pending
    /// section. Returns the index of the section collapsed by this unit, or <see cref="NoCollapse"/>.
    /// </summary>
    public int Step()
    {
        if (!HasPendingWork)
        {
            return NoCollapse;
        }

        if (_supportStale)
        {
            RefreshSupport();
            return NoCollapse;
        }

        var section = _pending.Min;
        _pending.Remove(section);
        if (_sectionCollapsed[section] != 0 || !ShouldCollapse(section))
        {
            return NoCollapse;
        }

        CollapseSection(section);
        return section;
    }

    /// <summary>Persists strengths, support, section states, and pending work. Read mode requires a model built from the same structure.</summary>
    internal void Persist(StatePersister persister)
    {
        var elementCount = (uint)_index.ElementCount;
        persister.PersistUInt32(ref elementCount, "ElementCount");
        var sectionCount = (uint)_index.SectionCount;
        persister.PersistUInt32(ref sectionCount, "SectionCount");
        if (persister.Mode == StatePersistMode.Read && (elementCount != _index.ElementCount || sectionCount != _index.SectionCount))
        {
            throw new InvalidStateException();
        }

        persister.PersistSpan(MemoryMarshal.AsBytes(_remaining.AsSpan()));
        persister.PersistSpan(_supported.AsSpan());
        persister.PersistSpan(_sectionCollapsed.AsSpan());

        var stale = _supportStale;
        persister.PersistBoolean(ref stale, "SupportStale");
        _supportStale = stale;

        var pendingCount = (uint)_pending.Count;
        persister.PersistUInt32(ref pendingCount, "PendingCount");
        if (persister.Mode == StatePersistMode.Read)
        {
            _pending.Clear();
            for (var i = 0; i < pendingCount; i++)
            {
                var section = 0u;
                persister.PersistUInt32(ref section, "PendingSection");
                if (section >= _index.SectionCount)
                {
                    throw new InvalidStateException();
                }

                _pending.Add((int)section);
            }

            RecountDerived();
        }
        else
        {
            foreach (var section in _pending)
            {
                var value = (uint)section;
                persister.PersistUInt32(ref value, "PendingSection");
            }
        }
    }

    private void RecountDerived()
    {
        _failedElements = 0;
        for (var e = 0; e < _index.ElementCount; e++)
        {
            if (e != _index.FoundationElement && _remaining[e] <= 0f)
            {
                _failedElements++;
            }
        }

        _collapsedSections = 0;
        foreach (var flag in _sectionCollapsed)
        {
            if (flag != 0)
            {
                _collapsedSections++;
            }
        }
    }

    private bool HasStandingElement(int section)
    {
        for (var k = _index.SectionElementStart[section]; k < _index.SectionElementStart[section + 1]; k++)
        {
            if (_remaining[_index.SectionElements[k]] > 0f)
            {
                return true;
            }
        }

        return false;
    }

    private void DistributeToSection(int section, float amount)
    {
        var start = _index.SectionElementStart[section];
        var end = _index.SectionElementStart[section + 1];
        var weightSum = 0f;
        for (var k = start; k < end; k++)
        {
            var e = _index.SectionElements[k];
            if (_remaining[e] > 0f)
            {
                weightSum += BuildingStructureIndex.LoadShareWeight(_index.ElementKind[e]);
            }
        }

        if (weightSum <= 0f)
        {
            return;
        }

        for (var k = start; k < end; k++)
        {
            var e = _index.SectionElements[k];
            if (_remaining[e] <= 0f)
            {
                continue;
            }

            var share = amount * BuildingStructureIndex.LoadShareWeight(_index.ElementKind[e]) / weightSum;
            if (share < _remaining[e])
            {
                _remaining[e] -= share;
                continue;
            }

            _remaining[e] = 0f;
            _failedElements++;
            _supportStale = true;
            _pending.Add(section);
        }
    }

    // Distance from a point to a section's box; zero when the point lies inside it.
    private float DistanceToSection(int section, Vector3 point)
    {
        _index.SectionBounds(section, out var min, out var max);
        var dx = Math.Max(Math.Max(min.X - point.X, 0f), point.X - max.X);
        var dy = Math.Max(Math.Max(min.Y - point.Y, 0f), point.Y - max.Y);
        var dz = Math.Max(Math.Max(min.Z - point.Z, 0f), point.Z - max.Z);
        return MathF.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    // Sections whose centre lies toward the source, as seen from the impact, take up to 50% more of the load.
    private float FacingFactor(int section, Vector3 impact, Vector3? source)
    {
        if (source is null)
        {
            return 1f;
        }

        _index.SectionBounds(section, out var min, out var max);
        var centreX = (min.X + max.X) * 0.5f;
        var centreY = (min.Y + max.Y) * 0.5f;
        var toSectionX = centreX - impact.X;
        var toSectionY = centreY - impact.Y;
        var toSourceX = source.Value.X - impact.X;
        var toSourceY = source.Value.Y - impact.Y;
        var lengths = MathF.Sqrt((toSectionX * toSectionX) + (toSectionY * toSectionY)) * MathF.Sqrt((toSourceX * toSourceX) + (toSourceY * toSourceY));
        if (lengths <= 0f)
        {
            return 1f;
        }

        var cos = ((toSectionX * toSourceX) + (toSectionY * toSourceY)) / lengths;
        return 1f + (0.5f * Math.Max(0f, cos));
    }

    private void ComputeSupport()
    {
        Array.Clear(_scratch);
        var head = 0;
        var tail = 0;
        var root = _index.FoundationElement;
        if (root != BuildingStructureIndex.NoIndex)
        {
            _scratch[root] = 1;
            _queue[tail++] = root;
        }

        while (head < tail)
        {
            var supporter = _queue[head++];
            for (var k = _index.DependentStart[supporter]; k < _index.DependentStart[supporter + 1]; k++)
            {
                var dependent = _index.Dependents[k];
                if (_scratch[dependent] == 0 && _remaining[dependent] > 0f)
                {
                    _scratch[dependent] = 1;
                    _queue[tail++] = dependent;
                }
            }
        }
    }

    // Recomputes support from the failed elements and queues every section where an element lost or gained support.
    private void RefreshSupport()
    {
        ComputeSupport();
        for (var e = 0; e < _index.ElementCount; e++)
        {
            if (_scratch[e] == _supported[e])
            {
                continue;
            }

            var section = _index.ElementSection[e];
            if (section != BuildingStructureIndex.NoIndex && _sectionCollapsed[section] == 0)
            {
                _pending.Add(section);
            }
        }

        Array.Copy(_scratch, _supported, _index.ElementCount);
        _supportStale = false;
    }

    private bool ShouldCollapse(int section)
    {
        var supportedAll = 0;
        var supportedLoadBearing = 0;
        for (var k = _index.SectionElementStart[section]; k < _index.SectionElementStart[section + 1]; k++)
        {
            var e = _index.SectionElements[k];
            if (_supported[e] == 0)
            {
                continue;
            }

            supportedAll++;
            if (BuildingStructureIndex.IsLoadBearing(_index.ElementKind[e]))
            {
                supportedLoadBearing++;
            }
        }

        var loadBearing = _index.SectionLoadBearingCount[section];
        if (loadBearing == 0)
        {
            return supportedAll == 0;
        }

        return supportedLoadBearing < loadBearing * MinimumSupportedLoadBearingRatio;
    }

    private void CollapseSection(int section)
    {
        _sectionCollapsed[section] = 1;
        _collapsedSections++;
        for (var k = _index.SectionElementStart[section]; k < _index.SectionElementStart[section + 1]; k++)
        {
            var e = _index.SectionElements[k];
            if (_remaining[e] > 0f)
            {
                _remaining[e] = 0f;
                _failedElements++;
            }
        }

        _supportStale = true;
    }
}
