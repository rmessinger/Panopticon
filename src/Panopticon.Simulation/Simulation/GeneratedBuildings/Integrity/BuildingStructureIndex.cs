#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Simulation.GeneratedBuildings.Integrity;

/// <summary>Package structure and building placement a runtime model needs.</summary>
internal sealed record RegisteredBuildingStructure(BuildingStructure Structure, double BaseZMeters, double MetersPerGameUnit);

/// <summary>
/// Integer index over one building's structure, built once when the building's integrity state is first needed. Elements
/// and sections are addressed by their position in the package lists. Ids and section names are resolved here so runtime
/// code touches only arrays. Geometry is converted to runtime meters: section cells are absolute map cells.
/// </summary>
internal sealed class BuildingStructureIndex
{
    public const int NoIndex = -1;

    public BuildingStructureIndex(RegisteredBuildingStructure registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        var structure = registered.Structure;
        Structure = structure;
        MaterialClass = structure.MaterialClass;
        StoreyCount = structure.StoreyCount;
        BaseZMeters = registered.BaseZMeters;
        StoreyHeightMeters = structure.StoreyHeight * registered.MetersPerGameUnit;
        CellSizeMeters = structure.CellSize * registered.MetersPerGameUnit;

        var sections = structure.Sections;
        var elements = structure.Elements;
        SectionCount = sections.Count;
        ElementCount = elements.Count;

        SectionCellX = new int[SectionCount];
        SectionCellY = new int[SectionCount];
        SectionStorey = new int[SectionCount];
        var sectionIndexById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var s = 0; s < SectionCount; s++)
        {
            SectionCellX[s] = sections[s].CellX;
            SectionCellY[s] = sections[s].CellY;
            SectionStorey[s] = sections[s].Storey;
            sectionIndexById.Add(sections[s].Id, s);
        }

        var maxId = 0;
        foreach (var element in elements)
        {
            if (element.Id < 0)
            {
                throw new InvalidDataException($"Building element id {element.Id} is negative.");
            }

            maxId = Math.Max(maxId, element.Id);
        }

        var indexById = new int[maxId + 1];
        Array.Fill(indexById, NoIndex);
        for (var e = 0; e < ElementCount; e++)
        {
            if (indexById[elements[e].Id] != NoIndex)
            {
                throw new InvalidDataException($"Building element id {elements[e].Id} is repeated.");
            }

            indexById[elements[e].Id] = e;
        }

        ElementKind = new BuildingElementKind[ElementCount];
        ElementSection = new int[ElementCount];
        InitialStrength = new float[ElementCount];
        FoundationElement = NoIndex;
        for (var e = 0; e < ElementCount; e++)
        {
            var element = elements[e];
            ElementKind[e] = element.Kind;

            if (element.Kind == BuildingElementKind.Foundation)
            {
                FoundationElement = e;
                ElementSection[e] = NoIndex;
                InitialStrength[e] = float.MaxValue;
                continue;
            }

            if (element.SectionId is null || !sectionIndexById.TryGetValue(element.SectionId, out var section))
            {
                throw new InvalidDataException($"Building element {element.Id} names no section.");
            }

            if (element.Strength <= 0)
            {
                throw new InvalidDataException($"Building element {element.Id} has non-positive strength {element.Strength}.");
            }

            ElementSection[e] = section;
            InitialStrength[e] = element.Strength;
        }

