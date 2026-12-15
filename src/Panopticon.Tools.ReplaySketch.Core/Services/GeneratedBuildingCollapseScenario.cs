#nullable enable

using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Logic.Object;
using Panopticon.Simulation.GeneratedBuildings.Integrity;

namespace Panopticon.Tools.ReplaySketch.Services;

/// <summary>One settled step of the scenario: the state of the structure and the section that collapsed in it, if any.</summary>
public sealed record GeneratedBuildingCollapseFrame(int Step, GeneratedBuildingState State, int CollapsedSections, int CollapsedSection);

/// <summary>Timeline of the scenario and whether the building was destroyed at its end.</summary>
public sealed record GeneratedBuildingCollapseReport(IReadOnlyList<GeneratedBuildingCollapseFrame> Frames, int SectionCount, bool Destroyed)
{
    /// <summary>True when some step left the building partial: a collapsed section and a standing one at once.</summary>
    public bool PartialCollapseObserved => Frames.Any(frame => frame.State == GeneratedBuildingState.Partial && frame.CollapsedSections > 0 && frame.CollapsedSections < SectionCount);
}

/// <summary>
/// Headless WP1166 scenario on a two-cell, two-storey building. The first load reaches the ground storey of the first cell
/// and collapses that side with what rests on it. The second load reaches the other cell, and the building is destroyed once
/// its last section collapses. Runs without a game, map, or window.
/// </summary>
public static class GeneratedBuildingCollapseScenario
{
    private const int Storeys = 2;
    private const int Cells = 2;
    private const float Load = 200f;
    private const float TightReach = 0.1f;
    private const double CellSizeGameUnits = 20d;
    private const double StoreyHeightGameUnits = 10d;
    private const int WallStrength = 100;
    private const int SlabStrength = 10;
    private const int RoofStrength = 50;

    public static GeneratedBuildingCollapseReport Run()
    {
        var metersPerGameUnit = UnitConversionPolicy.GeneralsFeetToMeters;
        var cellMeters = CellSizeGameUnits * metersPerGameUnit;
        var storeyMeters = StoreyHeightGameUnits * metersPerGameUnit;
        var model = BuildingIntegrityModel.Create(BuildRow(), baseZMeters: 0d, metersPerGameUnit);

        var frames = new List<GeneratedBuildingCollapseFrame>();
        var step = 0;
        for (var cell = 0; cell < Cells; cell++)
        {
            var impact = new Vector3((float)((cell + 0.5) * cellMeters), (float)(0.5 * cellMeters), (float)(0.5 * storeyMeters));
            model.ApplyLoad(Load, impact, null, TightReach);

            while (model.HasPendingWork)
            {
                var collapsed = model.Step();
                step++;
                frames.Add(new GeneratedBuildingCollapseFrame(step, model.State, model.CollapsedSectionCount, collapsed));
            }
        }

        return new GeneratedBuildingCollapseReport(frames, model.SectionCount, model.IsDestroyed);
    }

    // Cells run along X. Each cell has one wall, one slab, and a roof per storey column, matching the integrity tests' row.
    private static BuildingStructure BuildRow()
    {
        var sections = new List<BuildingSection>();
        var elements = new List<BuildingStructureElement> { new(0, BuildingElementKind.Foundation, null, 0, []) };
        var nextId = 1;

        for (var cell = 0; cell < Cells; cell++)
        {
            int[] below = [];
            for (var storey = 0; storey < Storeys; storey++)
            {
                var sectionId = $"Scenario/{cell},0/{storey}";
                sections.Add(new BuildingSection(sectionId, BuildingSectionKind.Storey, cell, 0, storey, [], []));

                var supports = storey == 0 ? new[] { 0 } : below;
                var wall = nextId++;
                elements.Add(new BuildingStructureElement(wall, BuildingElementKind.Wall, sectionId, WallStrength, supports));
                elements.Add(new BuildingStructureElement(nextId++, BuildingElementKind.Slab, sectionId, SlabStrength, supports));
                below = new[] { wall };
            }

            var roofId = $"Scenario/{cell},0/{Storeys}";
            sections.Add(new BuildingSection(roofId, BuildingSectionKind.Roof, cell, 0, Storeys, [], []));
            elements.Add(new BuildingStructureElement(nextId++, BuildingElementKind.Roof, roofId, RoofStrength, below));
        }

        return new BuildingStructure(Storeys, StoreyHeightGameUnits, CellSizeGameUnits, BuildingMaterialClass.Masonry, "scenario", sections, elements);
    }
}
