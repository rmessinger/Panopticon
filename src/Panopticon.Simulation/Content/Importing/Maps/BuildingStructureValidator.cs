#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Content.Importing.Maps;

/// <summary>
/// Validates one building's structure: section and element identity, storey and cell bounds, the support graph, and the
/// section-to-part mesh partition. Runs only when the building carries a structure; mesh segments come from the layer.
/// </summary>
internal static class BuildingStructureValidator
{
    public static void Validate(GeneratedBuilding building, string subject, IReadOnlyList<BuildingMeshChunk> meshChunks, List<MapInterchangeDiagnostic> diagnostics)
    {
        var structure = building.Structure;

        if (structure is null)
        {
            return;
        }

        void Fail(string message) => diagnostics.Add(new MapInterchangeDiagnostic(MapInterchangeDiagnostic.BuildingLayer, $"{subject} structure {message}"));

        if (building.Parts.Any(part => part is null || part.MeshRanges is null))
        {
            Fail("requires mesh ranges on every part.");
            return;
        }

        ValidateStoreys(structure, building, Fail);

        var partIndexByStableId = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < building.Parts.Count; index++)
        {
            partIndexByStableId.TryAdd(building.Parts[index].PartStableId, index);
        }

        var sections = ValidateSections(structure, building, partIndexByStableId, meshChunks, Fail);
        var elementsBySection = ValidateElements(structure, sections, Fail);
        ValidateSupportGraph(structure, Fail);
        ValidateSectionPartition(building, structure, partIndexByStableId, Fail);

