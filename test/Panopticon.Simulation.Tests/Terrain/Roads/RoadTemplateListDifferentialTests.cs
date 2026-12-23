using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Terrain.Roads;
using Xunit;

namespace Panopticon.Tests.Terrain.Roads;

/// <summary>
/// Differential check of <see cref="RoadTemplateList"/> against the original (unbounded) algorithm,
/// kept here verbatim as <see cref="ReferenceRoadTemplateList"/>. Random join sequences are short
/// enough for the reference to stay small, and the enumeration order must match after every join.
/// </summary>
public class RoadTemplateListDifferentialTests
{
    private const int Seed = 20261221;
    private const int SequenceCount = 2000;

    [Fact]
    public void MatchesOriginalAlgorithmForRandomJoinSequences()
    {
        var random = new Random(Seed);
        var totalJoins = 0;

        for (var sequence = 0; sequence < SequenceCount; sequence++)
        {
            var templateCount = random.Next(3, 8);
            var templates = Enumerable.Range(0, templateCount)
                .Select(i => new RoadTemplate($"Diff{sequence}_{i}"))
                .ToArray();

            var reference = new ReferenceRoadTemplateList(templates);
            var actual = new RoadTemplateList(templates);

            Assert.Equal(Describe(reference.Ordered), Describe(actual));

            var joinCount = random.Next(1, 13);
            for (var step = 0; step < joinCount; step++)
            {
                // above == below is allowed: an end cap can join a segment of its own template.
                var above = templates[random.Next(templateCount)];
                var below = templates[random.Next(templateCount)];

                reference.HandleRoadJoin(above, below);
                actual.HandleRoadJoin(above, below);
                totalJoins++;

                var expected = Describe(reference.Ordered);
                var order = Describe(actual);

                Assert.True(
                    expected == order,
                    $"sequence {sequence}, step {step} (above {above.Name}, below {below.Name}): expected [{expected}] but was [{order}]");

                Assert.Equal(templateCount, actual.Distinct().Count());
            }
        }

        Assert.True(totalJoins > SequenceCount, "The random sequences did not exercise any joins.");
    }

    private static string Describe(IEnumerable<RoadTemplate> templates) => string.Join(",", templates.Select(t => t.Name));

    /// <summary>
    /// Verbatim copy of the original <c>RoadTemplateList</c> algorithm (no deduplication of successor lists).
    /// </summary>
    private sealed class ReferenceRoadTemplateList
    {
        private readonly LinkedList<RoadTemplate> _orderedTemplates;
        private readonly Dictionary<RoadTemplate, List<RoadTemplate>> _subsequentTemplates;

        public ReferenceRoadTemplateList(IEnumerable<RoadTemplate> roadTemplates)
        {
            _orderedTemplates = new LinkedList<RoadTemplate>();
            _subsequentTemplates = new Dictionary<RoadTemplate, List<RoadTemplate>>();

            foreach (var template in roadTemplates)
            {
                _orderedTemplates.AddFirst(template);
                _subsequentTemplates[template] = new List<RoadTemplate>();
            }
        }

        public IEnumerable<RoadTemplate> Ordered => _orderedTemplates;

        public void HandleRoadJoin(RoadTemplate above, RoadTemplate below)
        {
            _subsequentTemplates[below].Add(above);
            _subsequentTemplates[below].AddRange(_subsequentTemplates[above]);

            _orderedTemplates.Remove(above);
            _orderedTemplates.AddLast(above);

            foreach (var subsequent in _subsequentTemplates[above])
            {
                _orderedTemplates.Remove(subsequent);
                _orderedTemplates.AddLast(subsequent);
            }
        }
    }
}
