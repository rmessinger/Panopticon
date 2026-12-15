using Panopticon.Content.Importing.Units;
using Panopticon.Logic.Object;
using Xunit;
using static Panopticon.Tests.Content.Importing.Units.MaterializationFixtures;
using static Panopticon.Tests.Content.Importing.Units.UnitRecordFixtures;

namespace Panopticon.Tests.Content.Importing.Units;

public class UnitCraterMaterializerTests
{
    private static WeaponRecord Shell(string name) => Weapon(name) with
    {
        PrimaryDamage = Authored.Of(Hp(100)),
        PrimaryDamageRadius = Authored.Of(Quantity.FromMeters(20)),
        DamageType = Authored.Of("EXPLOSION"),
        AttackRange = Authored.Of(Distance(150)),
        ReloadTime = Authored.Of(new Quantity(500, QuantityUnit.Milliseconds)),
    };

    private static WeaponTemplate MaterializeShell(WeaponRecord shell)
    {
        var unit = Unit("ShellUnit") with { MaxHealth = Authored.Of(Hp(50)), Weapons = ListOverride<ContentId>.Replace([shell.Id]) };
        return Materialize(Set(unit, shell)).Get<WeaponTemplate>(shell.Id);
    }

    [Fact]
    public void AuthoredCraterOverridesApplyFromRecord()
    {
        var weapon = MaterializeShell(Shell("Overridden") with
        {
            CraterRadius = Authored.Of(Quantity.FromMeters(4)),
            CraterDepth = Authored.Of(Quantity.FromMeters(0.5)),
        });

        Assert.Equal(4f, weapon.CraterRadius!.Value, 4);
        Assert.Equal(0.5f, weapon.CraterDepth!.Value, 4);
    }

    [Fact]
    public void AuthoredZeroCraterRadiusDisablesFromRecord()
    {
        var weapon = MaterializeShell(Shell("Disabled") with { CraterRadius = Authored.Of(Quantity.FromMeters(0)) });

        Assert.Equal(0f, weapon.CraterRadius!.Value);
        Assert.Null(TerrainDeformationSettings.Default.Resolve(weapon));
    }

    [Fact]
    public void OmittedCraterFieldsLeaveDefaultRule()
    {
        var weapon = MaterializeShell(Shell("Defaulted"));

        Assert.Null(weapon.CraterRadius);
        Assert.Null(weapon.CraterDepth);
        Assert.Equal(new CraterSize(10f, 2.5f), TerrainDeformationSettings.Default.Resolve(weapon));
    }

    [Fact]
    public void CraterOverrideInheritsFromParentRecord()
    {
        var parent = Shell("CraterParent") with { CraterRadius = Authored.Of(Quantity.FromMeters(6)) };
        var child = Shell("CraterChild") with { Parent = parent.Id };

        var inherited = (WeaponRecord)child.InheritFrom(parent);

        Assert.True(inherited.CraterRadius.IsPresent);
        Assert.Equal(6.0, inherited.CraterRadius.Value.Value);
    }
}
