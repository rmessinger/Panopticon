using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Synthetic checks for part slot grouping and equipment attachment. No install needed.</summary>
public sealed class EmpireSoldierComposerTests
{
    private const float Tolerance = 1e-5f;

    [Fact]
    public void PartNamesGroupIntoSlotsByTrailingDigitsIgnoringCase()
    {
        var names = new List<string>
        {
            "Euro_Expat_Infantry_arms01",
            "euro_expat_infantry_ARMS02",
            "euro_hands",
            "head_nohair01",
            "Head_NoHair",
            "head_nohair04",
        };

        var groups = WarscapePartSlots.Group(names);

        Assert.Equal(3, groups.Count);
        Assert.Equal("euro_expat_infantry_arms", groups[0].Slot);
        Assert.Equal(new[] { 0, 1 }, groups[0].Members);
        Assert.Equal("euro_hands", groups[1].Slot);
        Assert.Equal(new[] { 2 }, groups[1].Members);
        Assert.Equal("head_nohair", groups[2].Slot);
        Assert.Equal(new[] { 3, 4, 5 }, groups[2].Members);
    }

    [Fact]
    public void AllDigitNameKeepsItsDigitsAsItsSlot()
    {
        Assert.Equal("123", WarscapePartSlots.SlotOf("123"));
        Assert.Equal("body", WarscapePartSlots.SlotOf("Body07"));
    }

    [Fact]
    public void AttachmentLandsTheVertexOnTheBoneWithWeightOne()
    {
        var skeleton = new ImportedSkeleton(
            "synthetic",
            [
                new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity),
                new ImportedBone("Weapon1", 0, Vector3.Zero, Quaternion.Identity),
            ]);
        var body = new ImportedSubObject("body", "body", 0, TriangleMesh(skinned: false));
        var model = new ImportedModel("synthetic model", skeleton, [body], ImportedSkeletonOrigin.Referenced);

