using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Synthetic grammar tests for the SHOGUN 2 animation text formats: tables, flat fragment slot files, matched
/// combat, and marker sidecars. Install-free. Each text is CRLF with a leading BOM where the data has one.
/// </summary>
public sealed class AnimationTextParserTests
{
    private const string TablesPath = "animations/animation_tables/animation_tables.txt";
    private const string FragmentPath = "animations/battleconfiguration/test_fragment.txt";

    [Fact]
    public void TableGrammarParsesSkeletonFragmentsEquipmentMountAndPermutedMembers()
    {
        var text = Crlf(
            "version 1",
            "",
            "// SHOGUN2 TABLES",
            "//SECTION ----",
            "animation_table empty",
            "{",
            "\tskeleton_type\tman_shogun",
            "}",
            "",
            "animation_table permuted",
            "{",
            "\tmount_table\tshogun_mount_horse_yari // trailing comment",
            "\tfragment\tbase_fragment\t\t\t\tdefault_equipment_display = primary_weapon, ambient",
            "",
            "\tfragment\tweapon_fragment",
            "\tskeleton_type\tman_shogun",
            "}");

        var set = AnimationTableSet.Parse("\uFEFF" + text, TablesPath);

        Assert.Equal(2, set.Tables.Count);
        var empty = set.Tables["empty"];
        Assert.Equal("man_shogun", empty.SkeletonType);
        Assert.Empty(empty.Fragments);
        Assert.Null(empty.MountTable);

        var permuted = set.Tables["PERMUTED"];
        Assert.Equal("man_shogun", permuted.SkeletonType);
        Assert.Equal("shogun_mount_horse_yari", permuted.MountTable);
        Assert.Equal(new[] { "base_fragment", "weapon_fragment" }, permuted.Fragments.Select(f => f.Name));
        Assert.Equal(new[] { "primary_weapon", "ambient" }, permuted.Fragments[0].DefaultEquipmentDisplay);
        Assert.Empty(permuted.Fragments[1].DefaultEquipmentDisplay);
    }

    [Fact]
    public void FragmentGrammarParsesQuotedFilenamesAttributesBooleansCancelAndVariants()
    {
        var text = Crlf(
            "version 1",
            "// COMBAT",
            "COMBAT_1\t\tfilename = \"Animations/SHOGUN_ANIMATION/BATTLE/x.anim\"\t\tblend_in_time = 0.5, selection_weight = 0.3",
            "combat_1 filename = \"Animations\\SHOGUN_ANIMATION\\BATTLE\\y.anim\", blend_in_time = 0.25",
            "SPECIAL_SLOT filename = \"animations/a.anim\", special = arrow_rider, special = bow_extended, equipment_usage = yari, primary_weapon = on, secondary_weapon = off, defensive = off, ambient = on, personal = off",
            "AIM_TO_COMBAT_READY cancel",
            "STAND filename = \"animations/b.anim\"");

        var file = FragmentFile.Parse("\uFEFF" + text, FragmentPath);

        var combat = file.Slots["Combat_1"];
        Assert.False(combat.Cancelled);
        Assert.Equal(2, combat.Clips.Count);
        Assert.Equal("Animations/SHOGUN_ANIMATION/BATTLE/x.anim", combat.Clips[0].Path);
        Assert.Equal("animations/shogun_animation/battle/x.anim", combat.Clips[0].PackPath);
        Assert.Equal(0.5f, combat.Clips[0].BlendInTime);
        Assert.Equal(0.3f, combat.Clips[0].SelectionWeight);
        Assert.Equal("animations/shogun_animation/battle/y.anim", combat.Clips[1].PackPath);
        Assert.Equal(0.25f, combat.Clips[1].BlendInTime);
        Assert.Null(combat.Clips[1].SelectionWeight);

        var special = file.Slots["SPECIAL_SLOT"].Clips.Single();
        Assert.Equal(new[] { "arrow_rider", "bow_extended" }, special.Specials);
        Assert.Equal("yari", special.EquipmentUsage);
        Assert.True(special.Flags["primary_weapon"]);
        Assert.False(special.Flags["secondary_weapon"]);
        Assert.False(special.Flags["defensive"]);
        Assert.True(special.Flags["ambient"]);
        Assert.False(special.Flags["personal"]);

        var cancelled = file.Slots["AIM_TO_COMBAT_READY"];
        Assert.True(cancelled.Cancelled);
        Assert.Empty(cancelled.Clips);

        var stand = file.Slots["STAND"].Clips.Single();
        Assert.Null(stand.BlendInTime);
        Assert.Null(stand.SelectionWeight);
        Assert.Equal("animations/b.anim", stand.PackPath);
    }

