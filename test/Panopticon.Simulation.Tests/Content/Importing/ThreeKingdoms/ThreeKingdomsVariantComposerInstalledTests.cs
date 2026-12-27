#nullable enable
using System;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Composes the installed wood spear unit. Checks composition and attachment wiring only; visual orientation of the
/// weapon is not asserted and is left to visual proof. Measurements are logged.
/// </summary>
public sealed class ThreeKingdomsVariantComposerInstalledTests
{
    private const string WoodSpearPath = @"variantmeshes\variantmeshdefinitions\unit_wood_spear_warriors.variantmeshdefinition";
    private const string UnitKey = "unit_wood_spear_warriors";
    private const string WeaponBoneName = "weapon_1";
    private const int Seed = 1;
    private const int Soldiers = 16;

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsVariantComposerInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    public void WoodSpearSoldierComposesAllPartsAndAttachesWeaponToNamedBone()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var diagnostics = new ExternalImportDiagnostics();

        var composed = ThreeKingdomsVariantComposer.Compose(context, WoodSpearPath, UnitKey, Seed, 0, diagnostics);

        _output.WriteLine(
            $"wood spear soldier 0, seed {Seed}: selected parts {composed.Parts.Count}, skinned {composed.SkinnedPartCount}, " +
            $"rigid {composed.RigidPartCount}, skeleton '{composed.Model.Skeleton.Name}' with {composed.Model.Skeleton.Bones.Count} bones, " +
            $"origin {composed.Model.SkeletonOrigin}.");
        foreach (var part in composed.Parts)
        {
            _output.WriteLine($"  part {part.SlotIdentity} | {part.ModelPath} | attach={part.EffectiveAttachPoint ?? "(none)"}");
        }

        foreach (var sub in composed.Model.SubObjects)
        {
            var mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
            var extent = mesh.BoundingBox.Max - mesh.BoundingBox.Min;
            _output.WriteLine(
                $"  sub {sub.FullName} | class {(mesh.IsSkinned ? "skinned" : "rigid")} | vertices {mesh.Vertices.Count} | " +
                $"bone {sub.ParentBoneIndex} '{composed.Model.Skeleton.Bones[sub.ParentBoneIndex].Name}' | " +
                $"bounds min {Format(mesh.BoundingBox.Min)} max {Format(mesh.BoundingBox.Max)} | longest axis {LongestAxis(extent)}");
        }

        foreach (var placed in composed.Attachments)
        {
            _output.WriteLine(
                $"  attachment {placed.SlotIdentity} | {placed.ModelPath} | bone {placed.BoneIndex} '{placed.BoneName}' | " +
                $"parts {placed.SubObjectCount} | vertices {placed.VertexCount} | " +
                $"bounds min {Format(placed.BoundsMin)} max {Format(placed.BoundsMax)} | " +
                $"longest axis {LongestAxis(placed.BoundsMax - placed.BoundsMin)}");
        }

        foreach (var diagnostic in composed.Diagnostics)
        {
            _output.WriteLine($"  diagnostic '{diagnostic.SourceFile}' {diagnostic.Location}: {diagnostic.Message}");
        }

        Assert.Equal(composed.Parts.Count, composed.SkinnedPartCount + composed.RigidPartCount);
        Assert.Equal(ImportedSkeletonOrigin.Referenced, composed.Model.SkeletonOrigin);
        Assert.True(composed.SkinnedPartCount > 0);
        Assert.Equal(1, composed.RigidPartCount);

        var attachment = Assert.Single(composed.Attachments);
        Assert.EndsWith("> weapon_1#1", attachment.SlotIdentity, StringComparison.Ordinal);
        Assert.Equal(WeaponBoneName, attachment.BoneName);
        var boneIndex = Array.FindIndex(
            composed.Model.Skeleton.Bones.ToArray(),
            bone => string.Equals(bone.Name, WeaponBoneName, StringComparison.OrdinalIgnoreCase));
        Assert.True(boneIndex >= 0);
        Assert.Equal(boneIndex, attachment.BoneIndex);

        var weaponSubs = composed.Model.SubObjects
            .Where(sub => sub.FullName.StartsWith(attachment.SlotIdentity + ".", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(attachment.SubObjectCount, weaponSubs.Count);
        Assert.All(weaponSubs, sub => Assert.Equal(boneIndex, sub.ParentBoneIndex));
        Assert.All(weaponSubs, sub => Assert.False(Assert.IsType<ImportedMesh>(sub.RenderObject).IsSkinned));
    }

    [ThreeKingdomsFact]
    public void WoodSpearWeaponIsAttachedForEverySoldier()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);

        for (var soldier = 0; soldier < Soldiers; soldier++)
        {
            var composed = ThreeKingdomsVariantComposer.Compose(context, WoodSpearPath, UnitKey, Seed, soldier);

            var attachment = Assert.Single(composed.Attachments);
            Assert.Equal(WeaponBoneName, attachment.BoneName);
            Assert.Equal(composed.Parts.Count, composed.SkinnedPartCount + composed.RigidPartCount);
        }
    }

    private static string Format(Vector3 value)
    {
        return $"({value.X:0.###}, {value.Y:0.###}, {value.Z:0.###})";
    }

    private static string LongestAxis(Vector3 extent)
    {
        if (extent.X >= extent.Y && extent.X >= extent.Z)
        {
            return $"X ({extent.X:0.###})";
        }

        return extent.Y >= extent.Z ? $"Y ({extent.Y:0.###})" : $"Z ({extent.Z:0.###})";
    }
}
