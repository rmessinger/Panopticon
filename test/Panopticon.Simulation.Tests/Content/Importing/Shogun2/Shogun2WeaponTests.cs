using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Yari weapon attachment for the seeded yari ashigaru squad. Real-data tests read the install through
/// <see cref="Shogun2Install"/>; the rule and the 341-vertex count are measured on the installed game files.
/// </summary>
public sealed class Shogun2WeaponTests
{
    private const string UnitKey = "Inf_Spear_Yari_Ashigaru";
    private const int Seed = 1;

    [Fact]
    public void PropOfThemeStripsTheShogunPrefix()
    {
        Assert.Equal("long_yari", Shogun2WeaponResolver.PropOfTheme("shogun_long_yari"));
        Assert.Equal("long_yari", Shogun2WeaponResolver.PropOfTheme("long_yari"));
        Assert.Null(Shogun2WeaponResolver.PropOfTheme(string.Empty));
    }

    [Shogun2Fact]
    public void UnmatchedThemeImportsNothingAndWarns()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var diagnostics = new Shogun2ImportDiagnostics();

        var weapon = Shogun2WeaponResolver.ResolveTheme(UnitKey, "shogun_no_such_weapon", new AssetImportContext(fileSystem, null), diagnostics);

        Assert.Null(weapon);
        Assert.Contains(diagnostics.Warnings, w => w.Contains("no prop 'no_such_weapon'"));
    }

    [Shogun2Fact]
    public void UnitWithoutUnitStatsRowImportsNothingAndWarns()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var diagnostics = new Shogun2ImportDiagnostics();
        var table = Shogun2WeaponResolver.LoadUnitStatsLand(fileSystem);

        var weapon = Shogun2WeaponResolver.ResolveUnit("No_Such_Unit", table, new AssetImportContext(fileSystem, null), diagnostics);

        Assert.Null(weapon);
        Assert.Contains(diagnostics.Warnings, w => w.Contains("0 rows for 'No_Such_Unit'"));
    }

    [Shogun2Fact]
    public void YariAshigaruThemeResolvesToLongYariAtLodOneWith341Vertices()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var weapon = ResolveYariWeapon(fileSystem);

        Assert.Equal("shogun_long_yari", weapon.EquipmentTheme);
        Assert.Equal("long_yari", weapon.Prop, ignoreCase: true);
        Assert.Equal(Shogun2WeaponResolver.Mesh1Path, weapon.MeshPath);
        Assert.Equal(Shogun2WeaponResolver.Mesh1TextureStem, weapon.TextureStem);
        Assert.Equal(1, weapon.Lod);
        Assert.Equal(341, weapon.VertexCount);
    }

    [Shogun2Fact]
    public void ComposedSoldierCarriesTheWeaponOnBoneOneWithUnchangedSignature()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);
        var soldierPath = Shogun2UnitVariantResolver.Load(fileSystem).Resolve(UnitKey, faction: null).Soldier.Path;
        var weapon = ResolveYariWeapon(fileSystem);

        var plain = Shogun2UnitVariantComposer.Compose(soldierPath, UnitKey, "soldier", 0, Seed, context, new Shogun2PartCache());
        var armed = Shogun2UnitVariantComposer.Compose(
            soldierPath, UnitKey, "soldier", 0, Seed, context, new Shogun2PartCache(), weapon: weapon);

        Assert.True(armed.WeaponAttached);
        Assert.Null(armed.WeaponWarning);
        Assert.Equal("Weapon1", armed.Model.Skeleton.Bones[Shogun2WeaponResolver.WeaponBoneIndex].Name, ignoreCase: true);
        var weaponSubs = armed.Model.SubObjects.Where(s => s.FullName.StartsWith("weapon.", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(weaponSubs);
        Assert.All(weaponSubs, s => Assert.Equal(Shogun2WeaponResolver.WeaponBoneIndex, s.ParentBoneIndex));
        Assert.Equal(plain.Model.SubObjects.Count + weaponSubs.Count, armed.Model.SubObjects.Count);
        Assert.Equal(plain.Signature, armed.Signature);
        Assert.Equal(plain.RigidPartCount, armed.RigidPartCount);
        Assert.Equal(plain.Picks.Select(p => p.MeshPath), armed.Picks.Select(p => p.MeshPath));
    }

    [Shogun2Fact]
    public void SpearVertexFollowsTheWeaponBoneThroughTheChargeClip()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);
        var soldierPath = Shogun2UnitVariantResolver.Load(fileSystem).Resolve(UnitKey, faction: null).Soldier.Path;
        var weapon = ResolveYariWeapon(fileSystem);
        var armed = Shogun2UnitVariantComposer.Compose(
            soldierPath, UnitKey, "soldier", 0, Seed, context, new Shogun2PartCache(), weapon: weapon);

        var spearSub = armed.Model.SubObjects.First(s => s.FullName.StartsWith("weapon.", StringComparison.Ordinal));
        var spear = (ImportedMesh)spearSub.RenderObject;
        var stored = spear.Vertices[0].Position;

        var animations = Shogun2AnimationResolver.Load(fileSystem);
        var charge = animations.Resolve(UnitKey, "CHARGE", Shogun2AnimationRole.Man);
        Assert.NotNull(charge.Slot);
        var variant = Shogun2AnimationResolver.Pick(charge.Slot!, Seed, UnitKey, 0);
        var clip = ReadClip(fileSystem, variant.PackPath);

        var bone = Shogun2WeaponResolver.WeaponBoneIndex;
        var early = Vector3.Transform(stored, clip.ComputeWorldTransforms(0)[bone]);
        var late = Vector3.Transform(stored, clip.ComputeWorldTransforms(clip.FrameCount / 2)[bone]);

        Assert.Equal(bone, spearSub.ParentBoneIndex);
        Assert.True(Vector3.Distance(early, late) > 1e-3f, $"spear vertex did not move: {early} vs {late}");
    }

    private static Shogun2WeaponAttachment ResolveYariWeapon(FileSystem fileSystem)
    {
        var table = Shogun2WeaponResolver.LoadUnitStatsLand(fileSystem);
        var weapon = Shogun2WeaponResolver.ResolveUnit(UnitKey, table, new AssetImportContext(fileSystem, null), new Shogun2ImportDiagnostics());
        Assert.NotNull(weapon);
        return weapon!;
    }

    private static AnimFile ReadClip(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new FileNotFoundException(path, path);
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return AnimFile.Read(buffer, path);
    }
}
