using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Logic.Object;
using Panopticon.Simulation.GeneratedBuildings.Integrity;
using Xunit;

namespace Panopticon.Tests.Simulation.GeneratedBuildings.Integrity;

// WP1166 model-level acceptance on synthetic structures. Loads use a 0.1 m reach unless a test says otherwise, so one
// section takes the load.
public sealed class BuildingIntegrityModelTests
{
    private const float TightReach = 0.1f;
    private const int Storeys = 2;

    [Fact]
    public void OneSideGroundSupportLoss_CollapsesThatSideAndWhatRestsOnIt_NotTheOtherSide()
    {
        var structure = SyntheticBuildingStructure.Row(Storeys, [[100], [100]]);
        var model = SyntheticBuildingStructure.CreateModel(structure);

        model.ApplyLoad(200f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);
        var collapsed = SyntheticBuildingStructure.RunToCompletion(model);

        var expected = new[]
        {
            SyntheticBuildingStructure.SectionIndex(0, 0, Storeys),
            SyntheticBuildingStructure.SectionIndex(0, 1, Storeys),
            SyntheticBuildingStructure.RoofIndex(0, Storeys),
        };
        Assert.Equal(expected.OrderBy(s => s), collapsed.OrderBy(s => s));
        for (var storey = 0; storey <= Storeys; storey++)
        {
            Assert.Equal(GeneratedSectionState.Standing, model.SectionState(SyntheticBuildingStructure.SectionIndex(1, storey, Storeys)));
        }

        Assert.Equal(GeneratedBuildingState.Partial, model.State);
        Assert.False(model.IsDestroyed);
    }

    [Fact]
    public void LoadOnUpperStorey_NeverCollapsesStoreysBelow()
    {
        var structure = SyntheticBuildingStructure.Row(Storeys, [[100]]);
        var model = SyntheticBuildingStructure.CreateModel(structure);

        model.ApplyLoad(1_000_000f, SyntheticBuildingStructure.CellCentre(0, 1), null, TightReach);
        SyntheticBuildingStructure.RunToCompletion(model);

        Assert.Equal(GeneratedSectionState.Standing, model.SectionState(SyntheticBuildingStructure.SectionIndex(0, 0, Storeys)));
        Assert.Equal(GeneratedSectionState.Collapsed, model.SectionState(SyntheticBuildingStructure.SectionIndex(0, 1, Storeys)));
        Assert.Equal(GeneratedSectionState.Collapsed, model.SectionState(SyntheticBuildingStructure.RoofIndex(0, Storeys)));
    }

    [Fact]
    public void NonLoadBearingFailure_CollapsesNothing()
    {
        // Wall 100 takes 80/1.25 = 64 and survives; the slab takes 16 and fails (strength 10).
        var structure = SyntheticBuildingStructure.Row(Storeys, [[100]]);
        var model = SyntheticBuildingStructure.CreateModel(structure);

        model.ApplyLoad(80f, SyntheticBuildingStructure.CellCentre(0, 1), null, TightReach);
        var collapsed = SyntheticBuildingStructure.RunToCompletion(model);

        Assert.Empty(collapsed);
        for (var storey = 0; storey <= Storeys; storey++)
        {
            Assert.Equal(GeneratedSectionState.Standing, model.SectionState(SyntheticBuildingStructure.SectionIndex(0, storey, Storeys)));
        }

        Assert.Equal(GeneratedBuildingState.Partial, model.State);
    }

    [Fact]
    public void SameTotalLoad_AtDifferentPlaces_GivesDifferentOutcomes()
    {
        // Cell 0 has a 100 wall and cell 1 a 400 wall. A 150 load gives the wall 120 when it is the only section in reach.
        var structure = SyntheticBuildingStructure.Row(1, [[100], [400]]);

        var weakSide = SyntheticBuildingStructure.CreateModel(structure);
        weakSide.ApplyLoad(150f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);
        var weakCollapsed = SyntheticBuildingStructure.RunToCompletion(weakSide);

        var strongSide = SyntheticBuildingStructure.CreateModel(structure);
        strongSide.ApplyLoad(150f, SyntheticBuildingStructure.CellCentre(1, 0), null, TightReach);
        var strongCollapsed = SyntheticBuildingStructure.RunToCompletion(strongSide);

        Assert.Equal(new[] { SyntheticBuildingStructure.SectionIndex(0, 0, 1), SyntheticBuildingStructure.RoofIndex(0, 1) }, weakCollapsed.OrderBy(s => s));
        Assert.Empty(strongCollapsed);
        Assert.Equal(GeneratedSectionState.Standing, strongSide.SectionState(SyntheticBuildingStructure.SectionIndex(1, 0, 1)));
    }

