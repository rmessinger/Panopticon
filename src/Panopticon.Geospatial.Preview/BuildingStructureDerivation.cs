#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using static Panopticon.Geospatial.Preview.BuildingPartPartition;

namespace Panopticon.Geospatial.Preview;

// Derives the load-bearing elements of one building from its partitioned parts. Each storey section carries walls (one per
// ring edge the section's cell touches) or a column when it has none, plus a slab. Each roof section carries a roof.
// Support follows the storey below within the same cell, and the foundation supports storey 0.
internal static class BuildingStructureDerivation
{
    public const int FoundationId = 0;

    public static string SectionId(string partStableId, int cellX, int cellY, int storey) =>
        string.Create(CultureInfo.InvariantCulture, $"{partStableId}/{cellX},{cellY}/{storey}");

    public static IReadOnlyList<BuildingStructureElement> Derive(
        IReadOnlyList<(string StableId, BuildingPartPartition Partition)> parts,
        BuildingStoreyLayout layout,
        BuildingMaterialClass materialClass)
    {
        var elements = new List<ElementMeta>();
        var wallIds = new Dictionary<(int Part, WallEdge Edge, int CellX, int CellY, int Storey), int>();
        var nextId = FoundationId + 1;

        for (var part = 0; part < parts.Count; part++)
        {
            var partition = parts[part].Partition;

            for (var index = 0; index < partition.Sections.Count; index++)
            {
                var section = partition.Sections[index];

                if (section.Kind == BuildingSectionKind.Roof)
                {
                    elements.Add(new ElementMeta(nextId++, BuildingElementKind.Roof, part, index, null, section.CellX, section.CellY, section.Storey));
                    continue;
                }

                var walls = partition.WallEdgesOf(index);

                foreach (var edge in walls)
                {
                    wallIds.Add((part, edge, section.CellX, section.CellY, section.Storey), nextId);
                    elements.Add(new ElementMeta(nextId++, BuildingElementKind.Wall, part, index, edge, section.CellX, section.CellY, section.Storey));
                }

                if (walls.Count == 0)
                {
                    elements.Add(new ElementMeta(nextId++, BuildingElementKind.Column, part, index, null, section.CellX, section.CellY, section.Storey));
                }

                elements.Add(new ElementMeta(nextId++, BuildingElementKind.Slab, part, index, null, section.CellX, section.CellY, section.Storey));
            }
        }

        var supporters = new Dictionary<(int CellX, int CellY, int Storey), List<int>>();

        foreach (var element in elements.Where(element => element.Kind is BuildingElementKind.Wall or BuildingElementKind.Column))
        {
            var key = (element.CellX, element.CellY, element.Storey);

            if (!supporters.TryGetValue(key, out var list))
            {
                list = [];
                supporters.Add(key, list);
            }

            list.Add(element.Id);
        }

        var result = new List<BuildingStructureElement>(elements.Count + 1)
        {
            new(FoundationId, BuildingElementKind.Foundation, null, BuildingStrengthTable.Strength(materialClass, BuildingElementKind.Foundation), []),
        };

        foreach (var element in elements)
        {
            var partStableId = parts[element.Part].StableId;
            int[] supportedBy = element.Kind switch
            {
                BuildingElementKind.Wall when element.Storey == 0 => [FoundationId],
                BuildingElementKind.Wall => [WallBelow(wallIds, element, partStableId)],
                BuildingElementKind.Roof => SupportersAt(supporters, element.CellX, element.CellY, layout.StoreyCount - 1),
                _ when element.Storey == 0 => [FoundationId],
                _ => SupportersAt(supporters, element.CellX, element.CellY, element.Storey - 1),
            };
            result.Add(new BuildingStructureElement(
                element.Id,
                element.Kind,
                SectionId(partStableId, element.CellX, element.CellY, element.Storey),
                BuildingStrengthTable.Strength(materialClass, element.Kind),
                supportedBy.OrderBy(id => id).ToArray()));
        }

        return result;
    }

    private static int WallBelow(Dictionary<(int Part, WallEdge Edge, int CellX, int CellY, int Storey), int> wallIds, ElementMeta wall, string partStableId)
    {
        if (!wallIds.TryGetValue((wall.Part, wall.Edge!.Value, wall.CellX, wall.CellY, wall.Storey - 1), out var id))
        {
            throw new InvalidOperationException($"Wall edge {wall.Edge} of part '{partStableId}' has no wall in storey {wall.Storey - 1}; walls are vertical extrusions and must repeat per storey.");
        }

        return id;
    }

    private static int[] SupportersAt(Dictionary<(int CellX, int CellY, int Storey), List<int>> supporters, int cellX, int cellY, int storey)
    {
        if (!supporters.TryGetValue((cellX, cellY, storey), out var list))
        {
            throw new InvalidOperationException($"Cell ({cellX}, {cellY}) has no wall or column at storey {storey} to support the elements above it.");
        }

        return list.ToArray();
    }

    private sealed record ElementMeta(int Id, BuildingElementKind Kind, int Part, int Section, WallEdge? Edge, int CellX, int CellY, int Storey);
}