        // Row-vector convention: source point p maps to p * world. Rotation 90 degrees about Z, then translate (1, 2, 3).
        var world = Matrix4x4.CreateRotationZ(MathF.PI / 2f) * Matrix4x4.CreateTranslation(1f, 2f, 3f);
        var sourceWorlds = new List<Matrix4x4> { Matrix4x4.Identity, world };
        var item = new WarscapeEquipmentItem(
            "synthetic_item",
            1,
            [new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f)],
            [new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f)],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0u, 1u, 2u],
            TestMaterial());

        var attached = WarscapeEquipmentAttachment.Attach(model, item, sourceWorlds);

        Assert.Equal(2, attached.SubObjects.Count);
        Assert.Same(body, attached.SubObjects[0]);
        Assert.Same(model.SubObjects[0].RenderObject, attached.SubObjects[0].RenderObject);
        Assert.Equal(model.Name, attached.Name);

        var mesh = Assert.IsType<ImportedMesh>(attached.SubObjects[1].RenderObject);
        Assert.True(mesh.IsSkinned);
        var first = mesh.Vertices[0];

        // Source (1,0,0) -> rotated (0,1,0) -> translated (1,3,3) -> engine (z, -x, y) = (3, -1, 3).
        AssertNear(new Vector3(3f, -1f, 3f), first.Position);
        Assert.Equal(1u, first.BoneIndex0);
        Assert.Equal(1f, first.BoneWeight0);
        Assert.Equal(0f, first.BoneWeight1);

        // Normal (0,0,1): rotation keeps it, translation does not apply, engine (z, -x, y) = (1, 0, 0).
        AssertNear(new Vector3(1f, 0f, 0f), mesh.Vertices[2].Normal);
    }

    [Fact]
    public void AttachmentCarriesTangentAndBinormalThroughTheBoneWorldAndNormalizes()
    {
        var skeleton = new ImportedSkeleton(
            "synthetic",
            [
                new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity),
                new ImportedBone("Weapon1", 0, Vector3.Zero, Quaternion.Identity),
            ]);
        var model = new ImportedModel("synthetic model", skeleton, [], ImportedSkeletonOrigin.Referenced);

        // Rotation 90 degrees about Z plus a translation that must not touch the directions.
        var world = Matrix4x4.CreateRotationZ(MathF.PI / 2f) * Matrix4x4.CreateTranslation(1f, 2f, 3f);
        var item = new WarscapeEquipmentItem(
            "framed_item",
            1,
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0u, 1u, 2u],
            TestMaterial(),
            Tangents: [new Vector3(2f, 0f, 0f), Vector3.UnitX, Vector3.UnitX],
            Binormals: [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY]);

        var attached = WarscapeEquipmentAttachment.Attach(model, item, [Matrix4x4.Identity, world]);

        var mesh = Assert.IsType<ImportedMesh>(attached.SubObjects[0].RenderObject);
        // Tangent (2,0,0) -> rotated (0,2,0) -> normalized (0,1,0) -> engine (z, -x, y) = (0,0,1).
        AssertNear(new Vector3(0f, 0f, 1f), mesh.Vertices[0].Tangent!.Value);
        // Binormal (0,1,0) -> rotated (-1,0,0) -> engine (0,1,0).
        AssertNear(new Vector3(0f, 1f, 0f), mesh.Vertices[0].Binormal!.Value);
        // Unscaled (1,0,0) -> rotated (0,1,0) -> engine (0,0,1): the same direction, without the length of the first.
        AssertNear(new Vector3(0f, 0f, 1f), mesh.Vertices[1].Tangent!.Value);
    }

    [Fact]
    public void AttachmentWithoutStoredTangentsGivesNoTangentFrame()
    {
        var skeleton = new ImportedSkeleton(
            "synthetic",
            [
                new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity),
                new ImportedBone("Weapon1", 0, Vector3.Zero, Quaternion.Identity),
            ]);
        var model = new ImportedModel("synthetic model", skeleton, [], ImportedSkeletonOrigin.Referenced);
        var item = new WarscapeEquipmentItem(
            "untangented_item",
            1,
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0u, 1u, 2u],
            TestMaterial());

        var attached = WarscapeEquipmentAttachment.Attach(model, item, [Matrix4x4.Identity, Matrix4x4.Identity]);

        var mesh = Assert.IsType<ImportedMesh>(attached.SubObjects[0].RenderObject);
        Assert.All(mesh.Vertices, vertex => Assert.Null(vertex.Tangent));
        Assert.All(mesh.Vertices, vertex => Assert.Null(vertex.Binormal));
    }

    [Fact]
    public void AttachmentRejectsABoneOutsideTheReference()
    {
        var skeleton = new ImportedSkeleton(
            "synthetic",
            [new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity)]);
        var model = new ImportedModel("synthetic model", skeleton, [], ImportedSkeletonOrigin.Referenced);
        var item = new WarscapeEquipmentItem(
            "out_of_range",
            5,
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0u, 1u, 2u],
            TestMaterial());

        var sourceWorlds = new List<Matrix4x4> { Matrix4x4.Identity, Matrix4x4.Identity };

        var exception = Assert.Throws<InvalidDataException>(() => WarscapeEquipmentAttachment.Attach(model, item, sourceWorlds));
        Assert.Contains("bone 5", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AttachedBoundsContainEveryExistingSubObjectBox()
    {
        var skeleton = new ImportedSkeleton(
            "synthetic",
            [
                new ImportedBone("Root", -1, Vector3.Zero, Quaternion.Identity),
                new ImportedBone("Weapon1", 0, Vector3.Zero, Quaternion.Identity),
            ]);
        var body = new ImportedSubObject("body", "body", 0, TriangleMesh(skinned: false));
        var head = new ImportedSubObject("head", "head", 0, TriangleMesh(skinned: true));
        var model = new ImportedModel("synthetic model", skeleton, [body, head], ImportedSkeletonOrigin.Referenced);

        // The item sits at the origin, away from the body boxes: the bind box alone would not enclose the body.
        var item = new WarscapeEquipmentItem(
            "far_item",
            1,
            [Vector3.Zero, new Vector3(0.5f, 0f, 0f), new Vector3(0f, 0.25f, 0f)],
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0u, 1u, 2u],
            TestMaterial());
        var sourceWorlds = new List<Matrix4x4> { Matrix4x4.Identity, Matrix4x4.CreateTranslation(-5f, -5f, -5f) };

        var attached = WarscapeEquipmentAttachment.Attach(model, item, sourceWorlds);
        var carried = attached.SubObjects[2].RenderObject.BoundingBox;

        Assert.Equal(3, attached.SubObjects.Count);
        foreach (ImportedSubObject existing in model.SubObjects)
        {
            var box = existing.RenderObject.BoundingBox;
            Assert.True(Vector3.Min(carried.Min, box.Min) == carried.Min, $"{existing.DisplayName} min outside the attached bound");
            Assert.True(Vector3.Max(carried.Max, box.Max) == carried.Max, $"{existing.DisplayName} max outside the attached bound");
        }

        var sphere = attached.SubObjects[2].RenderObject.BoundingSphere;
        Assert.True(Vector3.Distance(sphere.Center, carried.Max) <= sphere.Radius + Tolerance);
        Assert.True(Vector3.Distance(sphere.Center, carried.Min) <= sphere.Radius + Tolerance);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.True(
            Vector3.Distance(expected, actual) <= Tolerance,
            $"expected {expected}, actual {actual}");
    }

    private static ImportedMaterial TestMaterial()
    {
        var pbr = new ImportedPbrMetallicRoughness(
            baseColorTexture: null,
            metallicFactor: 0.0f,
            roughnessFactor: 1.0f,
            alphaMode: ImportedAlphaMode.Opaque,
            alphaCutoff: 0.5f);
        return ImportedMaterial.CreatePbrMetallicRoughness(pbr, new List<ImportedMaterialProperty>());
    }

    private static ImportedMesh TriangleMesh(bool skinned)
    {
        var vertices = new[]
        {
            new ImportedVertex(Vector3.Zero, Vector3.UnitZ),
            new ImportedVertex(Vector3.UnitX, Vector3.UnitZ),
            new ImportedVertex(Vector3.UnitY, Vector3.UnitZ),
        };
        var positions = vertices.Select(vertex => vertex.Position).ToArray();
        var box = AxisAlignedBoundingBox.CreateFromPoints(positions);
        var center = (box.Min + box.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, box.Max));
        var meshPart = new ImportedMeshPart(
            new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY },
            textureCoordinates1: null,
            startIndex: 0,
            indexCount: 3,
            blendEnabled: false,
            materialIndex: 0);
        return new ImportedMesh(
            vertices,
            new ushort[] { 0, 1, 2 },
            box,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: skinned,
            materials: [TestMaterial()],
            meshParts: [meshPart]);
    }
}
