using System.Text;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.Logic.Object;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Logic.Object.Weapon;

public class TerrainDeformationSettingsTests
{
    private static WeaponTemplate Template(DamageType damageType, float radius)
    {
        var template = new WeaponTemplate();
        template.Nuggets.Add(new DamageNugget { DamageType = damageType, Radius = radius });
        return template;
    }

    [Fact]
    public void ExplosionTwentyMetreRadiusCraters()
    {
        var crater = TerrainDeformationSettings.Default.Resolve(Template(DamageType.Explosion, 20f));

        Assert.Equal(new CraterSize(10f, 2.5f), crater);
    }

    [Fact]
    public void ExplosionFiftyMetreRadiusClampsToMaxima()
    {
        var crater = TerrainDeformationSettings.Default.Resolve(Template(DamageType.Explosion, 50f));

        Assert.Equal(new CraterSize(15f, 3f), crater);
    }

    [Fact]
    public void TwoRingWeaponSizesCraterFromLargestRing()
    {
        var template = Template(DamageType.Explosion, 4f);
        template.Nuggets.Add(new DamageNugget { DamageType = DamageType.Explosion, Radius = 20f });

        Assert.Equal(new CraterSize(10f, 2.5f), TerrainDeformationSettings.Default.Resolve(template));
    }

    [Fact]
    public void TwoRingWeaponWithSmallSecondaryRingUsesPrimary()
    {
        var template = Template(DamageType.Explosion, 20f);
        template.Nuggets.Add(new DamageNugget { DamageType = DamageType.Explosion, Radius = 5f });

        Assert.Equal(new CraterSize(10f, 2.5f), TerrainDeformationSettings.Default.Resolve(template));
    }

    [Fact]
    public void ExplosionFiveMetreRadiusMakesNoCrater()
    {
        Assert.Null(TerrainDeformationSettings.Default.Resolve(Template(DamageType.Explosion, 5f)));
    }

    [Theory]
    [InlineData(DamageType.SmallArms)]
    [InlineData(DamageType.Flame)]
    [InlineData(DamageType.Poison)]
    [InlineData(DamageType.Radiation)]
    [InlineData(DamageType.ArmorPiercing)]
    [InlineData(DamageType.ParticleBeam)]
    public void NonExplosiveTypesMakeNoCraterRegardlessOfRadius(DamageType damageType)
    {
        Assert.Null(TerrainDeformationSettings.Default.Resolve(Template(damageType, 50f)));
    }

    [Fact]
    public void ZeroRadiusOverrideDisablesCrater()
    {
        var template = Template(DamageType.Explosion, 20f);
        template.CraterRadius = 0f;

        Assert.Null(TerrainDeformationSettings.Default.Resolve(template));
    }

    [Fact]
    public void ZeroDepthOverrideDisablesCrater()
    {
        var template = Template(DamageType.Explosion, 20f);
        template.CraterDepth = 0f;

        Assert.Null(TerrainDeformationSettings.Default.Resolve(template));
    }

    [Fact]
    public void OverridesWinOverNonExplosiveDefaults()
    {
        var template = Template(DamageType.SmallArms, 50f);
        template.CraterRadius = 4f;
        template.CraterDepth = 1f;

        Assert.Equal(new CraterSize(4f, 1f), TerrainDeformationSettings.Default.Resolve(template));
    }

    [Fact]
    public void RadiusOverrideKeepsDefaultDepthRule()
    {
        var template = Template(DamageType.Explosion, 20f);
        template.CraterRadius = 8f;

        Assert.Equal(new CraterSize(8f, 2f), TerrainDeformationSettings.Default.Resolve(template));
    }

    [Fact]
    public void IniKeysOverrideDefaults()
    {
        var store = ParseWeapon(
            """
            Weapon TestCraterShell
              PrimaryDamage = 100
              PrimaryDamageRadius = 20
              DamageType = EXPLOSION
              CraterRadius = 4
              CraterDepth = 0.5
            End
            """);

        var weapon = store.WeaponTemplates.GetByName("TestCraterShell");
        var metresPerUnit = 0.3048f;

        Assert.Equal(4f * metresPerUnit, weapon.CraterRadius!.Value, 4);
        Assert.Equal(0.5f * metresPerUnit, weapon.CraterDepth!.Value, 4);
        Assert.Equal(weapon.CraterRadius.Value, TerrainDeformationSettings.Default.Resolve(weapon)!.Value.Radius);
    }

    [Fact]
    public void IniZeroCraterRadiusDisablesCrater()
    {
        var store = ParseWeapon(
            """
            Weapon TestNoCraterShell
              PrimaryDamage = 100
              PrimaryDamageRadius = 20
              DamageType = EXPLOSION
              CraterRadius = 0
            End
            """);

        Assert.Null(TerrainDeformationSettings.Default.Resolve(store.WeaponTemplates.GetByName("TestNoCraterShell")));
    }

    [Fact]
    public void IniWithoutCraterKeysUsesDefaultRule()
    {
        var store = ParseWeapon(
            """
            Weapon TestDefaultShell
              PrimaryDamage = 100
              PrimaryDamageRadius = 20
              DamageType = EXPLOSION
            End
            """);

        var weapon = store.WeaponTemplates.GetByName("TestDefaultShell");

        Assert.Null(weapon.CraterRadius);
        Assert.Null(weapon.CraterDepth);
    }

    private static AssetStore ParseWeapon(string ini)
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(@"Data\INI\Test.ini", ini);

        var store = new AssetStore(SageGame.CncGenerals, fileSystem, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        store.PushScope();
        new IniParser(fileSystem.GetFile(@"Data\INI\Test.ini")!, store, SageGame.CncGenerals, new IniDataContext(), Encoding.UTF8).ParseFile();
        return store;
    }
}
