#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free importer tests for the Rise of Legends BH3 model importer over wholly synthetic
/// in-memory fixtures (synthetic BH3 bytes plus synthetic uncompressed ARGB32 DDS textures named
/// .tga; no game file). Expected values are hand-written literals composed independently of the
/// builder and the reader. Coverage: factory id and diagnostics wiring; the dominant-entry
/// geometry selection (highest weight, tie to the lowest entry index) with normalized four-slot
/// blended weights aggregated per bone from chunks 51/50 (duplicates sum into one slot, zero
/// weights consume no slot, more than four distinct bones import the whole model static only
/// through the rigid dominant path with no truncation), normalized normals
/// with the zero-normal fallback, the UV flip (u, 1 - v), the Y-reflection coordinate boundary
/// (positions and normals mirrored, winding flipped, bind translations mirrored, bind rotations
/// conjugated), inverted bind quaternions, per-bone scale passthrough with the XML-scale root
/// factor; the team color composite with exact pixels for alpha 0, 255, and 128, the empty mask
/// fallback, and the normal map virtual path; missing model, missing texture, malformed, and
/// unknown-chunk
/// classified outcomes.
/// </summary>
public sealed class RiseOfLegendsModelImporterTests
{
    private const string ModelPath = "art/synthetic_legends_model.bh3";
    private const string DiffusePath = "art/units/vinci/synth_diffuse.tga";
    private const string NormalPath = "art/units/vinci/synth_dot3.tga";
    private const string TeamPath = "art/units/vinci/synth_team.tga";
    private const string UnitKey = "SYNTH-UNIT";

    private const float Calibration = 0.012571f;

    // Six skin entries over four render vertices: render vertices 0 and 1
    // each carry two entries bound to one bone (0.25 + 0.75 and 0.5 + 0.5,
    // aggregated into a single weight-1 slot), and render vertices 2 and 3
    // are single-influence.
    private static readonly uint[] SkinReferences = { 0, 0, 1, 1, 2, 3 };
    private static readonly float[] SkinWeights = { 0.25f, 0.75f, 0.5f, 0.5f, 1f, 1f };

    private static readonly Vector3[] SkinPositions =
    {
        new(0.5f, -2.25f, 3.75f),
        new(1.5f, 2.5f, -3.5f),
        new(-4.5f, 5.5f, 6.5f),
        new(7.25f, -8.5f, 9.125f),
        new(-10.5f, 11f, -12.25f),
        new(13.5f, -14.75f, 15f),
    };

    // Dominant entries are 1, 2, 4, and 5; entry 5 carries the zero normal.
    private static readonly Vector3[] SkinNormals =
    {
        new(0f, -1f, 0f),
        new(1.745f, 0f, 0f),
        new(3f, 4f, 0f),
        new(0.6f, 0.8f, 0f),
        new(-0.5f, 0f, -0.5f),
        new(0f, 0f, 0f),
    };

    private static readonly Vector2[] RenderUvs =
    {
        new(0f, 0f),
        new(0.25f, 0.5f),
        new(0.75f, 0.125f),
        new(1f, 1f),
    };

    // Hand-written expected imports, not derived from RenderUvs: stored v
    // imports once as 1 - v.
    private static readonly Vector2[] ImportedUvLiterals =
    {
        new(0f, 1f),
        new(0.25f, 0.5f),
        new(0.75f, 0.875f),
        new(1f, 0f),
    };

    private static readonly ushort[] StoredIndices = { 0, 1, 2, 0, 2, 3 };

    // Independent expected vertex literals: positions come from the dominant
    // entry mirrored across Y, normals are the normalized dominant normals
    // mirrored across Y (or (0, 0, 1) for the zero normal), and each vertex's
    // entries bind one bone, so the aggregated blend is a single weight-1 slot.
    private static readonly Vector3[] ExpectedVertexPositions =
    {
        new(1.5f, -2.5f, -3.5f),
        new(-4.5f, -5.5f, 6.5f),
        new(-10.5f, -11f, -12.25f),
        new(13.5f, 14.75f, 15f),
    };

    private static readonly Vector3[] ExpectedVertexNormals =
    {
        new(1f, 0f, 0f),
        new(0.6f, -0.8f, 0f),
        new(-0.70710678f, 0f, -0.70710678f),
        new(0f, 0f, 1f),
    };

    private static readonly uint[] ExpectedVertexBones = { 0, 1, 1, 1 };

    // Reflection flips winding: the second and third index of every stored
    // triangle swap, so the imported geometric normal still agrees with the
    // mirrored normals.
    private static readonly ushort[] ExpectedIndices = { 0, 2, 1, 0, 3, 2 };

    private static readonly Vector3 BoxMin = new(-10.5f, -11f, -12.25f);
    private static readonly Vector3 BoxMax = new(13.5f, 14.75f, 15f);

    private static readonly Quaternion OriginRotation = new(0.5f, 0.5f, 0.5f, 0.5f);
    private static readonly Quaternion IdentityRotation = new(0f, 0f, 0f, 1f);
    private static readonly Vector3 OriginTranslation = new(1f, 2f, 3f);
    private static readonly Vector3 BladeTranslation = new(4f, 5f, 6f);

    // Expected engine-space bind literals, hand-written as the Y reflection of
    // the stored fixture values above; the inverted origin quaternion
    // (-0.5, -0.5, -0.5, 0.5) conjugates to (0.5, -0.5, 0.5, 0.5).
    private static readonly Quaternion ExpectedOriginBindRotation = new(0.5f, -0.5f, 0.5f, 0.5f);
    private static readonly Vector3 ExpectedOriginBindTranslation = new(1f, -2f, 3f);
    private static readonly Vector3 ExpectedBladeBindTranslation = new(4f, -5f, 6f);

    [Fact]
    public void Factory_ResolvesRolBh3ImporterAndWiresDiagnostics()
    {
        Assert.Equal("ROL_BH3", RiseOfLegendsModelImporter.FormatId);

        var diagnostics = new ExternalImportDiagnostics();
        Assert.True(ExternalFormatFactory.TryCreateModelImporter(
            RiseOfLegendsModelImporter.FormatId,
            new ExternalImporterOptions(GltfImportOptions.Default, null, diagnostics),
            out var importer));
        Assert.IsType<RiseOfLegendsModelImporter>(importer);
        Assert.Equal(RiseOfLegendsModelImporter.FormatId, importer!.Id);

        // The factory-provided sink receives the diagnostics of the factory-provided importer.
        Assert.Null(importer.ImportModel("art/absent.bh3", new AssetImportContext(new MemoryFileSystem(), null)));
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal("asset_missing", entry.Reason);
        Assert.Equal("art/absent.bh3", entry.Path);

        Assert.False(ExternalFormatFactory.TryCreateModelImporter(
            "ROL_BHA",
            new ExternalImporterOptions(GltfImportOptions.Default, null, null),
            out var animationIdModelImporter));
        Assert.Null(animationIdModelImporter);
    }

    [Fact]
    public void Golden_UnitImport_MatchesIndependentLiterals()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var model = importer.ImportUnit(Binding(1.15f, []), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Equal(UnitKey, model!.Name);
        Assert.Equal(UnitKey, model.Skeleton.Name);

        // One summary diagnostic for the zero normal; nothing else.
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.NormalDegenerateReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("count 1", entry.Slot);

        var mesh = Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject);
        Assert.Equal(4, mesh.Vertices.Count);
        Assert.Equal(6, mesh.Indices.Count);