        BuildSupport(elements, indexById);
        BuildSectionElements();
    }

    public BuildingStructure Structure { get; }

    public BuildingMaterialClass MaterialClass { get; }

    public int SectionCount { get; }

    public int ElementCount { get; }

    public int StoreyCount { get; }

    public double BaseZMeters { get; }

    public double StoreyHeightMeters { get; }

    public double CellSizeMeters { get; }

    /// <summary>Element index of the foundation, the single support root; NoIndex when the structure has none.</summary>
    public int FoundationElement { get; private set; } = NoIndex;

    public int[] SectionCellX { get; }

    public int[] SectionCellY { get; }

    public int[] SectionStorey { get; }

    public BuildingElementKind[] ElementKind { get; }

    /// <summary>Section index of each element; NoIndex for the foundation.</summary>
    public int[] ElementSection { get; private set; } = [];

    public float[] InitialStrength { get; private set; } = [];

    /// <summary>Supporters of element e are Supporters[SupporterStart[e] .. SupporterStart[e + 1]).</summary>
    public int[] SupporterStart { get; private set; } = [];

    public int[] Supporters { get; private set; } = [];

    /// <summary>Dependents of element e are Dependents[DependentStart[e] .. DependentStart[e + 1]).</summary>
    public int[] DependentStart { get; private set; } = [];

    public int[] Dependents { get; private set; } = [];

    /// <summary>Elements of section s are SectionElements[SectionElementStart[s] .. SectionElementStart[s + 1]).</summary>
    public int[] SectionElementStart { get; private set; } = [];

    public int[] SectionElements { get; private set; } = [];

    /// <summary>Wall and column count per section, the denominator of the collapse ratio.</summary>
    public int[] SectionLoadBearingCount { get; private set; } = [];

    public static bool IsLoadBearing(BuildingElementKind kind) => kind is BuildingElementKind.Wall or BuildingElementKind.Column;

    /// <summary>Share of a section's load taken by an element of this kind, relative to a wall.</summary>
    public static float LoadShareWeight(BuildingElementKind kind) => kind switch
    {
        BuildingElementKind.Wall => 1f,
        BuildingElementKind.Roof => 1f,
        BuildingElementKind.Column => 0.5f,
        BuildingElementKind.Slab => 0.25f,
        _ => 0f,
    };

    private void BuildSupport(IReadOnlyList<BuildingStructureElement> elements, int[] indexById)
    {
        SupporterStart = new int[ElementCount + 1];
        var total = 0;
        for (var e = 0; e < ElementCount; e++)
        {
            total += elements[e].SupportedBy.Count;
        }

        Supporters = new int[total];
        var position = 0;
        for (var e = 0; e < ElementCount; e++)
        {
            SupporterStart[e] = position;
            foreach (var id in elements[e].SupportedBy)
            {
                if (id < 0 || id >= indexById.Length || indexById[id] == NoIndex)
                {
                    throw new InvalidDataException($"Building element {elements[e].Id} is supported by unknown element {id}.");
                }

                Supporters[position++] = indexById[id];
            }
        }

        SupporterStart[ElementCount] = position;

        // Dependents are the inverse of supporters: element j lists every element that rests on it.
        var dependentCount = new int[ElementCount + 1];
        foreach (var supporter in Supporters)
        {
            dependentCount[supporter + 1]++;
        }

        for (var e = 0; e < ElementCount; e++)
        {
            dependentCount[e + 1] += dependentCount[e];
        }

        DependentStart = dependentCount;
        Dependents = new int[total];
        var cursor = new int[ElementCount];
        Array.Copy(DependentStart, cursor, ElementCount);
        for (var e = 0; e < ElementCount; e++)
        {
            for (var k = SupporterStart[e]; k < SupporterStart[e + 1]; k++)
            {
                Dependents[cursor[Supporters[k]]++] = e;
            }
        }
    }

    private void BuildSectionElements()
    {
        SectionLoadBearingCount = new int[SectionCount];
        SectionElementStart = new int[SectionCount + 1];
        for (var e = 0; e < ElementCount; e++)
        {
            var section = ElementSection[e];
            if (section == NoIndex)
            {
                continue;
            }

            SectionElementStart[section + 1]++;
            if (IsLoadBearing(ElementKind[e]))
            {
                SectionLoadBearingCount[section]++;
            }
        }

        for (var s = 0; s < SectionCount; s++)
        {
            SectionElementStart[s + 1] += SectionElementStart[s];
        }

        var sectionTotal = SectionElementStart[SectionCount];
        SectionElements = new int[sectionTotal];
        var cursor = new int[SectionCount];
        Array.Copy(SectionElementStart, cursor, SectionCount);
        for (var e = 0; e < ElementCount; e++)
        {
            var section = ElementSection[e];
            if (section != NoIndex)
            {
                SectionElements[cursor[section]++] = e;
            }
        }
    }

    /// <summary>Box of section s in world meters, as min and max corners.</summary>
    public void SectionBounds(int section, out Vector3 min, out Vector3 max)
    {
        var x0 = SectionCellX[section] * CellSizeMeters;
        var y0 = SectionCellY[section] * CellSizeMeters;
        var z0 = BaseZMeters + (SectionStorey[section] * StoreyHeightMeters);
        min = new Vector3((float)x0, (float)y0, (float)z0);
        max = new Vector3((float)(x0 + CellSizeMeters), (float)(y0 + CellSizeMeters), (float)(z0 + StoreyHeightMeters));
    }
}
