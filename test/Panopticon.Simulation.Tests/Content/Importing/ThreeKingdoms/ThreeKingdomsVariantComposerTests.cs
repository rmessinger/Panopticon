#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>Synthetic composition rules for <see cref="ThreeKingdomsVariantComposer"/>. Install-free.</summary>
public sealed class ThreeKingdomsVariantComposerTests
{
    private const string Root = "variantmeshes/variantmeshdefinitions/unit_test.variantmeshdefinition";
    private const string BodySource = "variantmeshes/variantmeshdefinitions/set_skin.variantmeshdefinition";
    private const string WeaponSource = "variantmeshes/variantmeshdefinitions/set_melee.variantmeshdefinition";
    private const string MiscSource = "variantmeshes/variantmeshdefinitions/misc.variantmeshdefinition";

    private static readonly Vector3[] BodyPositions =
    {
        new(0, 0, 0), new(1, 0, 0), new(0, 2, 0),
    };

    private static readonly Vector3[] HelmetPositions =
    {
        new(0, 1, 5), new(2, 1, 5), new(0, 3, 6), new(2, 3, 6),
    };

    private static readonly Vector3[] SpearPositions =
    {
        new(-0.5f, 0, 0), new(0.5f, 0, 0), new(0, 4, 0),
    };

    [Fact]
    public void ComposesSharedSkeletonPartsAndKeepsGeometryAndMaterials()
    {
        var skeleton = Skeleton("male01");
        var bodyMaterial = Material("body");
        var helmetMaterial = Material("helmet");
        var body = SkinnedModel("body.wsmodel", skeleton, Sub("body", 0, BodyPositions, bodyMaterial, skinned: true));
        var helmet = SkinnedModel("helmet.wsmodel", skeleton, Sub("helmet", 0, HelmetPositions, helmetMaterial, skinned: true));

        var result = Assemble(
            Part("body.wsmodel", BodySource, "body#1", null), body,
            Part("helmet.wsmodel", BodySource, "helmet#1", null), helmet);

        Assert.Equal(ImportedSkeletonOrigin.Referenced, result.Model.SkeletonOrigin);
        Assert.Same(skeleton, result.Model.Skeleton);
        Assert.Equal(2, result.SkinnedPartCount);
        Assert.Equal(0, result.RigidPartCount);
        Assert.Empty(result.Attachments);
        Assert.Equal(2, result.Model.SubObjects.Count);

        ImportedSubObject helmetSub = result.Model.SubObjects[1];
        Assert.Equal("helmet#1.helmet.0.part", helmetSub.FullName);
        var helmetMesh = Assert.IsType<ImportedMesh>(helmetSub.RenderObject);
        Assert.Equal(HelmetPositions, helmetMesh.Vertices.Select(v => v.Position).ToArray());
        Assert.Same(helmetMaterial, helmetMesh.Materials.Single());
        Assert.True(helmetMesh.IsSkinned);

        var bodyMesh = Assert.IsType<ImportedMesh>(result.Model.SubObjects[0].RenderObject);
        Assert.Same(bodyMaterial, bodyMesh.Materials.Single());
        Assert.Equal(BodyPositions, bodyMesh.Vertices.Select(v => v.Position).ToArray());
    }

