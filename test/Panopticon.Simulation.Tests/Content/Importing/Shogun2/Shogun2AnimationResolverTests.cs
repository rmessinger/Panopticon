using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Install-free resolver tests: the override rule, named reasons for unknown units and slots, and seeded picks. The
/// pack is a <see cref="MemoryFileSystem"/> with a tiny table file and two fragments; unit rows come from a synthetic
/// <c>unit_stats_land</c> table with only the columns the resolver reads.
/// </summary>
public sealed class Shogun2AnimationResolverTests
{
    private const string TablesPath = "animations/animation_tables/animation_tables.txt";
    private const string FragmentDirectory = "animations/battleconfiguration/";

    private static readonly DbSchema UnitSchema = new(
        "unit_stats_land_tables",
        16,
        new[]
        {
            new DbColumn("key", DbColumnType.StringU16),
            new DbColumn("man_animations_table", DbColumnType.StringU16),
            new DbColumn("mount_animations_table", DbColumnType.OptionalStringU16),
        });

    [Fact]
    public void LaterFragmentReplacesAnEarlierSlotAndEarlierSlotsNotRedefinedStay()
    {
        var resolver = CreateResolver();

        var stand = resolver.ResolveByTable("man_table", "STAND_IDLE_1");
        Assert.True(stand.IsResolved);
        Assert.Equal("weapon_fragment", stand.Slot!.WinningFragment);
        Assert.Equal(new[] { "animations/weapon/stand_weapon.anim" }, stand.Slot.Variants.Select(v => v.PackPath));

        var combat = resolver.ResolveByTable("man_table", "COMBAT_IDLE_1");
        Assert.True(combat.IsResolved);
        Assert.Equal("base_fragment", combat.Slot!.WinningFragment);
        Assert.Equal("animations/base/combat_base.anim", combat.Slot.Variants.Single().PackPath);
    }

    [Fact]
    public void OverrideFollowsTableOrderSoTheSameFragmentsReversedGiveTheOtherDefinition()
    {
        var resolver = CreateResolver();

        var reversed = resolver.ResolveByTable("reversed_table", "STAND_IDLE_1");

        Assert.True(reversed.IsResolved);
        Assert.Equal("base_fragment", reversed.Slot!.WinningFragment);
        Assert.Equal("animations/base/stand_base.anim", reversed.Slot.Variants.Single().PackPath);
    }

    [Fact]
    public void VariantLinesWithinTheWinningFragmentAccumulate()
    {
        var resolver = CreateResolver();

        var charge = resolver.ResolveByTable("man_table", "CHARGE");

        Assert.True(charge.IsResolved);
        Assert.Equal(2, charge.Slot!.Variants.Count);
        Assert.Equal(new[] { 0, 1 }, charge.Slot.Variants.Select(v => v.Index));
        Assert.All(charge.Slot.Variants, v => Assert.Equal(1.0f, v.BlendInTime));
    }

    [Fact]
    public void UnknownUnitGivesANamedReasonAndDoesNotThrow()
    {
        var resolver = CreateResolver();

        var result = resolver.Resolve("No_Such_Unit", "STAND_IDLE_1", Shogun2AnimationRole.Man);

        Assert.False(result.IsResolved);
        Assert.Null(result.Slot);
        Assert.Equal(Shogun2AnimationResolver.UnknownUnitReason, result.Reason);
    }

    [Fact]
    public void UnknownSlotGivesANamedReasonAndDoesNotThrow()
    {
        var resolver = CreateResolver();

        var result = resolver.Resolve("Inf_Unit", "NO_SUCH_SLOT", Shogun2AnimationRole.Man);

        Assert.False(result.IsResolved);
        Assert.Equal(Shogun2AnimationResolver.UnknownSlotReason, result.Reason);
    }

    [Fact]
    public void MissingMountTableGivesANamedReasonForMountRole()
    {
        var resolver = CreateResolver();

        var result = resolver.Resolve("Inf_Unit", "STAND_IDLE_1", Shogun2AnimationRole.Mount);

        Assert.Equal(Shogun2AnimationResolver.NoMountTableReason, result.Reason);
    }

    [Fact]
    public void UnknownTableGivesANamedReason()
    {
        var resolver = CreateResolver();

        var result = resolver.ResolveByTable("no_such_table", "STAND_IDLE_1");

        Assert.Equal(Shogun2AnimationResolver.UnknownTableReason, result.Reason);
    }

    [Fact]
    public void MountRoleResolvesThroughTheMountTableOfTheRow()
    {
        var resolver = CreateResolver();

        var mount = resolver.Resolve("Cav_Unit", "STAND_IDLE_1", Shogun2AnimationRole.Mount);

        Assert.True(mount.IsResolved);
        Assert.Equal("mount_table_one", mount.Slot!.TableName);
        Assert.Equal("horse", mount.Slot.SkeletonType);
        Assert.Equal("Cav_Unit", mount.Slot.UnitKey);
        Assert.Equal("animations/horse/stand_horse.anim", mount.Slot.Variants.Single().PackPath);
    }