        // Winding flips with the reflection: second and third index swapped per triangle.
        Assert.Equal(ExpectedIndices, mesh.Indices);
        for (var i = 0; i < 4; i++)
        {
            var vertex = mesh.Vertices[i];
            AssertClose3(ExpectedVertexPositions[i], vertex.Position);
            AssertClose3(ExpectedVertexNormals[i], vertex.Normal);
            AssertSlot(vertex, 0, ExpectedVertexBones[i], 1f);
            AssertSlot(vertex, 1, 0u, 0f);
            AssertSlot(vertex, 2, 0u, 0f);
            AssertSlot(vertex, 3, 0u, 0f);
            AssertNormalized(vertex);
        }

        // The stored UV set imports exactly once as (u, 1 - v).
        var part = Assert.Single(mesh.MeshParts);
        Assert.Equal(4, part.TextureCoordinates0!.Count);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(ImportedUvLiterals[i], part.TextureCoordinates0[i]);
        }

        Assert.Equal(BoxMin, mesh.BoundingBox.Min);
        Assert.Equal(BoxMax, mesh.BoundingBox.Max);
        var center = (BoxMin + BoxMax) / 2f;
        Assert.Equal(center, mesh.BoundingSphere.Center);
        Assert.Equal(Vector3.Distance(center, BoxMax), mesh.BoundingSphere.Radius);

        // Bones keep the preorder; bind rotations are the inverse of the
        // stored quaternions conjugated by the Y reflection; inverse binds
        // stay identity; per-bone scale passes through; the root alone
        // carries the XML-scale product over the mirrored translation.
        var product = 1.15f * Calibration;
        Assert.Equal(2, model.Skeleton.Bones.Count);
        var origin = model.Skeleton.Bones[0];
        Assert.Equal("origin", origin.Name);
        Assert.Equal(-1, origin.ParentIndex);
        Assert.Equal(ExpectedOriginBindRotation, origin.BindRotation);
        Assert.Equal(ExpectedOriginBindTranslation * product, origin.BindTranslation);
        Assert.Equal(2f * product, origin.BindScale);
        Assert.Equal(Matrix4x4.Identity, origin.InverseBindMatrix);

        var blade = model.Skeleton.Bones[1];
        Assert.Equal("blade", blade.Name);
        Assert.Equal(0, blade.ParentIndex);
        Assert.Equal(IdentityRotation, blade.BindRotation);
        Assert.Equal(ExpectedBladeBindTranslation, blade.BindTranslation);
        Assert.Equal(1.5f, blade.BindScale);
        Assert.Equal(Matrix4x4.Identity, blade.InverseBindMatrix);

        // Untextured import: no base color and no normal binding.
        var material = Assert.Single(mesh.Materials);
        Assert.Null(material.PbrMetallicRoughness!.BaseColorTexture);
        Assert.Null(material.PbrMetallicRoughness!.NormalTexture);
        Assert.Equal(0f, material.PbrMetallicRoughness!.MetallicFactor);
        Assert.Equal(1f, material.PbrMetallicRoughness!.RoughnessFactor);
        Assert.Equal(ImportedAlphaMode.Opaque, material.PbrMetallicRoughness!.AlphaMode);
        Assert.False(material.PbrMetallicRoughness!.DoubleSided);
    }

    [Fact]
    public void Blend_Weights_KeepDominantGeometry_AndCarryNormalizedNonDominantInfluence()
    {
        // Render vertex 0 blends blade 0.7494 over origin 0.2501: the raw sum
        // 0.9995 sits inside the reader's 1e-3 tolerance, so the import must
        // normalize the two slots to sum 1 while the geometry stays on the
        // dominant entry 2. Render vertex 1 carries a zero-weight blade
        // influence that consumes no slot next to its origin weight 1.
        var bytes = WeightedModel(
            [new Vector3(10f, 0f, 0f), new Vector3(20f, 0f, 0f), new Vector3(30f, 0f, 0f), new Vector3(40f, 0f, 0f)],
            [new Vector3(0f, 1f, 0f), new Vector3(3f, 4f, 0f), new Vector3(0f, 0f, 5f), new Vector3(0f, 0f, 0f)],
            [new Vector2(0f, 0f), new Vector2(1f, 1f)],
            [0, 1, 0],
            [0, 1, 0, 1],
            [0.2501f, 1f, 0.7494f, 0f],
            BoneChain(("origin", 0, 2), ("blade", 2, 2)));
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var importer = new RiseOfLegendsModelImporter();

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        Assert.Equal(2, mesh.Vertices.Count);

        var blended = mesh.Vertices[0];
        AssertClose3(new Vector3(30f, 0f, 0f), blended.Position);
        AssertClose3(new Vector3(0f, 0f, 1f), blended.Normal);
        AssertSlot(blended, 0, 1u, 0.7497749f);
        AssertSlot(blended, 1, 0u, 0.2502251f);
        AssertSlot(blended, 2, 0u, 0f);
        AssertSlot(blended, 3, 0u, 0f);
        AssertNormalized(blended);

        var single = mesh.Vertices[1];
        AssertClose3(new Vector3(20f, 0f, 0f), single.Position);
        AssertClose3(new Vector3(0.6f, -0.8f, 0f), single.Normal);
        AssertSlot(single, 0, 0u, 1f);
        AssertSlot(single, 1, 0u, 0f);
        AssertSlot(single, 2, 0u, 0f);
        AssertSlot(single, 3, 0u, 0f);
        AssertNormalized(single);
    }

    [Fact]
    public void EqualWeightTie_KeepsLowestEntryGeometry_WithNormalizedHalfWeights()
    {
        // Entries 0 and 1 tie at 0.5 across the two bones: the geometry comes
        // from entry 0 (the lowest index wins the tie) and the equal blend
        // orders the lower bone index first at 0.5 each.
        var bytes = WeightedModel(
            [new Vector3(1f, 2f, 3f), new Vector3(9f, 8f, 7f)],
            [new Vector3(0f, 3f, 4f), new Vector3(-5f, 0f, 0f)],
            [new Vector2(0.5f, 0.5f)],
            [0, 0, 0],
            [0, 0],
            [0.5f, 0.5f],
            BoneChain(("origin", 0, 1), ("blade", 1, 1)));
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var importer = new RiseOfLegendsModelImporter();

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var vertex = Assert.Single(mesh.Vertices);
        AssertClose3(new Vector3(1f, -2f, 3f), vertex.Position);
        AssertClose3(new Vector3(0f, -0.6f, 0.8f), vertex.Normal);
        AssertSlot(vertex, 0, 0u, 0.5f);
        AssertSlot(vertex, 1, 1u, 0.5f);
        AssertSlot(vertex, 2, 0u, 0f);
        AssertSlot(vertex, 3, 0u, 0f);
        AssertNormalized(vertex);
    }

    [Fact]
    public void DuplicateEntries_ForOneBone_AggregateIntoOneSlotWithoutDoubleCounting()
    {
        // Entries 0 and 1 both bind origin (0.25 and 0.75): one slot with the
        // summed weight 1, not two slots and not a doubled sum, with the
        // dominant entry 1 keeping the geometry.
        var bytes = WeightedModel(
            [new Vector3(5f, 0f, 0f), new Vector3(6f, 0f, 0f)],
            [new Vector3(0f, 0f, 2f), new Vector3(0f, 4f, 0f)],
            [new Vector2(0f, 1f)],
            [0, 0, 0],
            [0, 0],
            [0.25f, 0.75f],
            BoneChain(("origin", 0, 2)));
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var importer = new RiseOfLegendsModelImporter();

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var vertex = Assert.Single(mesh.Vertices);
        AssertClose3(new Vector3(6f, 0f, 0f), vertex.Position);
        AssertClose3(new Vector3(0f, -1f, 0f), vertex.Normal);
        AssertSlot(vertex, 0, 0u, 1f);
        AssertSlot(vertex, 1, 0u, 0f);
        AssertSlot(vertex, 2, 0u, 0f);
        AssertSlot(vertex, 3, 0u, 0f);
        AssertNormalized(vertex);
    }

    [Fact]
    public void ExactlyFourInfluences_ImportAcrossAllSlots_Normalized()
    {
        // Four distinct bones at 0.4, 0.3, 0.2, 0.1 fill every slot in
        // descending weight order; the dominant entry 0 keeps the geometry.
        var bytes = WeightedModel(
            [new Vector3(0f, 7f, 0f), new Vector3(1f, 7f, 0f), new Vector3(2f, 7f, 0f), new Vector3(3f, 7f, 0f)],
            [new Vector3(2f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f)],
            [new Vector2(0f, 0f)],
            [0, 0, 0],
            [0, 0, 0, 0],
            [0.4f, 0.3f, 0.2f, 0.1f],
            BoneChain(("b0", 0, 1), ("b1", 1, 1), ("b2", 2, 1), ("b3", 3, 1)));
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var importer = new RiseOfLegendsModelImporter();

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Null(model!.AnimationUnsupportedReason);
        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var vertex = Assert.Single(mesh.Vertices);
        AssertClose3(new Vector3(0f, -7f, 0f), vertex.Position);
        AssertClose3(new Vector3(1f, 0f, 0f), vertex.Normal);
        AssertSlot(vertex, 0, 0u, 0.4f);
        AssertSlot(vertex, 1, 1u, 0.3f);
        AssertSlot(vertex, 2, 2u, 0.2f);
        AssertSlot(vertex, 3, 3u, 0.1f);
        AssertNormalized(vertex);
    }

    [Fact]
    public void FiveDistinctBones_ImportStaticOnly_WithRigidDominantSlotsAndFlag()
    {
        // Five distinct bones aggregate onto render vertex 0: the whole model imports static
        // only through the group 2 rigid path (dominant entry, one bone, weight 1) under one
        // classified diagnostic, with no refusal, no truncation, and no partial blending, and
        // the model is flagged as unable to play animations.
        var bytes = WeightedModel(
            [new Vector3(0f, 7f, 0f), new Vector3(1f, 7f, 0f), new Vector3(2f, 7f, 0f), new Vector3(3f, 7f, 0f), new Vector3(4f, 7f, 0f)],
            [new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 0f)],
            [new Vector2(0f, 0f)],
            [0, 0, 0],
            [0, 0, 0, 0, 0],
            [0.2f, 0.2f, 0.2f, 0.2f, 0.2f],
            BoneChain(("b0", 0, 1), ("b1", 1, 1), ("b2", 2, 1), ("b3", 3, 1), ("b4", 4, 1)));
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason, model!.AnimationUnsupportedReason);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal("render vertices 1, maximum bones 5", entry.Slot);

        // The single render vertex is rigid on its dominant entry (weight tie keeps the lowest
        // entry index) with group 2 geometry and no other slots.
        var mesh = Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject);
        var vertex = Assert.Single(mesh.Vertices);
        AssertClose3(new Vector3(0f, -7f, 0f), vertex.Position);
        AssertClose3(new Vector3(0f, -1f, 0f), vertex.Normal);
        AssertSlot(vertex, 0, 0u, 1f);
        AssertSlot(vertex, 1, 0u, 0f);
        AssertSlot(vertex, 2, 0u, 0f);
        AssertSlot(vertex, 3, 0u, 0f);
        AssertNormalized(vertex);
    }

    [Fact]
    public void ImportModel_IsUnboundUntextured_AndSkeletonImportReturnsNull()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, CleanModelBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Equal(ModelPath, model!.Name);
        Assert.Empty(diagnostics.Entries);

        // Unbound default: relative XML scale 1.0, so the root carries only
        // the calibration factor over the stored bone scale and the mirrored
        // translation.
        Assert.Equal(2f * Calibration, model.Skeleton.Bones[0].BindScale);
        Assert.Equal(ExpectedOriginBindTranslation * Calibration, model.Skeleton.Bones[0].BindTranslation);
        var mesh = Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject);
        Assert.Null(Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture);

        Assert.Null(importer.ImportSkeleton(ModelPath, new AssetImportContext(fileSystem, null)));
    }

    [Fact]
    public void TeamColorComposite_BakesExactPixels_AndEmbedsDecodedNormal()
    {
        // One diffuse row and one team mask row; the mask alpha per texel is
        // 0, 255, and 128, so the composite output is the hand-computed
        // literal of lerp(diffuse, mask.r * teamColor, mask.a) at the default
        // Vinci team color (0.8, 0.08, 0.05).
        var diffusePixels = new (byte R, byte G, byte B, byte A)[]
        {
            (100, 50, 25, 255),
            (100, 50, 25, 255),
            (100, 50, 25, 255),
        };
        var teamPixels = new (byte R, byte G, byte B, byte A)[]
        {
            (255, 255, 255, 0),
            (255, 255, 255, 255),
            (200, 0, 0, 128),
        };
        var expectedComposite = new byte[]
        {
            100, 50, 25, 255,
            204, 20, 13, 255,
            130, 33, 17, 255,
        };

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, CleanModelBytes());
        fileSystem.AddFile(DiffusePath, SyntheticRiseOfLegendsDds.UncompressedArgb32(3, 1, diffusePixels));
        fileSystem.AddFile(NormalPath, SyntheticRiseOfLegendsDds.UncompressedArgb32(1, 1, [(0, 0, 255, 255)]));
        fileSystem.AddFile(TeamPath, SyntheticRiseOfLegendsDds.UncompressedArgb32(3, 1, teamPixels));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var textures = new RiseOfLegendsUnitTexture[]
        {
            new(RiseOfLegendsTextures.DiffuseMapRole, DiffusePath),
            new(RiseOfLegendsTextures.NormalMapRole, NormalPath),
            new(RiseOfLegendsTextures.TeamColorMapRole, TeamPath),
        };
        var model = importer.ImportUnit(Binding(1f, textures), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Empty(diagnostics.Entries);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var material = Assert.Single(mesh.Materials).PbrMetallicRoughness!;

        var baseColor = material.BaseColorTexture!;
        Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, baseColor.ImageSource.Kind);
        Assert.Equal(DiffusePath, baseColor.ImageSource.DiagnosticName);
        Assert.Equal("image/png", baseColor.ImageSource.MimeType);
        Assert.Equal(ImportedTextureRole.BaseColor, baseColor.Role);

        // The team color is baked into the embedded PNG; decoding it back
        // reproduces the exact composite literals.
        var decoded = ImportedImageDecoder.Decode(baseColor.ImageSource, fileSystem);
        Assert.Equal(3, decoded.Width);
        Assert.Equal(1, decoded.Height);
        Assert.Equal(expectedComposite, decoded.RgbaPixels.ToArray());

        // The uncompressed 32-bit normal map decodes at import and embeds as
        // a PNG under the Normal role (the shared decoder cannot decode that
        // layout, so a virtual path would crash materialization).
        var normal = material.NormalTexture!;
        Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, normal.ImageSource.Kind);
        Assert.Equal(NormalPath, normal.ImageSource.DiagnosticName);
        Assert.Equal("image/png", normal.ImageSource.MimeType);
        Assert.Equal(ImportedTextureRole.Normal, normal.Role);
        var decodedNormal = ImportedImageDecoder.Decode(normal.ImageSource, fileSystem);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, decodedNormal.RgbaPixels.ToArray());
    }

    [Fact]
    public void DegenerateUvTriangle_WithNormalMap_PregeneratesCompleteTangentBasis()
    {
        // Triangle (0, 2, 3) collapses to zero UV area (v3 repeats v0's UV), the shipped corpus's
        // failure mode; with a normal map bound the import must still give every vertex a finite
        // unit tangent and binormal so materialization needs no further generation.
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, CleanModelBytesWithUvs(
            new Vector2(0f, 1f),
            new Vector2(1f, 1f),
            new Vector2(1f, 0f),
            new Vector2(0f, 1f)));
        fileSystem.AddFile(NormalPath, SyntheticRiseOfLegendsDds.UncompressedArgb32(1, 1, [(0, 0, 255, 255)]));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var textures = new RiseOfLegendsUnitTexture[] { new(RiseOfLegendsTextures.NormalMapRole, NormalPath) };
        var model = importer.ImportUnit(Binding(1f, textures), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.DoesNotContain(diagnostics.Entries, diagnostic => diagnostic.Status is ExternalImportStatus.Failed or ExternalImportStatus.Unsupported);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var material = Assert.Single(mesh.Materials).PbrMetallicRoughness!;
        Assert.NotNull(material.NormalTexture);
        Assert.Equal(4, mesh.Vertices.Count);
        foreach (var vertex in mesh.Vertices)
        {
            var tangent = vertex.Tangent;
            var binormal = vertex.Binormal;
            Assert.NotNull(tangent);
            Assert.NotNull(binormal);
            Assert.True(IsFiniteUnit(tangent!.Value), $"tangent {tangent}");
            Assert.True(IsFiniteUnit(binormal!.Value), $"binormal {binormal}");
            Assert.True(MathF.Abs(Vector3.Dot(vertex.Normal, tangent.Value)) < 1e-4f, $"normal-tangent dot {Vector3.Dot(vertex.Normal, tangent.Value)}");
            Assert.True(MathF.Abs(Vector3.Dot(vertex.Normal, binormal.Value)) < 1e-4f, $"normal-binormal dot {Vector3.Dot(vertex.Normal, binormal.Value)}");
            Assert.True(MathF.Abs(Vector3.Dot(tangent.Value, binormal.Value)) < 1e-4f, $"tangent-binormal dot {Vector3.Dot(tangent.Value, binormal.Value)}");
        }
    }

    // Asymmetric bind: a parent rotation that is neither symmetric nor
    // axis-aligned and not the 120 degree (0.5, 0.5, 0.5, 0.5) one, and a child
    // with its own rotation and an offset on all three axes.
    private static readonly Quaternion ChainParentRotationStored = new(0.116251f, 0.232502f, 0.348753f, 0.900447f);
    private static readonly Vector3 ChainParentTranslationStored = new(2f, 4f, -6f);
    private static readonly Quaternion ChainChildRotationStored = new(-0.183204f, 0.458010f, 0.274806f, 0.825336f);
    private static readonly Vector3 ChainChildTranslationStored = new(7f, -3f, 5f);

    private static readonly Vector3[] ChainPositions =
    {
        new(1.5f, -2.25f, 3.75f),
        new(2.5f, 3.5f, -4.25f),
        new(-6.5f, 7.5f, 8.125f),
    };

    private static readonly Vector3[] ChainNormals =
    {
        new(1f, 0f, 0f),
        new(0f, 1f, 0f),
        new(0f, 0f, 1f),
    };

    /// <summary>
    /// The importer's bone-chain composition must be the Y reflection of the
    /// source composition: every imported vertex, transformed through its
    /// imported bone chain, equals the calibration times the reflection of the
    /// source composition computed here from the raw stored values (inverse
    /// stored quaternion, scale, translation, parent chain), independent of
    /// the converter under test.
    /// </summary>
    [Fact]
    public void AsymmetricBindChain_ComposesAsTheReflectedSource()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, ChainModelBytes());
        var model = new RiseOfLegendsModelImporter().ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        // Source side: the raw stored values, composed parent-first under the
        // engine's row-vector convention.
        var parentLocal = Matrix4x4.CreateScale(1.75f)
            * Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(ChainParentRotationStored))
            * Matrix4x4.CreateTranslation(ChainParentTranslationStored);
        var childLocal = Matrix4x4.CreateScale(1.3f)
            * Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(ChainChildRotationStored))
            * Matrix4x4.CreateTranslation(ChainChildTranslationStored);
        var parentWorld = parentLocal;
        var childWorld = childLocal * parentWorld;

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var bones = model.Skeleton.Bones;
        Assert.Equal(2, bones.Count);
        Assert.Equal("chainRoot", bones[0].Name);
        Assert.Equal("chainTip", bones[1].Name);
        var engineParentWorld = bones[0].BindLocalMatrix;
        var engineChildWorld = bones[1].BindLocalMatrix * engineParentWorld;

        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var sourceWorld = i == 0 ? parentWorld : childWorld;
            var engineWorld = i == 0 ? engineParentWorld : engineChildWorld;
            var expected = ReflectY(Vector3.Transform(ChainPositions[i], sourceWorld)) * Calibration;
            var actual = Vector3.Transform(mesh.Vertices[i].Position, engineWorld);
            Assert.True(Vector3.Distance(expected, actual) <= 1e-4f, $"vertex {i}: expected {expected}, actual {actual}");
        }
    }

    /// <summary>
    /// Chirality: the stored rig has the hand named "R" at source +Y and the
    /// hand named "L" at source -Y; after import the R hand must sit at
    /// engine -Y and the L hand at +Y, the anatomically correct sides.
    /// </summary>
    [Fact]
    public void Chirality_RightHandImportsToNegativeY_AndLeftHandToPositiveY()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, ChiralityModelBytes());
        var model = new RiseOfLegendsModelImporter().ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var bones = model!.Skeleton.Bones;
        Assert.Equal(3, bones.Count);
        var worlds = new Matrix4x4[bones.Count];
        for (var b = 0; b < bones.Count; b++)
        {
            worlds[b] = bones[b].ParentIndex < 0
                ? bones[b].BindLocalMatrix
                : bones[b].BindLocalMatrix * worlds[bones[b].ParentIndex];
        }

        var rightHand = IndexOfBone(bones, "Bip01 R Hand");
        var leftHand = IndexOfBone(bones, "Bip01 L Hand");
        Assert.True(rightHand >= 0, "no R Hand bone");
        Assert.True(leftHand >= 0, "no L Hand bone");

        var right = worlds[rightHand].Translation;
        var left = worlds[leftHand].Translation;
        Assert.True(right.Y < 0f, $"R Hand imported at +Y ({right})");
        Assert.True(left.Y > 0f, $"L Hand imported at -Y ({left})");
        AssertEqual3(
            new Vector3(right.X, 0f, right.Z),
            new Vector3(left.X, 0f, left.Z));

        // The model still faces +X: positions and normals keep their X sign.
        var mesh = Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject);
        Assert.Equal(1f, mesh.Vertices[0].Normal.X);
        Assert.Equal(2f, mesh.Vertices[0].Position.X);
    }

    /// <summary>
    /// For a stored mesh whose vertex normals agree with the stored geometric
    /// normal, the imported geometric normal (cross in imported index order)
    /// must still agree with the imported vertex normals and equal the Y
    /// reflection of the source one.
    /// </summary>
    [Fact]
    public void OutwardNormals_GeometricNormalReflects_AndStillAgrees()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, OutwardModelBytes());
        var model = new RiseOfLegendsModelImporter().ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        Assert.Equal(6, mesh.Vertices.Count);
        for (var triangle = 0; triangle < mesh.Indices.Count; triangle += 3)
        {
            var i0 = mesh.Indices[triangle];
            var i1 = mesh.Indices[triangle + 1];
            var i2 = mesh.Indices[triangle + 2];
            var k = triangle / 3;

            // Source geometric normal in stored index order; the imported
            // normal, crossed in the imported (winding-flipped) order, must
            // equal its Y reflection.
            var source = Vector3.Cross(
                OutwardPositions[(3 * k) + 1] - OutwardPositions[3 * k],
                OutwardPositions[(3 * k) + 2] - OutwardPositions[3 * k]);
            var imported = Vector3.Cross(
                mesh.Vertices[i1].Position - mesh.Vertices[i0].Position,
                mesh.Vertices[i2].Position - mesh.Vertices[i0].Position);
            var expected = ReflectY(source);
            Assert.True(imported.LengthSquared() > 1e-8f, $"triangle {triangle / 3} degenerated");
            Assert.True(Vector3.Distance(expected, imported) <= 1e-4f, $"triangle {triangle / 3}: expected {expected}, actual {imported}");

            foreach (var index in new ushort[] { i0, i1, i2 })
            {
                Assert.True(
                    Vector3.Dot(imported, mesh.Vertices[index].Normal) > 0f,
                    $"triangle {triangle / 3} vertex {index}: geometric normal {imported} vs vertex normal {mesh.Vertices[index].Normal}");
            }
        }
    }

    /// <summary>
    /// A normal-mapped import with non-degenerate UVs generates tangents from
    /// the converted mesh: per triangle the tangent follows dP/du and the
    /// binormal dP/dv, and both equal the Y reflection of the frame that the
    /// tangent generator produces for the unreflected mesh over the same
    /// converted UVs.
    /// </summary>
    [Fact]
    public void Tangents_FollowImportedGradients_AndReflectTheUnreflectedFrame()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, TangentModelBytes());
        fileSystem.AddFile(NormalPath, SyntheticRiseOfLegendsDds.UncompressedArgb32(1, 1, [(0, 0, 255, 255)]));
        var textures = new RiseOfLegendsUnitTexture[] { new(RiseOfLegendsTextures.NormalMapRole, NormalPath) };
        var model = new RiseOfLegendsModelImporter().ImportUnit(Binding(1f, textures), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var part = Assert.Single(mesh.MeshParts);
        var uv = part.TextureCoordinates0!;
        for (var triangle = 0; triangle < mesh.Indices.Count; triangle += 3)
        {
            var i0 = mesh.Indices[triangle];
            var i1 = mesh.Indices[triangle + 1];
            var i2 = mesh.Indices[triangle + 2];
            var p0 = mesh.Vertices[i0].Position;
            var e1 = mesh.Vertices[i1].Position - p0;
            var e2 = mesh.Vertices[i2].Position - p0;
            var duv1 = uv[i1] - uv[i0];
            var duv2 = uv[i2] - uv[i0];
            var determinant = (duv1.X * duv2.Y) - (duv1.Y * duv2.X);
            Assert.True(MathF.Abs(determinant) > 1e-6f, $"triangle {triangle / 3} has degenerate UVs");
            var dPdu = ((duv2.Y * e1) - (duv1.Y * e2)) / determinant;
            var dPdv = ((duv1.X * e2) - (duv2.X * e1)) / determinant;

            foreach (var index in new ushort[] { i0, i1, i2 })
            {
                var vertex = mesh.Vertices[index];
                Assert.NotNull(vertex.Tangent);
                Assert.NotNull(vertex.Binormal);
                Assert.True(
                    Vector3.Dot(vertex.Tangent!.Value, dPdu) > 0f,
                    $"vertex {index}: tangent {vertex.Tangent} vs dP/du {dPdu}");
                Assert.True(
                    Vector3.Dot(vertex.Binormal!.Value, dPdv) > 0f,
                    $"vertex {index}: binormal {vertex.Binormal} vs dP/dv {dPdv}");
            }
        }

        // The unreflected reference mesh: stored positions and normals, stored
        // winding, the same converted UVs. Its generated frame must be the
        // Y reflection of the imported frame, including handedness.
        var unreflectedUv = new Vector2[TangentUvs.Length];
        for (var i = 0; i < unreflectedUv.Length; i++)
        {
            unreflectedUv[i] = new Vector2(TangentUvs[i].X, 1f - TangentUvs[i].Y);
        }

        var unreflectedVertices = new ImportedVertex[TangentPositions.Length];
        for (var i = 0; i < unreflectedVertices.Length; i++)
        {
            unreflectedVertices[i] = new ImportedVertex(
                TangentPositions[i],
                TangentNormals[i],
                boneIndex0: 0u,
                boneWeight0: 1f);
        }

        var unreflectedIndices = new ushort[] { 0, 1, 2, 3, 4, 5 };
        var unreflectedPoints = new Vector3[unreflectedVertices.Length];
        for (var i = 0; i < unreflectedPoints.Length; i++)
        {
            unreflectedPoints[i] = unreflectedVertices[i].Position;
        }

        var box = AxisAlignedBoundingBox.CreateFromPoints(unreflectedPoints);
        var center = (box.Min + box.Max) / 2f;
        var normalBinding = new ImportedTextureBinding(
            ImportedImageSource.CreateVirtualPath(NormalPath),
            uvSet: 0,
            new ImportedSampler(),
            ImportedTextureRole.Normal);
        var material = ImportedMaterial.CreatePbrMetallicRoughness(
            new ImportedPbrMetallicRoughness(metallicFactor: 0f, roughnessFactor: 1f, normalTexture: normalBinding));
        var unreflected = ImportedTangentGenerator.GenerateTangents(
            new ImportedMesh(
                unreflectedVertices,
                unreflectedIndices,
                box,
                new BoundingSphere(center, Vector3.Distance(center, box.Max)),
                hidden: false,
                cameraOriented: false,
                hasHouseColor: false,
                isSkinned: true,
                [material],
                [new ImportedMeshPart(unreflectedUv, null, 0, (uint)unreflectedIndices.Length, false, 0)]),
            tolerateDegenerateUv: true);

        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var expectedTangent = ReflectY(unreflected.Vertices[i].Tangent!.Value);
            var expectedBinormal = ReflectY(unreflected.Vertices[i].Binormal!.Value);
            Assert.True(Vector3.Distance(expectedTangent, mesh.Vertices[i].Tangent!.Value) <= 1e-4f,
                $"vertex {i} tangent: expected {expectedTangent}, actual {mesh.Vertices[i].Tangent}");
            Assert.True(Vector3.Distance(expectedBinormal, mesh.Vertices[i].Binormal!.Value) <= 1e-4f,
                $"vertex {i} binormal: expected {expectedBinormal}, actual {mesh.Vertices[i].Binormal}");
        }
    }

    private static Vector3 ReflectY(Vector3 value)
    {
        // Hand-rolled Y reflection for expected values; deliberately
        // independent of the converter under test.
        return new Vector3(value.X, -value.Y, value.Z);
    }

    private static int IndexOfBone(IReadOnlyList<ImportedBone> bones, string name)
    {
        for (var i = 0; i < bones.Count; i++)
        {
            if (bones[i].Name == name)
            {
                return i;
            }
        }

        return -1;
    }

    private static void AssertEqual3(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) <= 1e-4f, $"expected {expected}, actual {actual}");
    }

    private static bool IsFiniteUnit(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)
            && MathF.Abs(value.Length() - 1f) < 1e-4f;
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(16384u)]
    public void TruncatedCompressedDiffuse_FailsAsTextureMalformed_AndImportsWithoutTheMap(uint headerDepth)
    {
        // A DXT5 header declaring a 512x512 surface whose mip data is missing two ways: depth 0
        // leaves the block bytes absent, which DdsFile's own length check already rejects as
        // InvalidDataException; depth 16384 wraps NumBytes * depth to zero in unchecked uint, so
        // the length check passes and the empty mip reaches the block decoder, whose
        // IndexOutOfRangeException escapes unless DecodeCompressed classifies it.
        var payload = SyntheticRiseOfLegendsDds.DxtFiveMagic(512, 512);
        if (headerDepth != 0u)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(24), headerDepth);
        }

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, CleanModelBytes());
        fileSystem.AddFile(DiffusePath, payload);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var textures = new RiseOfLegendsUnitTexture[] { new(RiseOfLegendsTextures.DiffuseMapRole, DiffusePath) };
        var model = importer.ImportUnit(Binding(1f, textures), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RiseOfLegendsTextures.TextureMalformedReason, entry.Reason);
        Assert.Equal(DiffusePath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        Assert.Null(Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture);

        using (var stream = new MemoryStream(payload))
        {
            Assert.ThrowsAny<InvalidDataException>(() => RiseOfLegendsTextures.Decode(stream));
        }
    }

    [Fact]
    public void NormalMapHeader_ClassifiesBindingPerPayloadFormat()
    {
        const string compressedPath = "art/units/vinci/synth_dot3_dxt.tga";
        const string corruptPath = "art/units/vinci/synth_dot3_truncated.tga";
        const string otherPath = "art/units/vinci/synth_dot3_palettized.tga";
        var compressed = SyntheticRiseOfLegendsDds.DxtFiveMagic(4, 4);
        var corrupt = compressed[..64]; // shorter than any DDS header
        var other = SyntheticRiseOfLegendsDds.UncompressedArgb32(1, 1, [(0, 128, 255, 255)]);
        other[88] = 24; // 24 bits per pixel: an RGB layout the importer never decodes

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, CleanModelBytes());
        fileSystem.AddFile(NormalPath, SyntheticRiseOfLegendsDds.UncompressedArgb32(1, 1, [(0, 0, 255, 255)]));
        fileSystem.AddFile(compressedPath, compressed);
        fileSystem.AddFile(corruptPath, corrupt);
        fileSystem.AddFile(otherPath, other);

        ImportedTextureBinding? Bind(string path)
        {
            var diagnostics = new ExternalImportDiagnostics();
            var importer = new RiseOfLegendsModelImporter(diagnostics);
            var textures = new RiseOfLegendsUnitTexture[] { new(RiseOfLegendsTextures.NormalMapRole, path) };
            var model = importer.ImportUnit(Binding(1f, textures), new AssetImportContext(fileSystem, null));
            Assert.NotNull(model);
            var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
            return Assert.Single(mesh.Materials).PbrMetallicRoughness!.NormalTexture;
        }

        // Compressed header: the shared decoder takes the map by virtual path.
        var compressedBinding = Bind(compressedPath);
        Assert.Equal(ImportedImageSourceKind.VirtualPath, compressedBinding!.ImageSource.Kind);
        Assert.Equal(compressedPath, compressedBinding.ImageSource.VirtualPath);

        // Uncompressed 32-bit header: decoded here, embedded as a PNG.
        var decodedBinding = Bind(NormalPath);
        Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, decodedBinding!.ImageSource.Kind);
        Assert.Equal(NormalPath, decodedBinding.ImageSource.DiagnosticName);
        var decoded = ImportedImageDecoder.Decode(decodedBinding.ImageSource, fileSystem);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, decoded.RgbaPixels.ToArray());

        // Corrupt header: texture_malformed, no normal map.
        Assert.Null(Bind(corruptPath));

        // Undecodable header: texture_unsupported, no normal map.
        Assert.Null(Bind(otherPath));
    }

    [Fact]
    public void TeamColorMaskEmpty_BindsDiffuseDirectlyWithDiagnostic()
    {
        var diffusePixels = new (byte R, byte G, byte B, byte A)[] { (100, 50, 25, 255) };
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, CleanModelBytes());
        fileSystem.AddFile(DiffusePath, SyntheticRiseOfLegendsDds.UncompressedArgb32(1, 1, diffusePixels));
        fileSystem.AddFile(TeamPath, SyntheticRiseOfLegendsDds.UncompressedArgb32(1, 1, [(255, 255, 255, 0)]));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var textures = new RiseOfLegendsUnitTexture[]
        {
            new(RiseOfLegendsTextures.DiffuseMapRole, DiffusePath),
            new(RiseOfLegendsTextures.TeamColorMapRole, TeamPath),
        };
        var model = importer.ImportUnit(Binding(1f, textures), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.TeamColorMaskEmptyReason, entry.Reason);
        Assert.Equal(TeamPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);

        // The empty mask binds the diffuse texels directly, so the embedded
        // PNG decodes back to the diffuse pixels unchanged.
        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var source = Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
        var decoded = ImportedImageDecoder.Decode(source, fileSystem);
        Assert.Equal(new byte[] { 100, 50, 25, 255 }, decoded.RgbaPixels.ToArray());
    }

    [Fact]
    public void MissingTextures_ImportUntexturedPerMapWithDiagnostics()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, CleanModelBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var textures = new RiseOfLegendsUnitTexture[]
        {
            new(RiseOfLegendsTextures.DiffuseMapRole, DiffusePath),
            new(RiseOfLegendsTextures.NormalMapRole, NormalPath),
        };
        var model = importer.ImportUnit(Binding(1f, textures), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        Assert.Equal(2, diagnostics.Entries.Count);
        Assert.All(diagnostics.Entries, diagnostic =>
        {
            Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, diagnostic.Status);
            Assert.Equal(RiseOfLegendsModelImporter.TextureMissingReason, diagnostic.Reason);
            Assert.Equal(UnitKey, diagnostic.UnitKey);
        });
        Assert.Equal([DiffusePath, NormalPath], diagnostics.Entries.Select(entry => entry.Path).ToArray());

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var material = Assert.Single(mesh.Materials).PbrMetallicRoughness!;
        Assert.Null(material.BaseColorTexture);
        Assert.Null(material.NormalTexture);
    }

    [Fact]
    public void MalformedModel_ThrowsFailedDiagnosticWithoutModel()
    {
        var bytes = SyntheticBh3LegendsBuilder.Concat(CleanModelBytes(), new byte[] { 0xab });
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null)));
        Assert.Equal("coverage_mismatch", exception.Reason);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal("coverage_mismatch", entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
    }

    [Fact]
    public void UnknownChunk_ImportsFullyWithClassifiedDiagnostic()
    {
        var bytes = SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.MeshChunk(
                SyntheticBh3LegendsBuilder.PositionsChunk(SkinPositions),
                SyntheticBh3LegendsBuilder.NormalsChunk(SkinNormals.Take(5).Append(new Vector3(1f, 0f, 0f)).ToArray()),
                SyntheticBh3LegendsBuilder.UvChunk(RenderUvs),
                SyntheticBh3LegendsBuilder.IndexChunk(StoredIndices),
                SyntheticBh3LegendsBuilder.SkinReferenceChunk(SkinReferences),
                SyntheticBh3LegendsBuilder.SkinWeightChunk(SkinWeights),
                SyntheticBh3LegendsBuilder.UnknownChunk(SyntheticBh3LegendsBuilder.UnknownMeshChunkId, new byte[] { 1, 2, 3, 4 })),
            GoldenBoneNodes());

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RiseOfLegendsModelImporter(diagnostics);

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsModelImporter.UnknownChunkSkippedReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Contains("id 110", entry.Slot, StringComparison.Ordinal);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        Assert.Equal(4, mesh.Vertices.Count);
    }

    // ---- fixture composition -----------------------------------------------------------

    private static byte[] GoldenBoneNodes()
    {
        // Preorder: origin covers skin entries 0 to 1 (scale 2 stored), blade
        // covers 2 to 5 (scale 1.5 stored).
        return SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord("origin", 0, 2, OriginRotation, OriginTranslation, 2f, 0),
            SyntheticBh3LegendsBuilder.BoneNode(
                SyntheticBh3LegendsBuilder.BoneRecord("blade", 2, 4, IdentityRotation, BladeTranslation, 1.5f, 0)));
    }

    private static byte[] GoldenMeshChunk()
    {
        return SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(SkinPositions),
            SyntheticBh3LegendsBuilder.NormalsChunk(SkinNormals),
            SyntheticBh3LegendsBuilder.UvChunk(RenderUvs),
            SyntheticBh3LegendsBuilder.IndexChunk(StoredIndices),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk(SkinReferences),
            SyntheticBh3LegendsBuilder.SkinWeightChunk(SkinWeights));
    }

    private static byte[] GoldenModelBytes()
    {
        return SyntheticBh3LegendsBuilder.Model(GoldenMeshChunk(), GoldenBoneNodes());
    }

    /// <summary>
    /// The golden mesh with entry 5's zero normal replaced by (1, 0, 0), so
    /// tests that are not about the normal fallback import with no
    /// diagnostics at all.
    /// </summary>
    private static byte[] CleanModelBytes()
    {
        return CleanModelBytesWithUvs(RenderUvs);
    }

    private static byte[] CleanModelBytesWithUvs(params Vector2[] storedUvs)
    {
        var normals = SkinNormals.ToArray();
        normals[5] = new Vector3(1f, 0f, 0f);
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(SkinPositions),
            SyntheticBh3LegendsBuilder.NormalsChunk(normals),
            SyntheticBh3LegendsBuilder.UvChunk(storedUvs),
            SyntheticBh3LegendsBuilder.IndexChunk(StoredIndices),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk(SkinReferences),
            SyntheticBh3LegendsBuilder.SkinWeightChunk(SkinWeights));
        return SyntheticBh3LegendsBuilder.Model(mesh, GoldenBoneNodes());
    }

    // Asymmetric bind chain fixture: entry 0 belongs to the root bone, entries
    // 1 and 2 to the child bone; each render vertex maps one to one to its
    // entry.
    private static byte[] ChainModelBytes()
    {
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(ChainPositions),
            SyntheticBh3LegendsBuilder.NormalsChunk(ChainNormals),
            SyntheticBh3LegendsBuilder.UvChunk([new Vector2(0f, 0f), new Vector2(0.5f, 0.25f), new Vector2(1f, 1f)]),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk(0, 1, 2),
            SyntheticBh3LegendsBuilder.SkinWeightChunk(1f, 1f, 1f));
        var bones = SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord(
                "chainRoot",
                0,
                1,
                ChainParentRotationStored,
                ChainParentTranslationStored,
                1.75f,
                0),
            SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(
                "chainTip",
                1,
                2,
                ChainChildRotationStored,
                ChainChildTranslationStored,
                1.3f,
                0)));
        return SyntheticBh3LegendsBuilder.Model(mesh, bones);
    }

    /// <summary>
    /// A stored rig facing +X with the hand named "R" at source +Y and the
    /// hand named "L" at source -Y, both children of an identity root.
    /// </summary>
    private static byte[] ChiralityModelBytes()
    {
        var positions = new Vector3[] { new(2f, 0f, 0f), new(2f, 1f, -1f), new(2f, -1f, -1f) };
        var normals = new Vector3[] { new(1f, 0f, 0f), new(1f, 0f, 0f), new(1f, 0f, 0f) };
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(positions),
            SyntheticBh3LegendsBuilder.NormalsChunk(normals),
            SyntheticBh3LegendsBuilder.UvChunk([new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f)]),
            SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk(0, 1, 2),
            SyntheticBh3LegendsBuilder.SkinWeightChunk(1f, 1f, 1f));
        var bones = SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord(
                "Bip01",
                0,
                3,
                IdentityRotation,
                Vector3.Zero,
                1f,
                0),
            SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(
                "Bip01 R Hand",
                0,
                0,
                IdentityRotation,
                new Vector3(0f, 5.5f, 0f),
                1f,
                0)),
            SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(
                "Bip01 L Hand",
                0,
                0,
                IdentityRotation,
                new Vector3(0f, -5.5f, 0f),
                1f,
                0)));
        return SyntheticBh3LegendsBuilder.Model(mesh, bones);
    }

    // Stored outward fixture: two disjoint triangles whose vertex normals are
    // the normalized stored geometric normals in stored index order.
    private static readonly Vector3[] OutwardPositions =
    {
        new(0f, 0f, 0f),
        new(1f, 0f, 0f),
        new(0f, 1f, 0f),
        new(2f, 0f, 1f),
        new(2f, 1.5f, 0.5f),
        new(1f, 0.5f, 2.5f),
    };

    private static readonly Vector3[] OutwardNormals =
    {
        new(0f, 0f, 1f),
        new(0f, 0f, 1f),
        new(0f, 0f, 1f),
        new(0.845154f, 0.169031f, 0.507093f),
        new(0.845154f, 0.169031f, 0.507093f),
        new(0.845154f, 0.169031f, 0.507093f),
    };

    private static byte[] OutwardModelBytes()
    {
        return SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.MeshChunk(
                SyntheticBh3LegendsBuilder.PositionsChunk(OutwardPositions),
                SyntheticBh3LegendsBuilder.NormalsChunk(OutwardNormals),
                SyntheticBh3LegendsBuilder.UvChunk([
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(0f, 1f),
                    new Vector2(0.25f, 0.25f),
                    new Vector2(0.75f, 0.25f),
                    new Vector2(0.25f, 0.75f),
                ]),
                SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 3, 4, 5),
                SyntheticBh3LegendsBuilder.SkinReferenceChunk(0, 1, 2, 3, 4, 5),
                SyntheticBh3LegendsBuilder.SkinWeightChunk(1f, 1f, 1f, 1f, 1f, 1f)),
            SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(
                "origin",
                0,
                6,
                IdentityRotation,
                Vector3.Zero,
                1f,
                0)));
    }

    // Stored tangent fixture: two disjoint triangles with non-degenerate UVs
    // and vertex normals agreeing with the stored geometric normals, so the
    // generated frame is per triangle and unambiguous.
    private static readonly Vector3[] TangentPositions =
    {
        new(0f, 0f, 0f),
        new(1f, 0.25f, 0.5f),
        new(0.25f, 1f, -0.5f),
        new(3f, 0f, 1f),
        new(3.5f, 1.25f, 0.75f),
        new(3.25f, 0.5f, 2f),
    };

    private static readonly Vector3[] TangentNormals =
    {
        new(-0.485071f, 0.485071f, 0.727607f),
        new(-0.485071f, 0.485071f, 0.727607f),
        new(-0.485071f, 0.485071f, 0.727607f),
        new(0.924736f, -0.378415f, -0.042046f),
        new(0.924736f, -0.378415f, -0.042046f),
        new(0.924736f, -0.378415f, -0.042046f),
    };

    private static readonly Vector2[] TangentUvs =
    {
        new(0f, 0f),
        new(1f, 0f),
        new(0f, 1f),
        new(0.25f, 0.25f),
        new(0.75f, 0.25f),
        new(0.25f, 0.75f),
    };

    private static byte[] TangentModelBytes()
    {
        return SyntheticBh3LegendsBuilder.Model(
            SyntheticBh3LegendsBuilder.MeshChunk(
                SyntheticBh3LegendsBuilder.PositionsChunk(TangentPositions),
                SyntheticBh3LegendsBuilder.NormalsChunk(TangentNormals),
                SyntheticBh3LegendsBuilder.UvChunk(TangentUvs),
                SyntheticBh3LegendsBuilder.IndexChunk(0, 1, 2, 3, 4, 5),
                SyntheticBh3LegendsBuilder.SkinReferenceChunk(0, 1, 2, 3, 4, 5),
                SyntheticBh3LegendsBuilder.SkinWeightChunk(1f, 1f, 1f, 1f, 1f, 1f)),
            SyntheticBh3LegendsBuilder.BoneNode(SyntheticBh3LegendsBuilder.BoneRecord(
                "origin",
                0,
                6,
                IdentityRotation,
                Vector3.Zero,
                1f,
                0)));
    }

    /// <summary>
    /// A weighted mesh over the given skin arrays, references, weights, and
    /// bone trees, with the index chunk and UV chunk sized to the render
    /// vertex arrays.
    /// </summary>
    private static byte[] WeightedModel(
        IReadOnlyList<Vector3> positions,
        IReadOnlyList<Vector3> normals,
        IReadOnlyList<Vector2> storedUvs,
        ushort[] indices,
        uint[] references,
        float[] weights,
        params byte[][] boneTrees)
    {
        var mesh = SyntheticBh3LegendsBuilder.MeshChunk(
            SyntheticBh3LegendsBuilder.PositionsChunk(positions),
            SyntheticBh3LegendsBuilder.NormalsChunk(normals),
            SyntheticBh3LegendsBuilder.UvChunk(storedUvs),
            SyntheticBh3LegendsBuilder.IndexChunk(indices),
            SyntheticBh3LegendsBuilder.SkinReferenceChunk(references),
            SyntheticBh3LegendsBuilder.SkinWeightChunk(weights));
        return SyntheticBh3LegendsBuilder.Model(boneTrees.Prepend(mesh).ToArray());
    }

    /// <summary>A nested bone node chain whose records cover the given entry ranges in preorder.</summary>
    private static byte[] BoneChain(params (string Name, int Start, int Count)[] bones)
    {
        var tree = SyntheticBh3LegendsBuilder.BoneNode(
            SyntheticBh3LegendsBuilder.BoneRecord(
                bones[^1].Name,
                bones[^1].Start,
                bones[^1].Count,
                IdentityRotation,
                BladeTranslation,
                1f,
                0));
        for (var i = bones.Length - 2; i >= 0; i--)
        {
            tree = SyntheticBh3LegendsBuilder.BoneNode(
                SyntheticBh3LegendsBuilder.BoneRecord(bones[i].Name, bones[i].Start, bones[i].Count, IdentityRotation, BladeTranslation, 1f, 0),
                tree);
        }

        return tree;
    }

    /// <summary>Asserts one skinning slot against hand-written bone and weight literals.</summary>
    private static void AssertSlot(ImportedVertex vertex, int slot, uint boneIndex, float weight)
    {
        var (actualBone, actualWeight) = slot switch
        {
            0 => (vertex.BoneIndex0, vertex.BoneWeight0),
            1 => (vertex.BoneIndex1, vertex.BoneWeight1),
            2 => (vertex.BoneIndex2, vertex.BoneWeight2),
            _ => (vertex.BoneIndex3, vertex.BoneWeight3),
        };
        Assert.Equal(boneIndex, actualBone);
        Assert.True(MathF.Abs(actualWeight - weight) <= 1e-4f, $"slot {slot}: expected weight {weight}, actual {actualWeight}");
    }

    /// <summary>The four slot weights of a vertex must sum to 1.</summary>
    private static void AssertNormalized(ImportedVertex vertex)
    {
        var sum = vertex.BoneWeight0 + vertex.BoneWeight1 + vertex.BoneWeight2 + vertex.BoneWeight3;
        Assert.True(MathF.Abs(sum - 1f) <= 1e-5f, $"weights sum to {sum}");
    }

    private static RiseOfLegendsUnitBinding Binding(float scale, IReadOnlyList<RiseOfLegendsUnitTexture> textures)
    {
        return new RiseOfLegendsUnitBinding(UnitKey, ModelPath, "synth.fx", scale, textures);
    }

    private static void AssertClose3(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) <= 1e-4f, $"expected {expected}, actual {actual}");
    }
}
