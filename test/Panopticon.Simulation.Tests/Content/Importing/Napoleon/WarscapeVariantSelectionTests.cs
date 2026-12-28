using System;
using Panopticon.Content.Importing.Warscape;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Seeded slot selection. The pinned values are measured from the implementation once (regression pins, not an independent
/// reference); the rule itself is uniform over the options and is inferred from the data, not measured.
/// </summary>
public sealed class WarscapeVariantSelectionTests
{
    [Theory]
    [InlineData(1, "Inf_Line_French_Fusiliers", 0, "Heads", 4, 1)]
    [InlineData(1, "Inf_Line_French_Fusiliers", 1, "Heads", 4, 2)]
    [InlineData(42, "Inf_Line_French_Fusiliers", 0, "Hats", 3, 2)]
    public void FixedInputsGiveTheirPinnedIndex(int seed, string unitKey, int soldierIndex, string slot, int count, int expected)
    {
        Assert.Equal(expected, WarscapeVariantSelection.Pick(seed, unitKey, soldierIndex, slot, count));
    }

    [Fact]
    public void UnitKeyAndSlotAreCaseInsensitive()
    {
        Assert.Equal(
            WarscapeVariantSelection.Pick(7, "Inf_Line_French_Fusiliers", 3, "Heads", 9),
            WarscapeVariantSelection.Pick(7, "INF_LINE_FRENCH_FUSILIERS", 3, "heads", 9));
    }

    [Fact]
    public void PickIsInRangeForEveryCount()
    {
        for (var count = 1; count <= 12; count++)
        {
            for (var soldier = 0; soldier < 20; soldier++)
            {
                var index = WarscapeVariantSelection.Pick(5, "unit", soldier, "slot", count);
                Assert.InRange(index, 0, count - 1);
            }
        }
    }

    [Fact]
    public void ZeroOrNegativeCountThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WarscapeVariantSelection.Pick(1, "unit", 0, "slot", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WarscapeVariantSelection.Pick(1, "unit", 0, "slot", -1));
    }

    [Fact]
    public void NegativeSoldierIndexThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WarscapeVariantSelection.Pick(1, "unit", -1, "slot", 2));
    }

    [Fact]
    public void NullUnitKeyOrSlotThrows()
    {
        Assert.Throws<ArgumentNullException>(() => WarscapeVariantSelection.Pick(1, null!, 0, "slot", 2));
        Assert.Throws<ArgumentNullException>(() => WarscapeVariantSelection.Pick(1, "unit", 0, null!, 2));
    }
}