    [Fact]
    public void Section_StandsWithHalfItsWalls_AndCollapsesWhenNoneRemain()
    {
        // Two walls per section: a 100 wall and a 1000 wall. The first load fails only the weak wall, the second fails the strong one.
        var structure = SyntheticBuildingStructure.Row(1, [[100, 1000]]);
        var model = SyntheticBuildingStructure.CreateModel(structure);
        var storeySection = SyntheticBuildingStructure.SectionIndex(0, 0, 1);
        var roof = SyntheticBuildingStructure.RoofIndex(0, 1);

        model.ApplyLoad(240f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);
        Assert.Empty(SyntheticBuildingStructure.RunToCompletion(model));
        Assert.Equal(GeneratedSectionState.Standing, model.SectionState(storeySection));
        Assert.Equal(GeneratedSectionState.Standing, model.SectionState(roof));

        model.ApplyLoad(1300f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);
        var collapsed = SyntheticBuildingStructure.RunToCompletion(model);

        Assert.Equal(new[] { storeySection, roof }, collapsed.OrderBy(s => s));
        Assert.True(model.IsDestroyed);
    }

    [Fact]
    public void Load_FromSourceSide_TakesTheLargerShare()
    {
        // Equal cells meet at x = one cell width. A source toward cell 1 weights that cell 1.5 to 1, so the 250 load fails
        // its 120-point wall and leaves the 80-point wall on cell 0 standing. The mirrored source reverses the outcome.
        var structure = SyntheticBuildingStructure.Row(1, [[100], [100]]);
        var boundary = new Vector3((float)SyntheticBuildingStructure.CellSizeMeters, (float)(0.5 * SyntheticBuildingStructure.CellSizeMeters), (float)(0.5 * SyntheticBuildingStructure.StoreyHeightMeters));
        const float Reach = 1f;

        var towardEast = SyntheticBuildingStructure.CreateModel(structure);
        towardEast.ApplyLoad(250f, boundary, boundary + new Vector3(1000f, 0f, 0f), Reach);
        var eastCollapsed = SyntheticBuildingStructure.RunToCompletion(towardEast);

        var towardWest = SyntheticBuildingStructure.CreateModel(structure);
        towardWest.ApplyLoad(250f, boundary, boundary - new Vector3(1000f, 0f, 0f), Reach);
        var westCollapsed = SyntheticBuildingStructure.RunToCompletion(towardWest);

        Assert.Equal(GeneratedSectionState.Collapsed, towardEast.SectionState(SyntheticBuildingStructure.SectionIndex(1, 0, 1)));
        Assert.Equal(GeneratedSectionState.Standing, towardEast.SectionState(SyntheticBuildingStructure.SectionIndex(0, 0, 1)));
        Assert.Equal(GeneratedSectionState.Collapsed, towardWest.SectionState(SyntheticBuildingStructure.SectionIndex(0, 0, 1)));
        Assert.Equal(GeneratedSectionState.Standing, towardWest.SectionState(SyntheticBuildingStructure.SectionIndex(1, 0, 1)));
        Assert.NotEmpty(eastCollapsed);
        Assert.NotEmpty(westCollapsed);
    }

    [Fact]
    public void NoSectionInReach_NearestStandingSectionTakesTheLoad()
    {
        var structure = SyntheticBuildingStructure.Row(1, [[100]]);
        var model = SyntheticBuildingStructure.CreateModel(structure);

        model.ApplyLoad(1_000_000f, new Vector3(-100f, 0f, 1f), null, TightReach);
        var collapsed = SyntheticBuildingStructure.RunToCompletion(model);

        Assert.Equal(new[] { SyntheticBuildingStructure.SectionIndex(0, 0, 1), SyntheticBuildingStructure.RoofIndex(0, 1) }, collapsed.OrderBy(s => s));
    }

    [Fact]
    public void Destroyed_OnlyAfterTheLastSectionCollapses()
    {
        var structure = SyntheticBuildingStructure.Row(1, [[100]]);
        var model = SyntheticBuildingStructure.CreateModel(structure);
        model.ApplyLoad(1_000_000f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);

        var collapseStates = new List<(int Section, bool DestroyedAfter)>();
        while (model.HasPendingWork)
        {
            var section = model.Step();
            if (section != BuildingIntegrityModel.NoCollapse)
            {
                collapseStates.Add((section, model.IsDestroyed));
            }
        }

        Assert.Equal(model.SectionCount, collapseStates.Count);
        Assert.All(collapseStates.Take(collapseStates.Count - 1), entry => Assert.False(entry.DestroyedAfter));
        Assert.True(collapseStates[^1].DestroyedAfter);
        Assert.Equal(GeneratedBuildingState.Destroyed, model.State);
        Assert.False(model.HasPendingWork);
    }

    [Fact]
    public void SameInputs_ProduceTheSameStepSequence()
    {
        var structure = SyntheticBuildingStructure.Row(3, [[100, 100], [200], [100, 150]]);

        static List<string> Run(BuildingStructure structure)
        {
            var model = SyntheticBuildingStructure.CreateModel(structure);
            var log = new List<string>();
            model.ApplyLoad(900f, SyntheticBuildingStructure.CellCentre(0, 0), null, 0.1f);
            model.ApplyLoad(500f, SyntheticBuildingStructure.CellCentre(2, 2), null, 0.1f);
            while (model.HasPendingWork)
            {
                log.Add($"{model.Step()}|{model.State}");
            }

            for (var s = 0; s < model.SectionCount; s++)
            {
                log.Add($"{s}:{model.SectionState(s)}");
            }

            return log;
        }

        Assert.Equal(Run(structure), Run(structure));
    }
}