        foreach (var section in sections.Values)
        {
            if (!elementsBySection.ContainsKey(section.Id))
            {
                Fail($"section '{section.Id}' carries no element.");
            }
        }
    }

    private static void ValidateStoreys(BuildingStructure structure, GeneratedBuilding building, Action<string> fail)
    {
        if (structure.StoreyCount < 1)
        {
            fail($"storey count {structure.StoreyCount} is below 1.");
        }

        if (!double.IsFinite(structure.StoreyHeight) || structure.StoreyHeight <= 0d)
        {
            fail($"storey height {structure.StoreyHeight} is not a positive finite value.");
        }

        if (!double.IsFinite(structure.CellSize) || structure.CellSize <= 0d)
        {
            fail($"cell size {structure.CellSize} is not a positive finite value.");
        }

        var span = building.EaveZ - building.BaseZ;
        if (Math.Abs((structure.StoreyCount * structure.StoreyHeight) - span) > 1e-6 * Math.Max(1d, Math.Abs(span)))
        {
            fail($"storey count {structure.StoreyCount} at height {structure.StoreyHeight} does not span the eave height above base.");
        }

        if (!Enum.IsDefined(structure.MaterialClass))
        {
            fail($"material class {structure.MaterialClass} is undefined.");
        }
    }

    // Returns the sections keyed by id. Ids must be unique and sorted by (part, storey, cellY, cellX).
    private static Dictionary<string, BuildingSection> ValidateSections(
        BuildingStructure structure,
        GeneratedBuilding building,
        Dictionary<string, int> partIndexByStableId,
        IReadOnlyList<BuildingMeshChunk> meshChunks,
        Action<string> fail)
    {
        var byId = new Dictionary<string, BuildingSection>(StringComparer.Ordinal);
        var previousKey = (Part: -1, Storey: int.MinValue, CellY: int.MinValue, CellX: int.MinValue);
        var hasPrevious = false;

        foreach (var section in structure.Sections)
        {
            if (section is null)
            {
                fail("carries a null section entry.");
                continue;
            }

            if (!byId.TryAdd(section.Id, section))
            {
                fail($"repeats section id '{section.Id}'.");
                continue;
            }

            var suffix = $"/{section.CellX},{section.CellY}/{section.Storey}";
            if (!section.Id.EndsWith(suffix, StringComparison.Ordinal)
                || !partIndexByStableId.TryGetValue(section.Id[..^suffix.Length], out var partIndex))
            {
                fail($"section '{section.Id}' does not name a part and its cell and storey.");
                continue;
            }

            if (section.CellX < 0 || section.CellY < 0)
            {
                fail($"section '{section.Id}' has negative cell ({section.CellX}, {section.CellY}).");
            }

            var storeyInRange = section.Kind == BuildingSectionKind.Roof
                ? section.Storey == structure.StoreyCount
                : section.Storey >= 0 && section.Storey < structure.StoreyCount;

            if (!storeyInRange)
            {
                fail($"section '{section.Id}' storey {section.Storey} is outside its kind's range.");
            }

            var key = (partIndex, section.Storey, section.CellY, section.CellX);
            if (hasPrevious && CompareKeys(key, previousKey) <= 0)
            {
                fail($"section '{section.Id}' is out of order; sections are ordered by part, storey, cellY, cellX.");
            }

            previousKey = key;
            hasPrevious = true;

            foreach (var cell in section.MaskCells)
            {
                if (cell is null || cell.X < 0 || cell.Y < 0 || (cell.X / BuildingStructure.LatticeCellsPerCellAxis) != section.CellX || (cell.Y / BuildingStructure.LatticeCellsPerCellAxis) != section.CellY)
                {
                    fail($"section '{section.Id}' mask cell is outside the section cell ({section.CellX}, {section.CellY}).");
                }
            }

            if (section.MaskCells.Distinct().Count() != section.MaskCells.Count)
            {
                fail($"section '{section.Id}' repeats a mask cell.");
            }

            ValidateSectionRanges(section, building.Parts[partIndex], meshChunks, fail);
        }

        return byId;
    }

    private static int CompareKeys((int Part, int Storey, int CellY, int CellX) left, (int Part, int Storey, int CellY, int CellX) right)
    {
        if (left.Part != right.Part)
        {
            return left.Part.CompareTo(right.Part);
        }

        if (left.Storey != right.Storey)
        {
            return left.Storey.CompareTo(right.Storey);
        }

        if (left.CellY != right.CellY)
        {
            return left.CellY.CompareTo(right.CellY);
        }

        return left.CellX.CompareTo(right.CellX);
    }

    private static void ValidateSectionRanges(BuildingSection section, BuildingPart part, IReadOnlyList<BuildingMeshChunk> meshChunks, Action<string> fail)
    {
        var chunk = meshChunks.FirstOrDefault(candidate => candidate is not null && candidate.ChunkX == part.ChunkX && candidate.ChunkY == part.ChunkY);

        if (chunk is null)
        {
            return;
        }

        foreach (var range in section.MeshRanges)
        {
            if (range is null || range.SegmentIndex < 0 || range.SegmentIndex >= chunk.Segments.Count
                || range.FirstIndex < 0 || range.IndexCount < 3 || range.FirstIndex % 3 != 0 || range.IndexCount % 3 != 0
                || (long)range.FirstIndex + range.IndexCount > (chunk.Segments[range.SegmentIndex]?.Indices?.Count ?? 0))
            {
                fail($"section '{section.Id}' range (segment {range?.SegmentIndex}, first index {range?.FirstIndex}, count {range?.IndexCount}) is outside its chunk or is not triangle-aligned.");
            }
        }
    }

    // Returns the element ids of each section id, for the "every section carries an element" check.
    private static Dictionary<string, List<BuildingStructureElement>> ValidateElements(BuildingStructure structure, Dictionary<string, BuildingSection> sections, Action<string> fail)
    {
        var bySection = new Dictionary<string, List<BuildingStructureElement>>(StringComparer.Ordinal);
        var ids = new HashSet<int>();
        var foundationCount = 0;

        foreach (var element in structure.Elements)
        {
            if (element is null)
            {
                fail("carries a null element entry.");
                continue;
            }

            if (!ids.Add(element.Id))
            {
                fail($"repeats element id {element.Id}.");
            }

            if (element.Strength < 0)
            {
                fail($"element {element.Id} has negative strength {element.Strength}.");
            }

            if (element.Kind == BuildingElementKind.Foundation)
            {
                foundationCount++;

                if (element.SectionId is not null)
                {
                    fail($"Foundation element {element.Id} names section '{element.SectionId}'; Foundation has no section.");
                }

                continue;
            }

            if (element.SectionId is null || !sections.TryGetValue(element.SectionId, out var section))
            {
                fail($"element {element.Id} names a missing section '{element.SectionId}'.");
                continue;
            }

            var expectedKind = element.Kind == BuildingElementKind.Roof ? BuildingSectionKind.Roof : BuildingSectionKind.Storey;
            if (section.Kind != expectedKind)
            {
                fail($"element {element.Id} ({element.Kind}) belongs to a {section.Kind} section.");
            }

            if (!bySection.TryGetValue(element.SectionId, out var list))
            {
                list = [];
                bySection.Add(element.SectionId, list);
            }

            list.Add(element);
        }

        if (foundationCount != 1)
        {
            fail($"has {foundationCount} Foundation elements; exactly one is required.");
        }

        return bySection;
    }

    private static void ValidateSupportGraph(BuildingStructure structure, Action<string> fail)
    {
        // First occurrence wins; repeated ids are reported by ValidateElements.
        var elements = new Dictionary<int, BuildingStructureElement>();

        foreach (var element in structure.Elements.Where(element => element is not null))
        {
            elements.TryAdd(element.Id, element);
        }

        foreach (var element in elements.Values)
        {
            var previous = int.MinValue;

            foreach (var supporter in element.SupportedBy)
            {
                if (supporter == element.Id)
                {
                    fail($"element {element.Id} supports itself.");
                }
                else if (!elements.ContainsKey(supporter))
                {
                    fail($"element {element.Id} is supported by missing element {supporter}.");
                }

                if (supporter <= previous)
                {
                    fail($"element {element.Id} supportedBy is not strictly ascending.");
                }

                previous = supporter;
            }
        }

        var dependents = elements.Keys.ToDictionary(id => id, _ => new List<int>());
        var remaining = elements.Values.ToDictionary(element => element.Id, element => element.SupportedBy.Count(supporter => elements.ContainsKey(supporter) && supporter != element.Id));

        foreach (var element in elements.Values)
        {
            foreach (var supporter in element.SupportedBy.Where(supporter => elements.ContainsKey(supporter) && supporter != element.Id))
            {
                dependents[supporter].Add(element.Id);
            }
        }

        var ready = new Queue<int>(remaining.Where(pair => pair.Value == 0).Select(pair => pair.Key).OrderBy(id => id));
        var processed = 0;

        while (ready.Count > 0)
        {
            var id = ready.Dequeue();
            processed++;

            foreach (var dependent in dependents[id])
            {
                remaining[dependent]--;

                if (remaining[dependent] == 0)
                {
                    ready.Enqueue(dependent);
                }
            }
        }

        if (processed != elements.Count)
        {
            fail("support graph contains a cycle.");
        }

        var foundation = elements.Values.Where(element => element.Kind == BuildingElementKind.Foundation).Select(element => element.Id).ToArray();
        var reached = new HashSet<int>(foundation);
        var frontier = new Queue<int>(foundation);

        while (frontier.Count > 0)
        {
            var id = frontier.Dequeue();

            foreach (var dependent in dependents[id].Where(dependent => reached.Add(dependent)))
            {
                frontier.Enqueue(dependent);
            }
        }

        foreach (var id in elements.Keys.Where(id => !reached.Contains(id)).OrderBy(id => id))
        {
            fail($"element {id} is not reachable from the Foundation.");
        }
    }

    // Each part's triangles must be covered exactly once by its section ranges, and the sections must cover nothing else.
    private static void ValidateSectionPartition(
        GeneratedBuilding building,
        BuildingStructure structure,
        Dictionary<string, int> partIndexByStableId,
        Action<string> fail)
    {
        var sectionKeysByPart = new Dictionary<int, HashSet<long>>();
        var partKeysByPart = new Dictionary<int, HashSet<long>>();

        for (var index = 0; index < building.Parts.Count; index++)
        {
            partKeysByPart.Add(index, TriangleKeys(building.Parts[index].MeshRanges!));
            sectionKeysByPart.Add(index, []);
        }

        foreach (var section in structure.Sections)
        {
            if (section is null)
            {
                continue;
            }

            var suffix = $"/{section.CellX},{section.CellY}/{section.Storey}";

            if (!section.Id.EndsWith(suffix, StringComparison.Ordinal) || !partIndexByStableId.TryGetValue(section.Id[..^suffix.Length], out var partIndex))
            {
                continue;
            }

            var keys = TriangleKeys(section.MeshRanges);
            var partKeys = partKeysByPart[partIndex];

            foreach (var key in keys)
            {
                if (!sectionKeysByPart[partIndex].Add(key))
                {
                    fail($"section '{section.Id}' overlaps another section of part {building.Parts[partIndex].PartStableId}.");
                    break;
                }
            }

            if (keys.Any(key => !partKeys.Contains(key)))
            {
                fail($"section '{section.Id}' covers triangles outside part {building.Parts[partIndex].PartStableId}.");
            }
        }

        for (var index = 0; index < building.Parts.Count; index++)
        {
            if (!sectionKeysByPart[index].SetEquals(partKeysByPart[index]))
            {
                fail($"sections do not cover each triangle of part {building.Parts[index].PartStableId} exactly once.");
            }
        }
    }

    private static HashSet<long> TriangleKeys(IReadOnlyList<BuildingMeshRange> ranges)
    {
        var keys = new HashSet<long>();

        foreach (var range in ranges)
        {
            if (range is null || range.IndexCount < 0 || range.FirstIndex < 0)
            {
                continue;
            }

            var first = range.FirstIndex / 3;
            var count = range.IndexCount / 3;

            for (var triangle = first; triangle < first + count; triangle++)
            {
                keys.Add(((long)range.SegmentIndex << 32) | (uint)triangle);
            }
        }

        return keys;
    }
}