    [Fact]
    public void UnknownKeywordInTableThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "animation_table bad",
            "{",
            "\tskeleton_type man_shogun",
            "\tbogus_keyword x",
            "}");

        var error = Assert.Throws<InvalidDataException>(() => AnimationTableSet.Parse(text, TablesPath));

        Assert.Contains($"{TablesPath}:5:", error.Message, StringComparison.Ordinal);
        Assert.Contains("bogus_keyword", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownAttributeInFragmentThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "COMBAT_1 filename = \"animations/a.anim\"",
            "COMBAT_2 filename = \"animations/b.anim\", bogus_attr = 1");

        var error = Assert.Throws<InvalidDataException>(() => FragmentFile.Parse(text, FragmentPath));

        Assert.Contains($"{FragmentPath}:3:", error.Message, StringComparison.Ordinal);
        Assert.Contains("bogus_attr", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownKeywordInFragmentThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "COMBAT_1 filename = \"animations/a.anim\"",
            "COMBAT_2 frobnicate");

        var error = Assert.Throws<InvalidDataException>(() => FragmentFile.Parse(text, FragmentPath));

        Assert.Contains($"{FragmentPath}:3:", error.Message, StringComparison.Ordinal);
        Assert.Contains("frobnicate", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnterminatedTableBlockThrowsWithPathAndLineOfItsOpeningBrace()
    {
        var text = Crlf(
            "version 1",
            "animation_table open",
            "{",
            "\tskeleton_type man_shogun");

        var error = Assert.Throws<InvalidDataException>(() => AnimationTableSet.Parse(text, TablesPath));

        Assert.Contains($"{TablesPath}:3:", error.Message, StringComparison.Ordinal);
        Assert.Contains("unterminated", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnterminatedMatchedCombatBlockThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "matched_combat",
            "{",
            "\tentry\talliance = 0, start = charging, end = dead, equipment_usage = katana, filename = \"animations/a.anim\"");
        const string path = "animations/matched_combat/open.txt";

        var error = Assert.Throws<InvalidDataException>(() => MatchedCombatFile.Parse(text, path));

        Assert.Contains($"{path}:3:", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MalformedSlotLineThrowsWithPathAndLine()
    {
        var text = Crlf(
            "version 1",
            "COMBAT_1 filename = animations/unquoted.anim");

        var error = Assert.Throws<InvalidDataException>(() => FragmentFile.Parse(text, FragmentPath));

        Assert.Contains($"{FragmentPath}:2:", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MatchedCombatFileParsesEntriesOfEveryBlock()
    {
        var text = Crlf(
            "version 1",
            "",
            "matched_combat",
            "{",
            "\tentry\talliance = 0, start = charging, end = dead, equipment_usage = katana, filename = \"Animations/a/kill_attacker.anim\"",
            "\tentry\talliance = 1, start = standing, end = rider_dead, equipment_usage = katana, filename = \"Animations/a/kill_victim.anim\"",
            "}",
            "",
            "matched_combat",
            "{",
            "\tentry\talliance = 0, start = combat_ready, end = standing, equipment_usage = yari, filename = \"animations/b.anim\"",
            "}");

        var file = MatchedCombatFile.Parse(text, "animations/matched_combat/test.txt");

        Assert.Equal(2, file.Blocks.Count);
        Assert.Equal(2, file.Blocks[0].Entries.Count);
        var attacker = file.Blocks[0].Entries[0];
        Assert.Equal(0, attacker.Alliance);
        Assert.Equal("charging", attacker.Start);
        Assert.Equal("dead", attacker.End);
        Assert.Equal("katana", attacker.EquipmentUsage);
        Assert.Equal("animations/a/kill_attacker.anim", attacker.PackPath);
        Assert.Equal(1, file.Blocks[0].Entries[1].Alliance);
        Assert.Equal("yari", file.Blocks[1].Entries.Single().EquipmentUsage);
    }

    [Fact]
    public void MarkerFileParsesMarkerSmarkerAndMmarkerRecordsInAllPositionForms()
    {
        var text = Crlf(
            "Marker name: FOOTSTEP_WALK",
            "Position: 1s 100ms",
            "Type: Generic",
            "",
            "SMarker name: FOOTSTEP_RUN",
            "Position: 2s",
            "Type: Generic",
            "",
            "MMarker name: ANIMAL_FOLEY",
            "Position: 500ms",
            "Type: Generic",
            "",
            "Marker name: WING_FLAP_SLOW",
            "Position: 3s100ms",
            "Type: Generic",
            "",
            "Marker name: CAMPAIGN_ship",
            "Position: 1:1.741",
            "Type: Generic");

        var file = AnimationMarkerFile.Parse("\uFEFF" + text, "animations/shogun_animation/test.txt");

        Assert.Equal(5, file.Markers.Count);
        Assert.Equal("Marker", file.Markers[0].Keyword);
        Assert.Equal("FOOTSTEP_WALK", file.Markers[0].Name);
        Assert.Equal(TimeSpan.FromMilliseconds(1100), file.Markers[0].Time);
        Assert.Equal("SMarker", file.Markers[1].Keyword);
        Assert.Equal(TimeSpan.FromSeconds(2), file.Markers[1].Time);
        Assert.Equal("MMarker", file.Markers[2].Keyword);
        Assert.Equal(TimeSpan.FromMilliseconds(500), file.Markers[2].Time);
        Assert.Equal(TimeSpan.FromMilliseconds(3100), file.Markers[3].Time);
        Assert.Null(file.Markers[4].Time);
        Assert.Equal("1:1.741", file.Markers[4].PositionText);
        Assert.All(file.Markers, marker => Assert.Equal("Generic", marker.Type));
    }

    [Fact]
    public void MarkerFileRejectsAnUnknownFirstToken()
    {
        var text = Crlf(
            "Markr name: FOOTSTEP_WALK",
            "Position: 1s",
            "Type: Generic");

        var error = Assert.Throws<InvalidDataException>(() => AnimationMarkerFile.Parse(text, "animations/shogun_animation/bad.txt"));

        Assert.Contains("animations/shogun_animation/bad.txt:1:", error.Message, StringComparison.Ordinal);
    }

    private static string Crlf(params string[] lines)
    {
        return string.Join("\r\n", lines) + "\r\n";
    }
}
