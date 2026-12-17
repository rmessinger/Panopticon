using System.Linq;
using Panopticon.Logic.Object;
using Panopticon.Tools.ReplaySketch.Services;
using Xunit;

namespace Panopticon.Tests.Tools.ReplaySketch;

// WP1166 headless run-and-assert: a generated building collapses partially under the first load and is destroyed by the second.
public sealed class GeneratedBuildingCollapseScenarioTests
{
    [Fact]
    public void Scenario_ShowsPartialCollapse_ThenDestruction()
    {
        var report = GeneratedBuildingCollapseScenario.Run();

        Assert.True(report.PartialCollapseObserved);
        Assert.True(report.Destroyed);
        Assert.Equal(GeneratedBuildingState.Partial, report.Frames.First(frame => frame.CollapsedSections > 0).State);
        Assert.Equal(GeneratedBuildingState.Destroyed, report.Frames[^1].State);
        Assert.Equal(report.SectionCount, report.Frames[^1].CollapsedSections);
    }

    [Fact]
    public void Scenario_CollapseCountNeverDecreases_AndDestructionIsLastCollapse()
    {
        var frames = GeneratedBuildingCollapseScenario.Run().Frames;

        Assert.All(frames.Zip(frames.Skip(1)), pair => Assert.True(pair.Second.CollapsedSections >= pair.First.CollapsedSections));
        var destroyedIndex = frames.ToList().FindIndex(frame => frame.State == GeneratedBuildingState.Destroyed);
        Assert.Equal(frames.Count - 1, destroyedIndex);
        Assert.All(frames.Take(destroyedIndex), frame => Assert.NotEqual(GeneratedBuildingState.Destroyed, frame.State));
    }

    [Fact]
    public void Scenario_IsDeterministic()
    {
        var first = GeneratedBuildingCollapseScenario.Run();
        var second = GeneratedBuildingCollapseScenario.Run();

        Assert.Equal(first.Frames, second.Frames);
        Assert.Equal(first.Destroyed, second.Destroyed);
    }
}
