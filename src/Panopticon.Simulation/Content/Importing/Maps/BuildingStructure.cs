#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>
/// Pre-computed load-bearing structure of one generated building: storey and cell layout, the sections that partition its
/// mesh, the elements that carry load, and the material class they are strengthened from. Sections and elements are copied
/// at construction. Sections are ordered by part, then storey, then cellY, then cellX.
/// </summary>
public sealed record BuildingStructure
{
    /// <summary>Lattice cells per structure cell axis; a structure cell covers a 2 by 2 block of terrain lattice cells.</summary>
    public const int LatticeCellsPerCellAxis = 2;

    public BuildingStructure(
        int storeyCount,
        double storeyHeight,
        double cellSize,
        BuildingMaterialClass materialClass,
        string materialRule,
        IReadOnlyList<BuildingSection> sections,
        IReadOnlyList<BuildingStructureElement> elements)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(materialRule);
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(elements);
        StoreyCount = storeyCount;
        StoreyHeight = storeyHeight;
        CellSize = cellSize;
        MaterialClass = materialClass;
        MaterialRule = materialRule;
        Sections = sections.ToArray();
        Elements = elements.ToArray();
    }

    public int StoreyCount { get; }

    /// <summary>Storey height in game units: (EaveZ - BaseZ) / StoreyCount.</summary>
    public double StoreyHeight { get; }

    /// <summary>Structure cell edge in game units; twice the terrain lattice spacing.</summary>
    public double CellSize { get; }

    public BuildingMaterialClass MaterialClass { get; }

    /// <summary>Name of the source-attribute rule that selected MaterialClass.</summary>
    public string MaterialRule { get; }

    public IReadOnlyList<BuildingSection> Sections { get; }

    public IReadOnlyList<BuildingStructureElement> Elements { get; }
}
