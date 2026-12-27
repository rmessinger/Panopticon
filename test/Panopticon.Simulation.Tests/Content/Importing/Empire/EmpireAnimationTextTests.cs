using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Synthetic tests for the EMPIRE and NAPOLEON dialect of the animation text formats. Install-free.
/// Each text is CRLF, as the data is.
/// </summary>
public sealed class EmpireAnimationTextTests
{
    private const string TablesPath = "animations/animation_tables/animation_tables.txt";
    private const string FragmentPath = "animations/battleconfiguration/test_fragment.txt";

    [Fact]
    public void FragmentAcceptsWhitespaceSeparatedAttributesWithOptionalComma()
    {
        var text = Crlf(
            "version 1",
            "// EMPIRE FRAGMENT",
            "SLOT  filename = \"animations/a.anim\",  blend_in_time = 0.25    equipment_usage = lance",
            "SLOT filename = \"animations/b.anim\" special = arrow_rider special = bow_extended personal = on");

        var file = FragmentFile.Parse(text, FragmentPath, AnimationTextDialect.Empire);

        var clips = file.Slots["SLOT"].Clips;
        Assert.Equal(2, clips.Count);
        Assert.Equal(0.25f, clips[0].BlendInTime);
        Assert.Equal("lance", clips[0].EquipmentUsage);
        Assert.Equal("animations/b.anim", clips[1].PackPath);
        Assert.Equal(new[] { "arrow_rider", "bow_extended" }, clips[1].Specials);
        Assert.True(clips[1].Flags["personal"]);
    }

    [Fact]
    public void FragmentAcceptsTrailingCommaAtEndOfLine()
    {
        var text = Crlf(
            "version 1",
            "SLOT filename = \"animations/c.anim\", blend_in_time = 0.5, ambient = on,",
            "STAND filename = \"animations/d.anim\",",
            "AIM cancel");

        var file = FragmentFile.Parse(text, FragmentPath, AnimationTextDialect.Empire);

        var slot = file.Slots["SLOT"].Clips.Single();
        Assert.Equal(0.5f, slot.BlendInTime);
        Assert.True(slot.Flags["ambient"]);
        Assert.Equal("animations/d.anim", file.Slots["STAND"].Clips.Single().PackPath);
        Assert.True(file.Slots["AIM"].Cancelled);
    }

    [Fact]
    public void TableAcceptsEmptyEquipmentDisplayAndTrailingCommaInDisplayList()
    {
        var text = Crlf(
            "version 1",
            "animation_table empire_table",
            "{",
            "\tskeleton_type\tman_shogun",
            "\tfragment\tbase_fragment\t\t\t\tdefault_equipment_display =",
            "\tfragment\tweapon_fragment\t\t\t\tdefault_equipment_display = primary_weapon, ambient,",
            "\tfragment\tthird_fragment",
            "}");

        var set = AnimationTableSet.Parse(text, TablesPath, AnimationTextDialect.Empire);

        var fragments = set.Tables["empire_table"].Fragments;
        Assert.Equal(new[] { "base_fragment", "weapon_fragment", "third_fragment" }, fragments.Select(f => f.Name));
        Assert.Empty(fragments[0].DefaultEquipmentDisplay);
        Assert.Equal(new[] { "primary_weapon", "ambient" }, fragments[1].DefaultEquipmentDisplay);
        Assert.Empty(fragments[2].DefaultEquipmentDisplay);
    }

    [Fact]
    public void Shogun2ParseRejectsWhitespaceSeparatedFragmentAttributes()
    {
        var text = Crlf(
            "version 1",
            "SLOT filename = \"animations/a.anim\", blend_in_time = 0.25 equipment_usage = lance");

        Assert.Throws<InvalidDataException>(() => FragmentFile.Parse(text, FragmentPath));
    }

    [Fact]
    public void Shogun2ParseRejectsEmptyEquipmentDisplay()
    {
        var text = Crlf(
            "version 1",
            "animation_table empire_table",
            "{",
            "\tskeleton_type\tman_shogun",
            "\tfragment\tbase_fragment default_equipment_display =",
            "}");

        Assert.Throws<InvalidDataException>(() => AnimationTableSet.Parse(text, TablesPath));
    }

    [Fact]
    public void Shogun2ParseRejectsTrailingCommaInEquipmentDisplayList()
    {
        var text = Crlf(
            "version 1",
            "animation_table empire_table",
            "{",
            "\tskeleton_type\tman_shogun",
            "\tfragment\tbase_fragment default_equipment_display = primary_weapon,",
            "}");

        Assert.Throws<InvalidDataException>(() => AnimationTableSet.Parse(text, TablesPath));
    }

    [Fact]
    public void UnterminatedQuoteThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "COMBAT_1 filename = \"animations/a.anim",
            "COMBAT_2 filename = \"animations/b.anim\"");

        var error = Assert.Throws<InvalidDataException>(() => FragmentFile.Parse(text, FragmentPath, AnimationTextDialect.Empire));

        Assert.Contains($"{FragmentPath}:2:", error.Message, StringComparison.Ordinal);
        Assert.Contains("unterminated quoted string", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownAttributeThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "COMBAT_1 filename = \"animations/a.anim\"",
            "COMBAT_2 filename = \"animations/b.anim\" bogus_attr = 1");

        var error = Assert.Throws<InvalidDataException>(() => FragmentFile.Parse(text, FragmentPath, AnimationTextDialect.Empire));

        Assert.Contains($"{FragmentPath}:3:", error.Message, StringComparison.Ordinal);
        Assert.Contains("bogus_attr", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BadOnOffValueThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "COMBAT_1 filename = \"animations/a.anim\"",
            "COMBAT_2 filename = \"animations/b.anim\" personal = yes");

        var error = Assert.Throws<InvalidDataException>(() => FragmentFile.Parse(text, FragmentPath, AnimationTextDialect.Empire));

        Assert.Contains($"{FragmentPath}:3:", error.Message, StringComparison.Ordinal);
        Assert.Contains("expected on or off", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownTableKeywordThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "animation_table bad",
            "{",
            "\tskeleton_type man_shogun",
            "\tbogus_keyword x",
            "}");

        var error = Assert.Throws<InvalidDataException>(() => AnimationTableSet.Parse(text, TablesPath, AnimationTextDialect.Empire));

        Assert.Contains($"{TablesPath}:5:", error.Message, StringComparison.Ordinal);
        Assert.Contains("bogus_keyword", error.Message, StringComparison.Ordinal);
    }

    private static string Crlf(params string[] lines)
    {
        return string.Join("\r\n", lines) + "\r\n";
    }
}
