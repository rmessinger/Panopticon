#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free attachment import and attach-node tests over wholly
/// synthetic in-memory fixtures; no installed game file participates.
/// Coverage: the attachment import at bind scale 1 (no calibration and no
/// unit scale on any bone) beside the unit import that keeps
/// unitScale*LegendsToEngineScale exactly once, proven by composing the same
/// raw geometry through both root binds; the classified
/// attachment_model_missing and attachment_texture_missing outcomes without
/// substitution; and the attach-node resolver returning the preorder bone
/// index with K = the Y-reflected R(stored quaternion), identity for identity
/// stored q and the reflected axis permutation for (-0.5, -0.5, -0.5, 0.5),
/// with the missing node diagnosed and never substituted.
/// </summary>
public sealed class RiseOfLegendsAttachmentImportTests
{
    private const string ModelPath = "art/units/vinci/Imp_Musk_musket_LOD_0.BH3";
    private const string DiffusePath = "art/units/Vinci/Imp_Musk_musket_diffuse_128.tga";
    private const string AmmoName = "Imp_Musk_Musket_LOD_0";
    private const string UnitKey = "SYNTH-UNIT";

    // Hand-written literal of RiseOfLegendsModelImporter.LegendsToEngineScale, so a changed
    // constant fails these tests instead of silently passing.
    private const float Calibration = 0.012571f;

    private static readonly Vector3[] RawPositions =
    {
        new(-12.5f, 1.5f, 3.25f),
        new(13.75f, -2.5f, -4.5f),
        new(4.25f, 6.5f, -8.5f),
        new(-3.5f, -7.25f, 9.5f),
    };

    private static readonly Quaternion StoredIdentity = new(0f, 0f, 0f, 1f);
    private static readonly Quaternion StoredPermutation = new(-0.5f, -0.5f, -0.5f, 0.5f);

    // Hand-written expected axis mapping of the (-0.5, -0.5, -0.5, 0.5) rotation converted
    // through RiseOfLegendsCoordinates: rows [0,0,1],[-1,0,0],[0,-1,0], so (x, y, z) maps to
    // (-y, -z, x).
    private static readonly Vector3[] PermutedAxes =
    {
        new(0f, 0f, 1f),
        new(-1f, 0f, 0f),
        new(0f, -1f, 0f),
    };

