#nullable enable
using System.Linq;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Proof chains over the installed THREE KINGDOMS packs, read-only. Interactive: requires THREE_KINGDOMS_PATH and skips
/// at discovery otherwise.
/// </summary>
public sealed class ThreeKingdomsAnimationResolverInstalledTests
{
    private const string CavalryTable = "cavalry_2h250";
    private const string InfantryTable = "infantry_2h250";
    private const string HorseTable = "horse_2h250";

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void CavalryTableNamesItsSkeletonMountAndUnmountTablesAndThreeFragments()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var resolver = new ThreeKingdomsAnimationResolver(fileSystem);

        var table = resolver.LoadTable(CavalryTable);

        Assert.Equal("male01", table.SkeletonName);
        Assert.Equal(HorseTable, table.MountTableName);
        Assert.Equal(InfantryTable, table.UnMountTableName);
        var fragments = table.Entries
            .Where(entry => entry.Type == ThreeKingdomsAnimationTable.EntryType.Fragment)
            .Select(entry => entry.Value)
            .ToList();
        Assert.Equal(3, fragments.Count);
        foreach (var fragment in fragments)
        {
            Assert.Equal("male01", resolver.LoadFragment(fragment).SkeletonName);
        }
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InfantryCombatIdleWinsInfCombatWithOneWeightedClip()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var resolver = new ThreeKingdomsAnimationResolver(fileSystem);

        var slot = ResolveAvailable(resolver, InfantryTable, "COMBAT_IDLE_1");

        Assert.Equal("inf_2h250_combat", slot.WinningFragment);
        Assert.Equal(0.3, slot.Config.SelectionWeight, 6);
        Assert.Equal(0.15, slot.Config.BlendInTime, 6);
        var clip = Assert.Single(slot.Variants);
        Assert.EndsWith("/inf_2h250_idle_active_01.anim", clip.Animation);
        AssertClipsExist(fileSystem, slot);
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InfantryAttackHigh3WinsInfCombatWithOneClip()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var resolver = new ThreeKingdomsAnimationResolver(fileSystem);

        var slot = ResolveAvailable(resolver, InfantryTable, "ATTACK_HIGH_3");

        Assert.Equal("inf_2h250_combat", slot.WinningFragment);
        var clip = Assert.Single(slot.Variants);
        Assert.EndsWith("/inf_2h250_atk_stb_high_03.anim", clip.Animation);
        AssertClipsExist(fileSystem, slot);
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InfantryChargeWinsInfDefaultWithThreeClipsInNumericOrder()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var resolver = new ThreeKingdomsAnimationResolver(fileSystem);

        var slot = ResolveAvailable(resolver, InfantryTable, "CHARGE");

        Assert.Equal("inf_2h250_default", slot.WinningFragment);
        Assert.Equal(1.0, slot.Config.SelectionWeight, 6);
        Assert.Equal(0.4, slot.Config.BlendInTime, 6);
        Assert.Equal(3, slot.Variants.Count);
        Assert.EndsWith("charge_01.anim", slot.Variants[0].Animation);
        Assert.EndsWith("charge_02.anim", slot.Variants[1].Animation);
        Assert.EndsWith("charge_03.anim", slot.Variants[2].Animation);
        AssertClipsExist(fileSystem, slot);
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void HorseAttackLow9WinsHr1250CombatOverHr1BaseCombat()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var resolver = new ThreeKingdomsAnimationResolver(fileSystem);

        var slot = ResolveAvailable(resolver, HorseTable, "ATTACK_LOW_9");

        Assert.Equal("hr1_250_combat", slot.WinningFragment);
        var clip = Assert.Single(slot.Variants);
        Assert.Equal("animations/battle/mount/horse01/hr01_1h095/attack/hr1_1h095_attack_02.anim", clip.Animation);
        AssertClipsExist(fileSystem, slot);
    }

    private static ThreeKingdomsResolvedAnimationSlot ResolveAvailable(
        ThreeKingdomsAnimationResolver resolver,
        string table,
        string slot)
    {
        var result = resolver.ResolveSlot(table, slot);
        Assert.True(result.IsResolved, result.Reason);
        return result.Slot!;
    }

    private static void AssertClipsExist(FileSystem fileSystem, ThreeKingdomsResolvedAnimationSlot slot)
    {
        Assert.Empty(slot.MissingClipReferences);
        foreach (var variant in slot.Variants)
        {
            Assert.NotNull(fileSystem.GetFile(variant.Animation));
        }
    }
}
