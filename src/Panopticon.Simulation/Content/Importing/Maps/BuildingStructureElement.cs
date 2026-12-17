#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>
/// One load-bearing element of a building structure. Id is unique within the building; SectionId is null only for Foundation.
/// SupportedBy lists the ids of the elements this element rests on, in ascending order. Support is copied at construction.
/// </summary>
public sealed record BuildingStructureElement
{
    public BuildingStructureElement(int id, BuildingElementKind kind, string? sectionId, int strength, IReadOnlyList<int> supportedBy)
    {
        ArgumentNullException.ThrowIfNull(supportedBy);
        Id = id;
        Kind = kind;
        SectionId = sectionId;
        Strength = strength;
        SupportedBy = supportedBy.ToArray();
    }

    public int Id { get; }

    public BuildingElementKind Kind { get; }

    /// <summary>Id of the section this element belongs to; null for Foundation.</summary>
    public string? SectionId { get; }

    /// <summary>Relative integer strength from BuildingStrengthTable; 0 for Foundation.</summary>
    public int Strength { get; }

    public IReadOnlyList<int> SupportedBy { get; }
}
