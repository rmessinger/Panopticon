#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.RiseOfLegends;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free stance selection tests over synthetic bindings: same-seed
/// stability, the 8:1:1 cumulative-weight distribution over a seed sweep,
/// zero-weight exclusion, explicit failures for unknown, empty, and all-zero
/// stances, seed, unit, and stance inputs mixing into the draw, and a missing
/// clip path staying the selected record without probing or substitution.
/// No Random internals are asserted; expectations derive from the weights.
/// </summary>
public sealed class RiseOfLegendsStanceSelectorTests
{
    private const string ClipOne = "art/units/vinci/idle_1.bha";
    private const string ClipTwo = "art/units/vinci/idle_2.bha";
    private const string ClipThree = "art/units/vinci/idle_3.bha";

    [Fact]
    public void SelectClip_SameSeedUnitAndStanceRepeatsTheSameClip()
    {
        var binding = TwoChoiceBinding("ASSASSIN");
        foreach (var seed in new[] { 0, 1, -1, 12345, int.MaxValue, int.MinValue })
        {
            var expected = RiseOfLegendsStanceSelector.SelectClip(binding, "Idle", seed);
            for (var repeat = 0; repeat < 25; repeat++)
            {
                Assert.Equal(expected, RiseOfLegendsStanceSelector.SelectClip(binding, "Idle", seed));
            }
        }
    }

    [Fact]
    public void SelectClip_WeightsEightOneOneDistributeAcrossSeedSweep()
    {
        var binding = new RiseOfLegendsUnitBinding("ASSASSIN", "art/units/vinci/assassin_lod_0.bh3", "assassin.fx", 1.8f, [])
        {
            Stances =
            [
                new RiseOfLegendsStance("Idle",
                [
                    Choice(ClipOne, weight: 8),
                    Choice(ClipTwo),
                    Choice(ClipThree),
                ]),
            ],
        };

        var counts = new Dictionary<string, int>();
        for (var seed = 0; seed < 2000; seed++)
        {
            var path = RiseOfLegendsStanceSelector.SelectClip(binding, "Idle", seed).AnimationPath;
            counts[path] = counts.GetValueOrDefault(path) + 1;
        }

        Assert.Equal(2000, counts.Values.Sum());
        // The cumulative 8:1:1 boundaries land each seed near 80/10/10; the
        // asserted ranges are wide multinomial bounds, not Random internals.
        Assert.InRange(counts.GetValueOrDefault(ClipOne), 1520, 1680);
        Assert.InRange(counts.GetValueOrDefault(ClipTwo), 140, 260);
        Assert.InRange(counts.GetValueOrDefault(ClipThree), 140, 260);
    }

    [Fact]
    public void SelectClip_NeverPicksAZeroWeightChoice()
    {
        var binding = new RiseOfLegendsUnitBinding("ASSASSIN", "art/units/vinci/assassin_lod_0.bh3", "assassin.fx", 1.8f, [])
        {
            Stances =
            [
                new RiseOfLegendsStance("Idle",
                [
                    Choice("art/units/vinci/zero_a.bha", weight: 0),
                    Choice("art/units/vinci/positive.bha", weight: 5),
                    Choice("art/units/vinci/zero_b.bha", weight: 0),
                ]),
            ],
        };

        for (var seed = 0; seed < 500; seed++)
        {
            var choice = RiseOfLegendsStanceSelector.SelectClip(binding, "Idle", seed);
            Assert.Equal("art/units/vinci/positive.bha", choice.AnimationPath);
        }
    }

    [Fact]
    public void SelectClip_SeedUnitAndStanceEachMixIntoTheDraw()
    {
        var unitA = TwoChoiceBinding("ASSASSIN");
        var unitB = TwoChoiceBinding("COLOSSUS");
        var bySeed = new List<string>();
        var byUnit = new List<string>();
        var byStance = new List<string>();
        for (var seed = 0; seed < 200; seed++)
        {
            bySeed.Add(RiseOfLegendsStanceSelector.SelectClip(unitA, "Idle", seed).AnimationPath);
            byUnit.Add(RiseOfLegendsStanceSelector.SelectClip(unitB, "Idle", seed).AnimationPath);
            byStance.Add(RiseOfLegendsStanceSelector.SelectClip(unitA, "Walk", seed).AnimationPath);
        }

        // Different seed: both clips appear for one unit and stance.
        Assert.Equal(2, bySeed.Distinct().Count());
        // Different unit, and different stance: the draw is not pinned to the
        // base input, and the sweeps are not identical.
        Assert.NotEqual(bySeed, byUnit);
        Assert.NotEqual(bySeed, byStance);
        Assert.Contains(bySeed.Zip(byUnit), pair => pair.First != pair.Second);
        Assert.Contains(bySeed.Zip(byStance), pair => pair.First != pair.Second);
    }

