using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Panopticon.Terrain.Roads;
using Xunit;

namespace Panopticon.Tests.Terrain.Roads;

/// <summary>
/// Regression tests for unbounded growth of the successor lists in
/// <see cref="RoadTemplateList.HandleRoadJoin"/>. Repeated joins between the same
/// templates used to double the successor lists, which eventually overflowed
/// (see the Sedan package load failure at RoadTemplateList.cs:42).
/// </summary>
public class RoadTemplateListGrowthTests
{
    // Growth is roughly x1.62 per join on the original code: 40 joins already produce ~2.7e8 entries
    // (about 2 GB per list), so keep the count small while still far above the 4-template limit.
    private const int MutualJoinCount = 24;
    private static readonly TimeSpan CompletionGuard = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task RepeatedMutualJoinsKeepSuccessorListsBounded()
    {
        var a = new RoadTemplate("GrowthA");
        var b = new RoadTemplate("GrowthB");
        var c = new RoadTemplate("GrowthC");
        var d = new RoadTemplate("GrowthD");
        var templates = new[] { a, b, c, d };

        var roadTemplateList = new RoadTemplateList(templates);

        var work = Task.Run(() =>
        {
            for (var i = 0; i < MutualJoinCount; i++)
            {
                if (i % 2 == 0)
                {
                    roadTemplateList.HandleRoadJoin(a, b);
                }
                else
                {
                    roadTemplateList.HandleRoadJoin(b, a);
                }
            }
        });

        var finished = await Task.WhenAny(work, Task.Delay(CompletionGuard));
        Assert.Same(work, finished);
        await work;

        foreach (var (owner, successors) in GetSuccessorLists(roadTemplateList))
        {
            Assert.True(
                successors.Count <= templates.Length,
                $"Successor list of {owner.Name} grew to {successors.Count} entries after {MutualJoinCount} mutual joins (limit {templates.Length}).");
        }

        var ordered = roadTemplateList.ToList();
        Assert.Equal(templates.Length, ordered.Count);
        Assert.Equal(templates.Length, ordered.Distinct().Count());
        Assert.All(templates, t => Assert.Contains(t, ordered));
    }

    private static IEnumerable<(RoadTemplate Owner, List<RoadTemplate> Successors)> GetSuccessorLists(RoadTemplateList roadTemplateList)
    {
        // The successor dictionary is private; read it so that growth can be asserted directly.
        var field = typeof(RoadTemplateList).GetField("_subsequentTemplates", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);

        var dictionary = Assert.IsAssignableFrom<IDictionary<RoadTemplate, List<RoadTemplate>>>(field!.GetValue(roadTemplateList));
        return dictionary.Select(pair => (pair.Key, pair.Value));
    }
}