    [Fact]
    public void SkinnedPartWithMismatchedBoneNameFailsNamingFileAndSlot()
    {
        var body = SkinnedModel("body.wsmodel", Skeleton("male01"), Sub("body", 0, BodyPositions, Material("body"), skinned: true));
        var otherSkeleton = Skeleton("male01", renamedBone: (3, "spine_9"));
        var helmet = SkinnedModel("helmet.wsmodel", otherSkeleton, Sub("helmet", 0, HelmetPositions, Material("helmet"), skinned: true));

        var error = Assert.Throws<InvalidDataException>(() => Assemble(
            Part("body.wsmodel", BodySource, "body#1", null), body,
            Part("helmet.wsmodel", BodySource, "helmet#1", null), helmet));

        Assert.Contains(BodySource, error.Message, StringComparison.Ordinal);
        Assert.Contains("helmet#1", error.Message, StringComparison.Ordinal);
        Assert.Contains("bone 3", error.Message, StringComparison.Ordinal);
        Assert.Contains("spine_9", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SkinnedPartWithMismatchedParentFailsNamingFileAndSlot()
    {
        var body = SkinnedModel("body.wsmodel", Skeleton("male01"), Sub("body", 0, BodyPositions, Material("body"), skinned: true));
        var otherSkeleton = Skeleton("male01", reparentedBone: (3, 0));
        var helmet = SkinnedModel("helmet.wsmodel", otherSkeleton, Sub("helmet", 0, HelmetPositions, Material("helmet"), skinned: true));

        var error = Assert.Throws<InvalidDataException>(() => Assemble(
            Part("body.wsmodel", BodySource, "body#1", null), body,
            Part("helmet.wsmodel", BodySource, "helmet#1", null), helmet));

        Assert.Contains("helmet#1", error.Message, StringComparison.Ordinal);
        Assert.Contains("parent 0", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RigidWeaponBindsToNamedBoneNotToItsIndexOrPosition()
    {
        var skeleton = Skeleton("male01");
        var body = SkinnedModel("body.wsmodel", skeleton, Sub("body", 0, BodyPositions, Material("body"), skinned: true));
        var spear = RigidModel("spear.wsmodel", Sub("spear", 0, SpearPositions, Material("spear"), skinned: false));

        var result = Assemble(
            Part("body.wsmodel", BodySource, "body#1", null), body,
            Part("spear.wsmodel", WeaponSource, "weapon_1#1", "weapon_1"), spear);

        ImportedSubObject spearSub = result.Model.SubObjects[1];
        Assert.Equal(2, spearSub.ParentBoneIndex);
        Assert.Equal("weapon_1", skeleton.Bones[spearSub.ParentBoneIndex].Name);
        Assert.Equal(ImportedSkeletonOrigin.Referenced, result.Model.SkeletonOrigin);
        Assert.Equal(1, result.RigidPartCount);

        var attachment = Assert.Single(result.Attachments);
        Assert.Equal(WeaponSource, attachment.SourceFile);
        Assert.Equal("weapon_1#1", attachment.SlotIdentity);
        Assert.Equal("weapon_1", attachment.AttachPoint);
        Assert.Equal(2, attachment.BoneIndex);
        Assert.Equal("weapon_1", attachment.BoneName);
        Assert.Equal(SpearPositions.Length, attachment.VertexCount);
        Assert.Equal(new Vector3(-0.5f, 0, 0), attachment.BoundsMin);
        Assert.Equal(new Vector3(0.5f, 4, 0), attachment.BoundsMax);

        var spearMesh = Assert.IsType<ImportedMesh>(spearSub.RenderObject);
        Assert.Equal(SpearPositions, spearMesh.Vertices.Select(v => v.Position).ToArray());
    }

    [Fact]
    public void MissingNamedBoneFailsNamingFileAndSlot()
    {
        var body = SkinnedModel("body.wsmodel", Skeleton("male01"), Sub("body", 0, BodyPositions, Material("body"), skinned: true));
        var spear = RigidModel("spear.wsmodel", Sub("spear", 0, SpearPositions, Material("spear"), skinned: false));

        var error = Assert.Throws<InvalidDataException>(() => Assemble(
            Part("body.wsmodel", BodySource, "body#1", null), body,
            Part("spear.wsmodel", WeaponSource, "weapon_1#1", "weapon_9"), spear));

        Assert.Contains(WeaponSource, error.Message, StringComparison.Ordinal);
        Assert.Contains("weapon_1#1", error.Message, StringComparison.Ordinal);
        Assert.Contains("'weapon_9'", error.Message, StringComparison.Ordinal);
        Assert.Contains("male01", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RigidAttachWithoutAnySkinnedSkeletonFails()
    {
        var spear = RigidModel("spear.wsmodel", Sub("spear", 0, SpearPositions, Material("spear"), skinned: false));

        var error = Assert.Throws<InvalidDataException>(() => Assemble(
            Part("spear.wsmodel", WeaponSource, "weapon_1#1", "weapon_1"), spear));

        Assert.Contains(WeaponSource, error.Message, StringComparison.Ordinal);
        Assert.Contains("weapon_1#1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SkinnedPartWithAttachPointFailsNamingFileAndSlot()
    {
        var body = SkinnedModel("body.wsmodel", Skeleton("male01"), Sub("body", 0, BodyPositions, Material("body"), skinned: true));

        var error = Assert.Throws<InvalidDataException>(() => Assemble(
            Part("body.wsmodel", BodySource, "body#1", "root"), body));

        Assert.Contains(BodySource, error.Message, StringComparison.Ordinal);
        Assert.Contains("body#1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnattachedRigidPartStaysOnRootBoneAndIsReported()
    {
        var body = SkinnedModel("body.wsmodel", Skeleton("male01"), Sub("body", 0, BodyPositions, Material("body"), skinned: true));
        var misc = RigidModel("misc.wsmodel", Sub("misc", 0, SpearPositions, Material("misc"), skinned: false));

        var result = Assemble(
            Part("body.wsmodel", BodySource, "body#1", null), body,
            Part("misc.wsmodel", MiscSource, "misc#1", null), misc);

        Assert.Equal(0, result.Model.SubObjects[1].ParentBoneIndex);
        Assert.Empty(result.Attachments);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.SourceFile == MiscSource
                && diagnostic.Location == "misc#1"
                && diagnostic.Message.Contains("no attach point", StringComparison.Ordinal));
    }

    [Fact]
    public void RigidOnlyCompositionUsesDefaultSkeleton()
    {
        var spear = RigidModel("spear.wsmodel", Sub("spear", 0, SpearPositions, Material("spear"), skinned: false));

        var result = Assemble(Part("spear.wsmodel", MiscSource, "misc#1", null), spear);

        Assert.Equal(ImportedSkeletonOrigin.Default, result.Model.SkeletonOrigin);
        Assert.Single(result.Model.Skeleton.Bones);
        Assert.Equal(1, result.RigidPartCount);
        Assert.Equal(0, result.SkinnedPartCount);
    }

    [Fact]
    public void SelectorDiagnosticsArePreservedBeforeComposerDiagnostics()
    {
        var selectorDiagnostic = new ThreeKingdomsVariantSelector.Diagnostic(BodySource, "root", "mask0='x' is not interpreted.");
        var misc = RigidModel("misc.wsmodel", Sub("misc", 0, SpearPositions, Material("misc"), skinned: false));

        var result = ThreeKingdomsVariantComposer.Assemble(
            Root,
            new[] { selectorDiagnostic },
            new[] { (Part("misc.wsmodel", MiscSource, "misc#1", null), misc) });

        Assert.Equal(selectorDiagnostic, result.Diagnostics[0]);
        Assert.True(result.Diagnostics.Count > 1);
    }

    [Fact]
    public void EmptySelectionFails()
    {
        Assert.Throws<InvalidDataException>(() => ThreeKingdomsVariantComposer.Assemble(
            Root,
            Array.Empty<ThreeKingdomsVariantSelector.Diagnostic>(),
            Array.Empty<(ThreeKingdomsVariantSelector.Part, ImportedModel)>()));
    }

    [Fact]
    public void PartWhoseMeshesWereAllOmittedDoesNotFailComposition()
    {
        // The importer returns a model with zero sub-objects when every mesh of a part is omitted (for example a mane
        // whose matgroup target is missing). The composition must still succeed and keep the other parts.
        var skeleton = Skeleton("horse01_3k");
        var body = SkinnedModel("body.wsmodel", skeleton, Sub("body", 0, BodyPositions, Material("body"), skinned: true));
        var omittedMane = new ImportedModel(
            "mane.wsmodel",
            skeleton,
            Array.Empty<ImportedSubObject>(),
            ImportedSkeletonOrigin.Referenced);
        var omittedRigid = new ImportedModel(
            "rigid_omitted.wsmodel",
            CreateDefaultSkeletonForTest(),
            Array.Empty<ImportedSubObject>(),
            ImportedSkeletonOrigin.Default);

        var result = Assemble(
            Part("body.wsmodel", BodySource, "body#1", null), body,
            Part("mane.wsmodel", BodySource, "mane#1", null), omittedMane,
            Part("rigid_omitted.wsmodel", MiscSource, "rigid#1", null), omittedRigid);

        Assert.Equal(3, result.Parts.Count);
        Assert.Equal(2, result.SkinnedPartCount);
        Assert.Equal(1, result.RigidPartCount);
        Assert.Single(result.Model.SubObjects);
        Assert.StartsWith("body#1.", result.Model.SubObjects[0].FullName, StringComparison.Ordinal);
    }

    [Fact]
    public void CompositionOfOnlyOmittedPartsSucceedsWithNoSubObjects()
    {
        var omittedMane = new ImportedModel(
            "mane.wsmodel",
            Skeleton("horse01_3k"),
            Array.Empty<ImportedSubObject>(),
            ImportedSkeletonOrigin.Referenced);

        var result = Assemble(Part("mane.wsmodel", BodySource, "mane#1", null), omittedMane);

        Assert.Empty(result.Model.SubObjects);
        Assert.Equal(1, result.SkinnedPartCount);
    }

    private static ImportedSkeleton CreateDefaultSkeletonForTest()
    {
        return new ImportedSkeleton(
            "[Default]",
            new[] { new ImportedBone(string.Empty, parentIndex: -1, Vector3.Zero, Quaternion.Identity) });
    }

    private static ThreeKingdomsComposedVariant Assemble(params object[] pairs)
    {
        var parts = new List<(ThreeKingdomsVariantSelector.Part Part, ImportedModel Model)>();
        for (var i = 0; i < pairs.Length; i += 2)
        {
            parts.Add(((ThreeKingdomsVariantSelector.Part)pairs[i], (ImportedModel)pairs[i + 1]));
        }

        return ThreeKingdomsVariantComposer.Assemble(Root, Array.Empty<ThreeKingdomsVariantSelector.Diagnostic>(), parts);
    }

    private static ThreeKingdomsVariantSelector.Part Part(string modelPath, string source, string slot, string? attach)
    {
        return new ThreeKingdomsVariantSelector.Part(modelPath, source, slot, attach);
    }

    /// <summary>Skeleton with bones animroot, root, weapon_1, spine_0 (index 3), and neck_0 under spine_0.</summary>
    private static ImportedSkeleton Skeleton(
        string name,
        (int Index, string Name)? renamedBone = null,
        (int Index, int Parent)? reparentedBone = null)
    {
        var bones = new (string Name, int Parent)[]
        {
            ("animroot", -1),
            ("root", 0),
            ("weapon_1", 1),
            ("spine_0", 1),
            ("neck_0", 3),
        };
        if (renamedBone is { } rename)
        {
            bones[rename.Index].Name = rename.Name;
        }

        if (reparentedBone is { } reparent)
        {
            bones[reparent.Index].Parent = reparent.Parent;
        }

        return new ImportedSkeleton(
            name,
            bones.Select(b => new ImportedBone(b.Name, b.Parent, Vector3.Zero, Quaternion.Identity)).ToArray());
    }

    private static ImportedModel SkinnedModel(string name, ImportedSkeleton skeleton, ImportedSubObject sub)
    {
        return new ImportedModel(name, skeleton, new[] { sub }, ImportedSkeletonOrigin.Referenced);
    }

    private static ImportedModel RigidModel(string name, ImportedSubObject sub)
    {
        return new ImportedModel(
            name,
            new ImportedSkeleton("[Default]", new[] { new ImportedBone(string.Empty, -1, Vector3.Zero, Quaternion.Identity) }),
            new[] { sub },
            ImportedSkeletonOrigin.Default);
    }

    private static ImportedSubObject Sub(string displayName, int bone, Vector3[] positions, ImportedMaterial material, bool skinned)
    {
        var vertices = positions
            .Select(p => skinned
                ? new ImportedVertex(p, Vector3.UnitY, boneIndex0: (uint)bone, boneWeight0: 1.0f)
                : new ImportedVertex(p, Vector3.UnitY))
            .ToArray();
        var box = AxisAlignedBoundingBox.CreateFromPoints(positions);
        var center = (box.Min + box.Max) / 2.0f;
        var mesh = new ImportedMesh(
            vertices,
            new ushort[] { 0, 1, 2 },
            box,
            new BoundingSphere(center, Vector3.Distance(center, box.Max)),
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: skinned,
            materials: new[] { material },
            meshParts: new[]
            {
                new ImportedMeshPart(
                    new Vector2[positions.Length],
                    null,
                    startIndex: 0,
                    indexCount: 3,
                    blendEnabled: false,
                    materialIndex: 0),
            });

        return new ImportedSubObject($"{displayName}.0.part", displayName, bone, mesh);
    }

    private static ImportedMaterial Material(string name)
    {
        return new ImportedMaterial(
            "Synthetic",
            ImportedCullMode.Back,
            depthWriteEnabled: true,
            depthComparison: ImportedDepthComparison.LessEqual,
            blendEnabled: false,
            sourceBlendFactor: ImportedBlendFactor.One,
            destinationColorBlendFactor: ImportedBlendFactor.Zero,
            destinationAlphaBlendFactor: ImportedBlendFactor.Zero,
            fixedFunctionShading: null,
            properties: new[] { ImportedMaterialProperty.FromTextureName("Name", name) });
    }
}
