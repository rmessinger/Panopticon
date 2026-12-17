using System.Collections.Generic;
using System.Linq;
using Panopticon.Logic.Object;
using Panopticon.Simulation.GeneratedBuildings.Integrity;
using Xunit;

namespace Panopticon.Tests.Simulation.GeneratedBuildings.Integrity;

// WP1161 model-level damage levels on synthetic structures. Loads use a 0.1 m reach so one section takes them. No steps run,
// so the strengths under test are the ones the loads left.
public sealed class BuildingIntegrityDamageLevelTests
{
    private const float TightReach = 0.1f;
    private const int Storeys = 2;

    [Fact]
    public void FreshModel_EverySectionIsIntact()
    {
        var model = SyntheticBuildingStructure.CreateModel(SyntheticBuildingStructure.Row(Storeys, [[100], [100]]));

        for (var s = 0; s < model.SectionCount; s++)
        {
            Assert.Equal(GeneratedSectionDamageLevel.Intact, model.SectionDamageLevel(s));
        }

        Assert.False(model.HasDamageLevelChanges);
    }

    [Fact]
    public void LoadsOnOneSection_StepThroughWeakenedToNearFailure_AndOnlyThatSectionChanges()
    {
        var structure = SyntheticBuildingStructure.Row(Storeys, [[100], [100]]);
        var model = SyntheticBuildingStructure.CreateModel(structure);
        var target = SyntheticBuildingStructure.SectionIndex(0, 0, Storeys);
        var impact = SyntheticBuildingStructure.CellCentre(0, 0);

        var levels = new List<GeneratedSectionDamageLevel>();
        for (var load = 0; load < 40 && model.SectionDamageLevel(target) != GeneratedSectionDamageLevel.NearFailure; load++)
        {
            model.ApplyLoad(10f, impact, null, TightReach);
            levels.Add(model.SectionDamageLevel(target));
        }

        Assert.Contains(GeneratedSectionDamageLevel.Weakened, levels);
        Assert.Equal(GeneratedSectionDamageLevel.NearFailure, levels[^1]);
        Assert.Equal(levels.OrderBy(level => level).ToList(), levels);
        Assert.Equal(GeneratedSectionState.Standing, model.SectionState(target));

        for (var s = 0; s < model.SectionCount; s++)
        {
            if (s != target)
            {
                Assert.Equal(GeneratedSectionDamageLevel.Intact, model.SectionDamageLevel(s));
            }
        }
    }

    [Fact]
    public void LostLoadBearingWall_ForcesWeakened_WhileStrengthRatioStaysAboveIntactRatio()
    {
        // One weak wall among strong walls: the load fails the weak wall and leaves the section's strength ratio near 1.
        var model = SyntheticBuildingStructure.CreateModel(SyntheticBuildingStructure.Row(1, [[1, 100, 100, 100, 100, 100, 100, 100, 100, 100]]));
        var target = SyntheticBuildingStructure.SectionIndex(0, 0, 1);

        model.ApplyLoad(11f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);

        Assert.Equal(GeneratedSectionDamageLevel.Weakened, model.SectionDamageLevel(target));
    }

    [Fact]
    public void SameLoadOnUniformWalls_StaysIntact()
    {
        // Control for the test above: the same load without a weak wall leaves every wall standing above the intact ratio.
        var model = SyntheticBuildingStructure.CreateModel(SyntheticBuildingStructure.Row(1, [[100, 100, 100, 100, 100, 100, 100, 100, 100, 100]]));
        var target = SyntheticBuildingStructure.SectionIndex(0, 0, 1);

        model.ApplyLoad(11f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);

        Assert.Equal(GeneratedSectionDamageLevel.Intact, model.SectionDamageLevel(target));
    }

    [Fact]
    public void TryTakeDamageLevelChange_ReportsEachChangeOnceThenNothing()
    {
        var model = SyntheticBuildingStructure.CreateModel(SyntheticBuildingStructure.Row(Storeys, [[100], [100]]));
        var target = SyntheticBuildingStructure.SectionIndex(0, 0, Storeys);
        model.ApplyLoad(60f, SyntheticBuildingStructure.CellCentre(0, 0), null, TightReach);

        Assert.True(model.HasDamageLevelChanges);
        var reported = new List<(int Section, GeneratedSectionDamageLevel Previous, GeneratedSectionDamageLevel Current)>();
        while (model.TryTakeDamageLevelChange(out var section, out var previous, out var current))
        {
            reported.Add((section, previous, current));
        }

        Assert.Single(reported);
        Assert.Equal(target, reported[0].Section);
        Assert.Equal(GeneratedSectionDamageLevel.Intact, reported[0].Previous);
        Assert.Equal(GeneratedSectionDamageLevel.Weakened, reported[0].Current);
        Assert.Equal(reported[0].Current, model.SectionDamageLevel(target));
        Assert.False(model.HasDamageLevelChanges);
        Assert.False(model.TryTakeDamageLevelChange(out _, out _, out _));
    }
}
