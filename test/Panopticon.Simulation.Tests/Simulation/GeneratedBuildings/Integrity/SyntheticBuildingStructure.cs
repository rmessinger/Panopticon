using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Simulation.GeneratedBuildings.Integrity;

namespace Panopticon.Tests.Simulation.GeneratedBuildings.Integrity;

// Synthetic structure for integrity tests. Cells run along X at one cellY. Each cell has one storey section per storey
// and a roof section. A storey section holds the walls listed for its cell plus one slab. Wall k of a storey rests on wall
// k of the storey below; storey 0 rests on the foundation; slabs rest on every wall below; the roof rests on the top walls.
internal static class SyntheticBuildingStructure
{
    public const double CellSizeGameUnits = 20d;
    public const double StoreyHeightGameUnits = 10d;
    public const int DefaultSlabStrength = 10;
    public const int DefaultRoofStrength = 50;

    public static readonly double MetersPerGameUnit = UnitConversionPolicy.GeneralsFeetToMeters;
    public static readonly double CellSizeMeters = CellSizeGameUnits * MetersPerGameUnit;
    public static readonly double StoreyHeightMeters = StoreyHeightGameUnits * MetersPerGameUnit;

    public static BuildingStructure Row(
        int storeyCount,
        IReadOnlyList<IReadOnlyList<int>> wallStrengthsPerCell,
        int firstCellX = 0,
        int cellY = 0,
        int slabStrength = DefaultSlabStrength,
        int roofStrength = DefaultRoofStrength)
    {
        var sections = new List<BuildingSection>();
        var elements = new List<BuildingStructureElement> { new(0, BuildingElementKind.Foundation, null, 0, Array.Empty<int>()) };
        var nextId = 1;

        for (var c = 0; c < wallStrengthsPerCell.Count; c++)
        {
            var cellX = firstCellX + c;
            var walls = wallStrengthsPerCell[c];
            var below = Array.Empty<int>();

            for (var storey = 0; storey < storeyCount; storey++)
            {
                var sectionId = SectionId(cellX, cellY, storey);
                sections.Add(new BuildingSection(sectionId, BuildingSectionKind.Storey, cellX, cellY, storey, Array.Empty<BuildingMeshRange>(), Array.Empty<BuildingLatticeCell>()));

                var supports = storey == 0 ? new[] { 0 } : below;
                var wallIds = new int[walls.Count];
                for (var k = 0; k < walls.Count; k++)
                {
                    wallIds[k] = nextId++;
                    var wallSupport = storey == 0 ? new[] { 0 } : new[] { below[k] };
                    elements.Add(new BuildingStructureElement(wallIds[k], BuildingElementKind.Wall, sectionId, walls[k], wallSupport));
                }

                elements.Add(new BuildingStructureElement(nextId++, BuildingElementKind.Slab, sectionId, slabStrength, supports));
                below = wallIds;
            }

            var roofId = SectionId(cellX, cellY, storeyCount);
            sections.Add(new BuildingSection(roofId, BuildingSectionKind.Roof, cellX, cellY, storeyCount, Array.Empty<BuildingMeshRange>(), Array.Empty<BuildingLatticeCell>()));
            elements.Add(new BuildingStructureElement(nextId++, BuildingElementKind.Roof, roofId, roofStrength, below));
        }

        return new BuildingStructure(
            storeyCount,
            StoreyHeightGameUnits,
            CellSizeGameUnits,
            BuildingMaterialClass.Masonry,
            "synthetic",
            sections,
            elements);
    }

    // Section order is per cell: storeys 0 to storeyCount - 1, then the roof.
    public static int SectionIndex(int cellOffset, int storey, int storeyCount) => (cellOffset * (storeyCount + 1)) + storey;

    public static int RoofIndex(int cellOffset, int storeyCount) => SectionIndex(cellOffset, storeyCount, storeyCount);

    // Point at the centre of a cell and storey, in runtime meters, for absolute cell coordinates.
    public static Vector3 CellCentre(int cellX, int storey, double baseZMeters = 0d, int cellY = 0) =>
        new((float)((cellX + 0.5) * CellSizeMeters), (float)((cellY + 0.5) * CellSizeMeters), (float)(baseZMeters + ((storey + 0.5) * StoreyHeightMeters)));

    public static RegisteredBuildingStructure Register(BuildingStructure structure, double baseZMeters = 0d) =>
        new(structure, baseZMeters, MetersPerGameUnit);

    public static BuildingIntegrityModel CreateModel(BuildingStructure structure, double baseZMeters = 0d) =>
        BuildingIntegrityModel.Create(new BuildingStructureIndex(Register(structure, baseZMeters)));

    // Steps until no work is pending; returns the sections collapsed, in order.
    public static List<int> RunToCompletion(BuildingIntegrityModel model)
    {
        var collapsed = new List<int>();
        for (var guard = 0; model.HasPendingWork; guard++)
        {
            if (guard > 1_000_000)
            {
                throw new InvalidOperationException("Integrity model did not settle.");
            }

            var section = model.Step();
            if (section != BuildingIntegrityModel.NoCollapse)
            {
                collapsed.Add(section);
            }
        }

        return collapsed;
    }

    private static string SectionId(int cellX, int cellY, int storey) => $"P/{cellX},{cellY}/{storey}";
}