    [Fact]
    public void AttachmentImport_UsesBindScaleOne_WhileTheUnitKeepsUnitScaleTimesCalibration()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, MusketModelBytes());
        var importer = new RiseOfLegendsModelImporter();

        var attachment = importer.ImportAttachment(AttachmentBinding([]), new AssetImportContext(fileSystem, null));
        Assert.NotNull(attachment);

        // The attachment composes under a unit bone that already carries the unit factor, so no
        // bone may carry any scale beyond the stored per-bone values.
        Assert.Equal(AmmoName, attachment!.Skeleton.Name);
        var attachmentRoot = Assert.Single(attachment.Skeleton.Bones);
        Assert.Equal("Dummy01", attachmentRoot.Name);
        Assert.Equal(1f, attachmentRoot.BindScale);
        // The stored root translation (2, -1, 3) crosses the Y-reflection boundary at import.
        Assert.Equal(ExpectedRootBindTranslation, attachmentRoot.BindTranslation);
        Assert.Equal(Quaternion.Inverse(StoredIdentity), attachmentRoot.BindRotation);

        var unit = importer.ImportUnit(UnitBinding(1.15f, []), new AssetImportContext(fileSystem, null));
        Assert.NotNull(unit);
        var unitRoot = Assert.Single(unit!.Skeleton.Bones);
        Assert.Equal(1.15f * Calibration, unitRoot.BindScale);

        // Composed world size: the attachment's raw geometry placed under the unit root spans
        // raw span * unit factor, exactly the unit's own composed span of the same geometry.
        var rawSpan = 13.75f - (-12.5f);
        var attachmentSpan = WorldSpan(attachment.Skeleton.Bones[0], RawPositions);
        var unitSpan = WorldSpan(unit.Skeleton.Bones[0], RawPositions);
        Assert.Equal(rawSpan * (1.15f * Calibration), unitSpan, 4f);
        Assert.Equal(attachmentSpan * (1.15f * Calibration), unitSpan, 4f);
    }

    [Fact]
    public void AttachmentImport_BindsTheSimple0DiffuseTexture()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, MusketModelBytes());
        fileSystem.AddFile(DiffusePath, SyntheticRiseOfLegendsDds.UncompressedArgb32(2, 1, [(255, 0, 0, 255), (0, 255, 0, 255)]));

        var attachment = new RiseOfLegendsModelImporter().ImportAttachment(
            AttachmentBinding([new RiseOfLegendsUnitTexture("diffusemap", DiffusePath)]),
            new AssetImportContext(fileSystem, null));

        Assert.NotNull(attachment);
        var mesh = Assert.IsType<ImportedMesh>(attachment!.SubObjects[0].RenderObject);
        var material = Assert.Single(mesh.Materials);
        Assert.NotNull(material.PbrMetallicRoughness!.BaseColorTexture);
    }

    [Fact]
    public void MissingAttachmentModel_DiagnosesAttachmentModelMissing_AndReturnsNoSubstitute()
    {
        var fileSystem = new MemoryFileSystem();
        var diagnostics = new ExternalImportDiagnostics();

        Assert.Null(new RiseOfLegendsModelImporter(diagnostics).ImportAttachment(
            AttachmentBinding([]), new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.AttachmentModelMissingReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(AmmoName, entry.UnitKey);
    }

    [Fact]
    public void MissingAttachmentTexture_DiagnosesAttachmentTextureMissing_AndDropsOnlyTheMap()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, MusketModelBytes());
        var diagnostics = new ExternalImportDiagnostics();

        var attachment = new RiseOfLegendsModelImporter(diagnostics).ImportAttachment(
            AttachmentBinding([new RiseOfLegendsUnitTexture("diffusemap", DiffusePath)]),
            new AssetImportContext(fileSystem, null));

        Assert.NotNull(attachment);
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.AttachmentTextureMissingReason, entry.Reason);
        Assert.Equal(DiffusePath, entry.Path);
    }

    [Fact]
    public void AttachNode_IdentityStoredQuaternion_ReturnsIdentityK()
    {
        var bones = ReadBones(MusketModelBytes());

        var node = RiseOfLegendsAttachNodeResolver.Resolve(bones, "Dummy01");

        Assert.NotNull(node);
        Assert.Equal(0, node!.BoneIndex);
        Assert.Equal(StoredIdentity, node.Rotation);
    }

    [Fact]
    public void AttachNode_RootParentedStoredQuaternion_ReturnsTheAxisPermutation()
    {
        var bones = ReadBones(GripModelBytes());

        var node = RiseOfLegendsAttachNodeResolver.Resolve(bones, "GRIP0 $$$");

        Assert.NotNull(node);
        Assert.Equal(1, node!.BoneIndex);
        // The stored permutation crosses the Y-reflection boundary: (0.5, -0.5, 0.5, 0.5).
        Assert.Equal(new Quaternion(0.5f, -0.5f, 0.5f, 0.5f), node.Rotation);
        for (var axis = 0; axis < 3; axis++)
        {
            var basis = new Vector3(axis == 0 ? 1f : 0f, axis == 1 ? 1f : 0f, axis == 2 ? 1f : 0f);
            Assert.Equal(PermutedAxes[axis], Vector3.Transform(basis, Matrix4x4.CreateFromQuaternion(node.Rotation)));
        }
    }

    [Fact]
    public void AttachNode_ComposedPlacement_EqualsTheYReflectionOfTheRawComposition()
    {
        // The placement rule composes K x posed node x unit world with zero offset. With the
        // unit world identity and the posed node at bind, the engine-space composition of the
        // converted K (the Y-reflected stored quaternion) and the converted node bind must equal
        // the Y reflection of the raw composition of the raw stored K and the raw node bind, so
        // the boundary is crossed exactly once per factor and nowhere downstream.
        var bones = ReadBones(GripModelBytes());
        var node = RiseOfLegendsAttachNodeResolver.Resolve(bones, "GRIP0 $$$");
        Assert.NotNull(node);

        var kEngine = Matrix4x4.CreateFromQuaternion(node!.Rotation);
        var nodeBindEngine = Matrix4x4.CreateScale(1f)
            * Matrix4x4.CreateFromQuaternion(RiseOfLegendsCoordinates.TransformRotation(Quaternion.Inverse(StoredPermutation)))
            * Matrix4x4.CreateTranslation(RiseOfLegendsCoordinates.TransformPosition(GripNodeTranslation));
        var composedEngine = kEngine * nodeBindEngine;

        var kRaw = Matrix4x4.CreateFromQuaternion(StoredPermutation);
        var nodeBindRaw = Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(StoredPermutation))
            * Matrix4x4.CreateTranslation(GripNodeTranslation);
        AssertCloseMatrix(RiseOfLegendsTestReflection.Reflect(kRaw * nodeBindRaw), composedEngine);
    }

    [Fact]
    public void MissingAttachNode_DiagnosesAttachmentNodeMissing_AndReturnsNoSubstitute()
    {
        var bones = ReadBones(MusketModelBytes());
        var diagnostics = new ExternalImportDiagnostics();

        Assert.Null(RiseOfLegendsAttachNodeResolver.Resolve(bones, "grip1 $$$", diagnostics, ModelPath, UnitKey));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsAttachNodeResolver.NodeMissingReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("grip1 $$$", entry.Slot);
    }

    // ---- fixtures -----------------------------------------------------------------------------

    private static RiseOfLegendsAmmoBinding AttachmentBinding(IReadOnlyList<RiseOfLegendsUnitTexture> textures)
        => new(AmmoName, ModelPath, textures);

    private static RiseOfLegendsUnitBinding UnitBinding(float scale, IReadOnlyList<RiseOfLegendsUnitTexture> textures)
        => new(UnitKey, ModelPath, "synth.fx", scale, textures);

    private static IReadOnlyList<Bh3LegendsBone> ReadBones(byte[] modelBytes)
        => Bh3LegendsFile.Read(modelBytes, ModelPath).Bones;

    private static readonly Vector3 RootTranslation = new(2f, -1f, 3f);

    // Independent expected bind translation: the stored root translation (2, -1, 3) reflected
    // across Y by the import boundary.
    private static readonly Vector3 ExpectedRootBindTranslation = new(2f, 1f, 3f);

    /// <summary>Unskinned four-vertex mesh under one identity bone; the raw geometry the tests compose.</summary>
    private static byte[] MusketModelBytes()
    {
        var normals = RawPositions.Select(position => new Vector3(0f, 0f, 1f)).ToArray();
        var uvs = RawPositions.Select((_, i) => new Vector2(i * 0.5f, 0.25f)).ToArray();
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(RawPositions),
            SyntheticBh3LegendsBuilder.NormalsChunk(normals),
            SyntheticBh3LegendsBuilder.UvChunk(uvs),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 0, 2, 3));
        return SyntheticBh3LegendsBuilder.Model(mesh, SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord("Dummy01", 0, RawPositions.Length, StoredIdentity, RootTranslation, 1f, 0)));
    }

    /// <summary>Root plus a root-parented grip0 node carrying the measured permutation quaternion.</summary>
    private static byte[] GripModelBytes()
    {
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(RawPositions),
            SyntheticBh3LegendsBuilder.NormalsChunk(RawPositions.Select(_ => new Vector3(0f, 0f, 1f)).ToArray()),
            SyntheticBh3LegendsBuilder.UvChunk(RawPositions.Select((_, i) => new Vector2(i * 0.5f, 0.25f)).ToArray()),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 0, 2, 3));
        return SyntheticBh3LegendsBuilder.Model(mesh, SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord("root $$$", 0, 2, StoredIdentity, Vector3.Zero, 1f, 0),
            SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(
                "grip0 $$$", 2, 2, StoredPermutation, GripNodeTranslation, 1f, 0))));
    }

    private static readonly Vector3 GripNodeTranslation = new(0f, 0f, 1f);

    /// <summary>Translation and rotation-entry closeness for composed matrices.</summary>
    private static void AssertCloseMatrix(Matrix4x4 expected, Matrix4x4 actual)
    {
        Assert.True(Vector3.Distance(Translation(expected), Translation(actual)) <= 1e-4f, $"translation expected {Translation(expected)} but was {Translation(actual)}");
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                Assert.True(
                    MathF.Abs(expected[row, column] - actual[row, column]) <= 1e-4f,
                    $"rotation [{row},{column}] expected {expected[row, column]} but was {actual[row, column]}");
            }
        }
    }

    private static Vector3 Translation(Matrix4x4 matrix)
        => new(matrix.M41, matrix.M42, matrix.M43);

    /// <summary>X span of the raw geometry composed through the bone's bind pose (identity rotation).</summary>
    private static float WorldSpan(ImportedBone bone, IReadOnlyList<Vector3> positions)
    {
        var bind = Matrix4x4.CreateScale(bone.BindScale)
            * Matrix4x4.CreateFromQuaternion(bone.BindRotation)
            * Matrix4x4.CreateTranslation(bone.BindTranslation);
        var world = positions.Select(position => Vector4.Transform(new Vector4(position, 1f), bind).XYZ()).ToArray();
        return world.Max(position => position.X) - world.Min(position => position.X);
    }

}

internal static class Vector4Extensions
{
    public static Vector3 XYZ(this Vector4 vector) => new(vector.X, vector.Y, vector.Z);
}