    [Fact]
    public void PickIsDeterministicForTheSameSeedUnitAndSoldier()
    {
        var slot = FiveEqualVariants();

        for (var soldier = 0; soldier < 50; soldier++)
        {
            var first = Shogun2AnimationResolver.Pick(slot, 1, "Inf_Unit", soldier);
            var second = Shogun2AnimationResolver.Pick(slot, 1, "Inf_Unit", soldier);
            Assert.Equal(first.Index, second.Index);
            Assert.Equal(first.PackPath, second.PackPath);
        }
    }

    [Fact]
    public void FiveEqualVariantsEachAppearWithinTenToThirtyPercentOverTwoHundredSoldiers()
    {
        var slot = FiveEqualVariants();
        var counts = new int[5];
        for (var soldier = 0; soldier < 200; soldier++)
        {
            counts[Shogun2AnimationResolver.Pick(slot, 1, "Inf_Unit", soldier).Index]++;
        }

        foreach (var count in counts)
        {
            Assert.InRange(count / 200.0, 0.10, 0.30);
        }
    }

    [Fact]
    public void SelectionWeightThreeToOneGivesAboutSeventyFiveTwentyFiveOverTwoHundredSoldiers()
    {
        var slot = new ResolvedAnimationSlot(
            "Inf_Unit",
            "man_table",
            "man_shogun",
            "CHARGE",
            "weapon_fragment",
            new[]
            {
                new AnimationVariant(0, "animations/a.anim", 1.0f, 3.0f, null),
                new AnimationVariant(1, "animations/b.anim", 1.0f, 1.0f, null),
            });

        var heavy = Enumerable.Range(0, 200)
            .Count(soldier => Shogun2AnimationResolver.Pick(slot, 1, "Inf_Unit", soldier).Index == 0);

        Assert.InRange(heavy / 200.0, 0.65, 0.85);
    }

    private static ResolvedAnimationSlot FiveEqualVariants()
    {
        return new ResolvedAnimationSlot(
            "Inf_Unit",
            "man_table",
            "man_shogun",
            "CHARGE",
            "weapon_fragment",
            Enumerable.Range(0, 5)
                .Select(i => new AnimationVariant(i, $"animations/charge_{i}.anim", 1.0f, null, null))
                .ToList());
    }

    private static Shogun2AnimationResolver CreateResolver()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(TablesPath, Crlf(
            "version 1",
            "animation_table man_table",
            "{",
            "\tskeleton_type\tman_shogun",
            "\tfragment\tbase_fragment",
            "\tfragment\tweapon_fragment",
            "\tmount_table\tmount_table_one",
            "}",
            "animation_table reversed_table",
            "{",
            "\tskeleton_type\tman_shogun",
            "\tfragment\tweapon_fragment",
            "\tfragment\tbase_fragment",
            "}",
            "animation_table mount_table_one",
            "{",
            "\tskeleton_type\thorse",
            "\tfragment\thorse_fragment",
            "}"));
        fileSystem.AddFile(FragmentDirectory + "base_fragment.txt", Crlf(
            "version 1",
            "STAND_IDLE_1 filename = \"animations/base/stand_base.anim\"",
            "COMBAT_IDLE_1 filename = \"animations/base/combat_base.anim\""));
        fileSystem.AddFile(FragmentDirectory + "weapon_fragment.txt", Crlf(
            "version 1",
            "STAND_IDLE_1 filename = \"animations/weapon/stand_weapon.anim\"",
            "CHARGE filename = \"animations/weapon/charge_a.anim\", blend_in_time = 1.0",
            "CHARGE filename = \"animations/weapon/charge_b.anim\", blend_in_time = 1.0"));
        fileSystem.AddFile(FragmentDirectory + "horse_fragment.txt", Crlf(
            "version 1",
            "STAND_IDLE_1 filename = \"animations/horse/stand_horse.anim\""));

        var unitRows = new object?[][]
        {
            new object?[] { "Inf_Unit", "man_table", null },
            new object?[] { "Cav_Unit", "man_table", "mount_table_one" },
        };
        var bytes = SyntheticDbTableBuilder.Build(UnitSchema, unitRows);
        var table = DbTable.Read(new MemoryStream(bytes), "unit_stats_land", UnitSchema);

        return new Shogun2AnimationResolver(fileSystem, table);
    }

    private static string Crlf(params string[] lines)
    {
        return string.Join("\r\n", lines) + "\r\n";
    }
}
