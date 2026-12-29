using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.Mathematics;
using Panopticon.Tests.Content.Importing.Shogun2;
using Panopticon.Tests.Data.Dds;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Synthetic checks for part slot grouping and equipment attachment. No install needed.</summary>
public sealed class EmpireSoldierComposerTests
{
    private const float Tolerance = 1e-5f;
    private const string SyntheticUnit = WarscapeSyntheticContent.EmpireUnitKey;
    private const string SyntheticFaction = "britain";
    private const int SyntheticSeed = 1;
    private const string SyntheticReferencePath = "animations/reference/tpose.anim";
    private const string SyntheticLod1Path = "unitmodels/euro_line_infantry_lod1.variant_weighted_mesh";
    private const string SyntheticTextureBase = "UnitModels/Textures/Euro_line_Infantry";
    private const uint Dxt1FourCc = 0x31545844;
    private const uint Dxt5FourCc = 0x35545844;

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
    public void AttachedBoundsAreTheItemsOwnBindBox()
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

        var localPositions = new[] { Vector3.Zero, new Vector3(0.5f, 0f, 0f), new Vector3(0f, 0.25f, 0f) };
        var item = new WarscapeEquipmentItem(
            "far_item",
            1,
            localPositions,
            [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            [0u, 1u, 2u],
            TestMaterial());
        var sourceWorld = Matrix4x4.CreateTranslation(-5f, -5f, -5f);
        var sourceWorlds = new List<Matrix4x4> { Matrix4x4.Identity, sourceWorld };

        var attached = WarscapeEquipmentAttachment.Attach(model, item, sourceWorlds);
        var attachedMesh = attached.SubObjects[2].RenderObject;
        var carried = attachedMesh.BoundingBox;

        Assert.Equal(3, attached.SubObjects.Count);

        var engineVertices = localPositions
            .Select(position => Shogun2AxisSystem.ToEnginePosition(Vector3.Transform(position, sourceWorld)))
            .ToArray();
        var expected = AxisAlignedBoundingBox.CreateFromPoints(engineVertices);
        Assert.True(Vector3.Distance(expected.Min, carried.Min) <= Tolerance, $"min {carried.Min} != {expected.Min}");
        Assert.True(Vector3.Distance(expected.Max, carried.Max) <= Tolerance, $"max {carried.Max} != {expected.Max}");

        var sphere = attachedMesh.BoundingSphere;
        Assert.True(Vector3.Distance(sphere.Center, expected.GetCenter()) <= Tolerance);
        Assert.True(Vector3.Distance(sphere.Center, carried.Max) <= sphere.Radius + Tolerance);
        Assert.True(Vector3.Distance(sphere.Center, carried.Min) <= sphere.Radius + Tolerance);
    }

    [Fact]
    public void FactionTintReachesTheComposedSoldierPartsAsAnEmbeddedTga()
    {
        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var plainDiagnostics = new ExternalImportDiagnostics();
            var plain = new EmpireSoldierComposer(fileSystem, plainDiagnostics).Compose(SyntheticUnit, 0, SyntheticSeed, includeWeapon: false);

            var tintedDiagnostics = new ExternalImportDiagnostics();
            var tinted = new EmpireSoldierComposer(fileSystem, tintedDiagnostics).Compose(SyntheticUnit, 0, SyntheticSeed, includeWeapon: false, faction: SyntheticFaction);

            Assert.Equal(plain.Model.SubObjects.Count, tinted.Model.SubObjects.Count);
            Assert.NotEmpty(tinted.Model.SubObjects);
            foreach (ImportedSubObject sub in plain.Model.SubObjects)
            {
                Assert.Equal(ImportedImageSourceKind.VirtualPath, BaseColour(sub).Kind);
            }

            foreach (ImportedSubObject sub in tinted.Model.SubObjects)
            {
                ImportedImageSource source = BaseColour(sub);
                Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, source.Kind);
                Assert.Equal("image/x-tga", source.MimeType);
            }

            Assert.DoesNotContain(tintedDiagnostics.Entries, entry => entry.Reason.StartsWith("faction_colour", StringComparison.Ordinal));
        }, SyntheticFactionContent());
    }

    /// <summary>The EMPIRE unit with a three-bone human reference, a weighted LOD1, a DXT1 diffuse, a full-weight DXT5 gloss, and one faction row.</summary>
    private static WarscapeSyntheticContent SyntheticFactionContent()
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Empire);
        content.AddBytes(SyntheticReferencePath, ThreeBoneReference());
        content.AddBytes(SyntheticLod1Path, WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Parts =
            [
                new WarscapeWeightedPartSpec
                {
                    Name = "body",
                    Vertices = [BlendedJoints(0u, 1u), BlendedJoints(1u, 2u), BlendedJoints(2u, 0u)],
                    Indices = [0u, 1u, 2u],
                },
            ],
        }));
        content.AddBytes(SyntheticTextureBase + "_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, Dxt1FourCc, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        content.AddBytes(SyntheticTextureBase + "_gloss_map.dds", Dxt5Dds(alpha: 255));
        content.AddRow(EmpireDbSchema.Factions, ("key", SyntheticFaction), ("uniform_colour_r", 200f), ("uniform_colour_g", 0f), ("uniform_colour_b", 0f));
        return content;
    }

    /// <summary>
    /// A vertex split evenly between two joints. Both influences are placed so they bind to the origin, which gives the
    /// skeleton fit zero spread: each joint's local position is the negated world of its bone in the reference pose.
    /// </summary>
    private static WarscapeWeightedVertexSpec BlendedJoints(uint first, uint second)
    {
        return new WarscapeWeightedVertexSpec
        {
            Influences =
            [
                new WarscapeWeightedInfluenceSpec(first, -SyntheticBoneWorld[first], Vector3.UnitZ, 0.5f),
                new WarscapeWeightedInfluenceSpec(second, -SyntheticBoneWorld[second], Vector3.UnitZ, 0.5f),
            ],
        };
    }

    /// <summary>World translation of each bone of <see cref="ThreeBoneReference"/> in its frame 0: root, spine, head.</summary>
    private static readonly Vector3[] SyntheticBoneWorld = [Vector3.Zero, new Vector3(0f, 1f, 0f), new Vector3(0f, 1.5f, 0f)];

    /// <summary>Root at the origin, spine at (0,1,0), head at (0,0.5,0) from the spine. Frame 0 is the reference pose.</summary>
    private static byte[] ThreeBoneReference()
    {
        var identity = Quaternion.Identity;
        var frame = new (Vector3 Translation, Quaternion Rotation)[]
        {
            (Vector3.Zero, identity),
            (new Vector3(0f, 1f, 0f), identity),
            (new Vector3(0f, 0.5f, 0f), identity),
        };
        return SyntheticAnimBuilder.Build(
            new[] { ("root", -1), ("spine", 0), ("head", 1) },
            new IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>[] { frame });
    }

    /// <summary>A 4x4 DXT5 with both alpha endpoints at <paramref name="alpha"/>, so every texel carries that alpha.</summary>
    private static byte[] Dxt5Dds(byte alpha)
    {
        var payload = SyntheticDdsBuilder.BuildPayload(4, 4, 16);
        payload[0] = alpha;
        payload[1] = alpha;
        return SyntheticDdsBuilder.Build(4, 4, Dxt5FourCc, payload);
    }

    private static ImportedImageSource BaseColour(ImportedSubObject sub)
    {
        var mesh = Assert.IsType<ImportedMesh>(sub.RenderObject);
        return mesh.Materials.Single().PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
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
