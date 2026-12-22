using System;
using System.Collections.Generic;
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

    /// <summary>
    /// Measured pose of the drawn yari for soldier 0 at yar_charge frames 0 and 6. The pose is the runtime chain
    /// (<c>ModelBoneInstance.Matrix * parent</c>, ModelInstance.cs:110) built from the importer's offsets, so it equals
    /// the clip's engine pose. Distances are in model units. The stage charge direction is world X (GroundTransform
    /// has no rotation). Tip rule: the end of the shaft whose narrowest cross-section, over the outer 5 percent of
    /// its length, is smaller. This is a geometry rule, not a texture check; the blade texture was not inspected.
    /// </summary>
    [Shogun2Fact]
    public void DrawnYariFollowsChargeDirectionAndRightHand()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);
        var soldierPath = Shogun2UnitVariantResolver.Load(fileSystem).Resolve(UnitKey, faction: null).Soldier.Path;
        var weapon = ResolveYariWeapon(fileSystem);
        var armed = Shogun2UnitVariantComposer.Compose(
            soldierPath, UnitKey, "soldier", 0, Seed, context, new Shogun2PartCache(), weapon: weapon);

        var skeleton = armed.Model.Skeleton;
        var spearSub = armed.Model.SubObjects.First(s => s.FullName.StartsWith("weapon.", StringComparison.Ordinal));
        var spear = ((ImportedMesh)spearSub.RenderObject).Vertices.Select(v => v.Position).ToList();

        var animations = Shogun2AnimationResolver.Load(fileSystem);
        var charge = animations.Resolve(UnitKey, "CHARGE", Shogun2AnimationRole.Man);
        Assert.NotNull(charge.Slot);
        var clip = ReadClip(fileSystem, Shogun2AnimationResolver.Pick(charge.Slot!, Seed, UnitKey, 0).PackPath);
        var clipNames = Shogun2SkeletonImporter.CanonicalBoneNamesOf(clip);
        var hand = Enumerable.Range(0, skeleton.Bones.Count)
            .First(b => string.Equals(skeleton.Bones[b].Name, "RightHand", StringComparison.OrdinalIgnoreCase));
        var forward = Vector3.UnitX;

        foreach (var frame in new[] { 0, 6 })
        {
            var relative = PoseRelative(skeleton, clip, clipNames, frame);
            var (tip, butt) = SpearEnds(spear, relative[spearSub.ParentBoneIndex]);
            var axis = Vector3.Normalize(tip - butt);
            var angle = AngleDeg(axis, forward);
            var handPosition = relative[hand].Translation;
            var handDistance = Vector3.Cross(handPosition - butt, axis).Length();

            Assert.True(angle < 20f, $"frame {frame}: spear is {angle:F1} degrees from the charge direction.");
            Assert.True(handDistance < 0.15f, $"frame {frame}: right hand is {handDistance:F3} from the shaft line.");
            Assert.True(Vector3.Dot(axis, forward) > 0.9f, $"frame {frame}: tip is not the forward end.");
            Assert.True(Math.Abs(angle - 90f) > 60f, $"frame {frame}: drawn spear is at the bind angle (90 degrees).");
        }
    }

    /// <summary>Runtime relative bone transforms for a frame; frame -1 is the bind pose.</summary>
    private static Matrix4x4[] PoseRelative(ImportedSkeleton skeleton, AnimFile clip, IReadOnlyList<string> clipNames, int frame)
    {
        var relative = new Matrix4x4[skeleton.Bones.Count];
        for (var b = 0; b < relative.Length; b++)
        {
            var bone = skeleton.Bones[b];
            var clipBone = -1;
            for (var c = 0; c < clipNames.Count; c++)
            {
                if (string.Equals(clipNames[c], bone.Name, StringComparison.OrdinalIgnoreCase))
                {
                    clipBone = c;
                    break;
                }
            }

            var local = frame < 0 || clipBone < 0
                ? bone.BindLocalMatrix
                : Shogun2SkeletonImporter.ToLocalMatrix(Shogun2SkeletonImporter.GetEnginePose(clip, frame, clipBone));
            relative[b] = bone.ParentIndex < 0 ? local : local * relative[bone.ParentIndex];
        }

        return relative;
    }

    /// <summary>Butt and tip of the shaft under <paramref name="bone"/>, by the outer-5-percent minimum radius rule.</summary>
    private static (Vector3 Tip, Vector3 Butt) SpearEnds(IReadOnlyList<Vector3> vertices, Matrix4x4 bone)
    {
        var points = vertices.Select(v => Vector3.Transform(v, bone)).ToList();
        var centroid = points.Aggregate(Vector3.Zero, (a, p) => a + p) / points.Count;
        var first = points.OrderByDescending(p => (p - centroid).LengthSquared()).First();
        var second = points.OrderByDescending(p => (p - first).LengthSquared()).First();
        var axis = Vector3.Normalize(second - first);
        var t = points.Select(p => Vector3.Dot(p - centroid, axis)).ToList();
        var band = 0.05f * (t.Max() - t.Min());

        float Radius(int i)
        {
            var d = points[i] - centroid;
            return (d - axis * Vector3.Dot(d, axis)).Length();
        }

        var low = Enumerable.Range(0, points.Count).Where(i => t[i] <= t.Min() + band).ToList();
        var high = Enumerable.Range(0, points.Count).Where(i => t[i] >= t.Max() - band).ToList();
        var lowCentre = low.Aggregate(Vector3.Zero, (a, i) => a + points[i]) / low.Count;
        var highCentre = high.Aggregate(Vector3.Zero, (a, i) => a + points[i]) / high.Count;
        return high.Min(Radius) < low.Min(Radius) ? (highCentre, lowCentre) : (lowCentre, highCentre);
    }

    private static float AngleDeg(Vector3 a, Vector3 b)
    {
        var cos = Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f);
        return MathF.Acos(cos) * 180f / MathF.PI;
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