    [Fact]
    public void SelectClip_AllZeroWeightTotalFailsExplicitly()
    {
        var binding = new RiseOfLegendsUnitBinding("ASSASSIN", "art/units/vinci/assassin_lod_0.bh3", "assassin.fx", 1.8f, [])
        {
            Stances = [new RiseOfLegendsStance("Idle", [Choice(ClipOne, weight: 0), Choice(ClipTwo, weight: 0)])],
        };

        var exception = Assert.Throws<InvalidOperationException>(() => RiseOfLegendsStanceSelector.SelectClip(binding, "Idle", 7));
        Assert.Contains("Idle", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectClip_EmptyStanceFailsExplicitly()
    {
        var binding = new RiseOfLegendsUnitBinding("ASSASSIN", "art/units/vinci/assassin_lod_0.bh3", "assassin.fx", 1.8f, [])
        {
            Stances = [new RiseOfLegendsStance("Charge", [])],
        };

        Assert.Throws<InvalidOperationException>(() => RiseOfLegendsStanceSelector.SelectClip(binding, "Charge", 7));
    }

    [Fact]
    public void SelectClip_UnknownStanceFailsExplicitly()
    {
        var binding = TwoChoiceBinding("ASSASSIN");

        var exception = Assert.Throws<InvalidOperationException>(() => RiseOfLegendsStanceSelector.SelectClip(binding, "Charge", 7));
        Assert.Contains("ASSASSIN", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Charge", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SelectClip_EmptyStanceNameThrows()
    {
        var binding = TwoChoiceBinding("ASSASSIN");

        Assert.Throws<ArgumentException>(() => RiseOfLegendsStanceSelector.SelectClip(binding, "", 7));
    }

    [Fact]
    public void SelectClip_ReturnsTheMissingClipPathWithoutSubstitution()
    {
        var binding = new RiseOfLegendsUnitBinding("ASSASSIN", "art/units/vinci/assassin_lod_0.bh3", "assassin.fx", 1.8f, [])
        {
            Stances =
            [
                new RiseOfLegendsStance("Shot",
                [
                    new RiseOfLegendsStanceChoice("art/units/vinci/shot_1.bha", 1.0, 1,
                        [new RiseOfLegendsExistAttachment("grip1 $$$", "musket", 0, 2643)]),
                ]),
            ],
        };

        // The path is absent from any file system, but the selector never
        // probes existence: the record itself is the result.
        var choice = RiseOfLegendsStanceSelector.SelectClip(binding, "shot", 99);
        Assert.Equal("art/units/vinci/shot_1.bha", choice.AnimationPath);
        Assert.Equal(1.0, choice.Weight);
        Assert.Equal(1, choice.Loops);
        Assert.Equal([new RiseOfLegendsExistAttachment("grip1 $$$", "musket", 0, 2643)], choice.Attachments);
    }

    private static RiseOfLegendsUnitBinding TwoChoiceBinding(string unitKey)
    {
        return new RiseOfLegendsUnitBinding(unitKey, "art/units/vinci/model_lod_0.bh3", "assassin.fx", 1.8f, [])
        {
            Stances =
            [
                new RiseOfLegendsStance("Idle", [Choice(ClipOne), Choice(ClipTwo)]),
                new RiseOfLegendsStance("Walk", [Choice(ClipTwo), Choice(ClipThree)]),
            ],
        };
    }

    private static RiseOfLegendsStanceChoice Choice(string path, double weight = 1.0)
    {
        return new RiseOfLegendsStanceChoice(path, weight, 1, []);
    }
}
