#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Ron;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Install-free importer tests for the Rise of Nations BH3 model importer over wholly synthetic
/// in-memory fixtures (synthetic BH3 bytes plus synthetic TGA textures; no game file). Expected
/// values are hand-written literals composed independently of the builder and the reader.
/// Coverage: factory id and ImportModel contract; literal geometry, normals, raw-to-engine UVs
/// (u, 1 - v), rigid weights, bone order with duplicate names, reversed winding, and identity
/// inverse binds; the XML scale times the empirical RoN calibration as a root-bind scale and
/// root-bind translation product, with unchanged vertex and child bits, bind-pose world
/// positions equal to the original source world positions times the product, hierarchy-space
/// bounds scaling, and the root animation offset composition the C14c keys must satisfy;
/// texture binding as the normalized virtual XML path with the default decoder preserving alpha
/// and the provisional opaque policy; classified malformed, multipart, unknown-chunk,
/// missing-texture, and top-left-origin outcomes; zero quaternion and invalid scale rejection.
/// </summary>
public sealed class RonModelImporterTests
{
    private const string ModelPath = "art/synthetic_model.bh3";
    private const string TexturePath = "art/unit_base.tga";
    private const string UnitKey = "SYNTH-UNIT";

    // Independent literal of the measured RoN-to-engine landmark ratio: raw XML-scaled hoplite
    // ground-to-head pivot distance 35.643748 source units (XML scale 1.15) against the native
    // Generals AIRNGR_SKN/AIRNGR_SKL landmark 3.685690 engine units. Pinned to the importer
    // constant in the golden test so the two literals cannot drift.
    private const float Calibration = 0.103404f;

    // Stored triangle winding is reversed on import; both arrays below are
    // independent literals, and the reversed one is not derived from the stored one.
    private static readonly ushort[] StoredIndices = { 0, 1, 2, 0, 2, 3, 3, 4, 5, 5, 2, 1 };
    private static readonly ushort[] ReversedIndices = { 0, 2, 1, 0, 3, 2, 3, 5, 4, 5, 1, 2 };

    private static readonly Vector3[] Positions =
    {
        new(0.5f, -2.25f, 3.75f),
        new(1.5f, 2.5f, -3.5f),
        new(-4.5f, 5.5f, 6.5f),
        new(7.25f, -8.5f, 9.125f),
        new(-10.5f, 11f, -12.25f),
        new(13.5f, -14.75f, 15f),
    };

    private static readonly Vector3[] Normals =
    {
        new(1f, 0f, 0f),
        new(0f, -1f, 0f),
        new(0f, 0f, 1f),
        new(0.6f, 0.8f, 0f),
        new(-0.5f, 0f, -0.5f),
        new(0.25f, -0.5f, 0.75f),
    };

    private static readonly Vector2[] Uvs =
    {
        new(0f, 0f),
        new(1f, 0f),
        new(0.5f, 0.25f),
        new(1f, 1f),
        new(0.125f, 0.875f),
        new(0.75f, 0.5f),
    };

    // Expected imported UVs: both arrays are hand-written literals, the second not derived from
    // the first. The importer maps stored v once to 1 - v (u unchanged): v 0.25 imports as 0.75,
    // v 0.875 imports as 0.125, and the self-symmetric v 0.5 pair stays 0.5.
    private static readonly Vector2[] ImportedUvLiterals =
    {
        new(0f, 1f),
        new(1f, 1f),
        new(0.5f, 0.75f),
        new(1f, 0f),
        new(0.125f, 0.125f),
        new(0.75f, 0.5f),
    };

    // Rigid binding: bone ranges partition the six vertices in order.
    private static readonly int[] BoneOfVertex = { 0, 0, 1, 1, 2, 2 };

    private static readonly Quaternion IdentityRotation = new(0f, 0f, 0f, 1f);
    private static readonly Quaternion ArmRotation = new(0.5f, 0.5f, 0.5f, 0.5f);

    // Preorder: root, arm (dup label comes later), hand under arm, and the
    // zero-vertex second "arm" under root.
    private static readonly string[] BoneDisplayNames = { "root", "arm", "hand", "arm.3" };
    private static readonly int[] BoneParentIndices = { -1, 0, 1, 0 };

    private static readonly Vector3 RootTranslation = new(2f, -3f, 4f);
    private static readonly Vector3 ArmTranslation = new(5f, 6f, -7f);
    private static readonly Vector3 HandTranslation = new(-1.5f, 2.5f, -0.5f);
    private static readonly Vector3 DuplicateArmTranslation = new(8f, 0.5f, -2f);

    private static readonly Vector3 BoxMin = new(-10.5f, -14.75f, -12.25f);
    private static readonly Vector3 BoxMax = new(13.5f, 11f, 15f);

    [Fact]
    public void Factory_ResolvesRonBh3ImporterAndWiresDiagnostics()
    {
        Assert.Equal("RON_BH3", RonModelImporter.FormatId);

        var diagnostics = new ExternalImportDiagnostics();
        Assert.True(ExternalFormatFactory.TryCreateModelImporter(
            RonModelImporter.FormatId,
            new ExternalImporterOptions(GltfImportOptions.Default, null, diagnostics),
            out var importer));
        Assert.IsType<RonModelImporter>(importer);
        Assert.Equal(RonModelImporter.FormatId, importer!.Id);

        // The factory-provided sink receives the diagnostics of the factory-provided importer.
        Assert.Null(importer.ImportModel("art/absent.bh3", new AssetImportContext(new MemoryFileSystem(), null)));
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal("asset_missing", entry.Reason);
        Assert.Equal("art/absent.bh3", entry.Path);

        Assert.False(ExternalFormatFactory.TryCreateModelImporter(
            "RON_BHA",
            new ExternalImporterOptions(GltfImportOptions.Default, null, null),
            out var animationIdModelImporter));
        Assert.Null(animationIdModelImporter);
    }

    [Fact]
    public void ImportModel_NormalizesKeyAndReturnsNullForMissingOrInvalid()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        var importer = new RonModelImporter();

        // Backslash key: the model is named by the normalized forward-slash path.
        var model = importer.ImportModel(@"art\synthetic_model.bh3", new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Equal("art/synthetic_model.bh3", model!.Name);
        Assert.Equal(ImportedSkeletonOrigin.Embedded, model.SkeletonOrigin);

        var diagnostics = new ExternalImportDiagnostics();
        var sinkImporter = new RonModelImporter(diagnostics);
        Assert.Null(sinkImporter.ImportModel("art/absent.bh3", new AssetImportContext(fileSystem, null)));
        var missing = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, missing.Status);
        Assert.Equal("asset_missing", missing.Reason);
        Assert.Equal("art/absent.bh3", missing.Path);

        Assert.Null(importer.ImportModel(string.Empty, new AssetImportContext(fileSystem, null)));
        Assert.Null(importer.ImportModel("/rooted.bh3", new AssetImportContext(fileSystem, null)));

        Assert.Null(importer.ImportSkeleton(ModelPath, new AssetImportContext(fileSystem, null)));
    }

    [Fact]
    public void Golden_Import_MatchesIndependentLiterals()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Empty(diagnostics.Entries);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        Assert.Equal(ModelPath, model.SubObjects[0].FullName);
        Assert.Equal(0, model.SubObjects[0].ParentBoneIndex);
        Assert.True(mesh.IsSkinned);
        Assert.False(mesh.HasHouseColor);
        Assert.False(mesh.Hidden);
        Assert.False(mesh.CameraOriented);

        // Stored vertex data passes through unchanged: positions and normals are the hand-written
        // literals, triangle winding is the independently reversed literal, and each stored UV
        // imports exactly once as (u, 1 - v).
        Assert.Equal(6, mesh.Vertices.Count);
        Assert.Equal(12, mesh.Indices.Count);
        Assert.Equal(ReversedIndices, mesh.Indices);
        for (var i = 0; i < Positions.Length; i++)
        {
            AssertVertex(mesh.Vertices[i], Positions[i], Normals[i], (uint)BoneOfVertex[i]);
        }

        var part = Assert.Single(mesh.MeshParts);
        Assert.Equal(ImportedUvLiterals, part.TextureCoordinates0);
        Assert.Equal(Uvs.Length, part.TextureCoordinates0!.Count);
        for (var i = 0; i < Uvs.Length; i++)
        {
            Assert.Equal(Uvs[i].X, part.TextureCoordinates0[i].X);
        }

        Assert.Null(part.TextureCoordinates1);
        Assert.Equal(0u, part.StartIndex);
        Assert.Equal(12u, part.IndexCount);
        Assert.False(part.BlendEnabled);
        Assert.Equal(0, part.MaterialIndex);

        // Bones stay in preorder with parent indices from the fixture; the repeated "arm" label
        // is a display label only and gets the preorder index suffix. Inverse binds are identity
        // for every bone.
        Assert.Equal(4, model.Skeleton.Bones.Count);
        for (var i = 0; i < BoneDisplayNames.Length; i++)
        {
            Assert.Equal(BoneDisplayNames[i], model.Skeleton.Bones[i].Name);
            Assert.Equal(BoneParentIndices[i], model.Skeleton.Bones[i].ParentIndex);
            Assert.Equal(Matrix4x4.Identity, model.Skeleton.Bones[i].InverseBindMatrix);
        }

        // Unbound default: relative XML scale 1.0 times the RoN calibration. Z-up is preserved:
        // the root bind carries the calibrated translation (2, -3, 4) * Calibration and the
        // inverse convention on the stored quaternion verbatim, with no axis rotation; these
        // expectations are independent literals, not derived from RootAxisPitchRadians. Children
        // keep their raw stored translations and unscaled binds.
        Assert.Equal(Calibration, RonModelImporter.RonToEngineScale);
        Assert.Equal(0f, RonModelImporter.RootAxisPitchRadians);
        Assert.Equal(Calibration, model.Skeleton.Bones[0].BindScale);
        Assert.Equal(RootTranslation * Calibration, model.Skeleton.Bones[0].BindTranslation);
        Assert.Equal(new Quaternion(0f, 0f, 0f, 1f), model.Skeleton.Bones[0].BindRotation);
        Assert.Equal(new Quaternion(-0.5f, -0.5f, -0.5f, 0.5f), model.Skeleton.Bones[1].BindRotation);
        Assert.Equal(ArmTranslation, model.Skeleton.Bones[1].BindTranslation);
        Assert.Equal(1f, model.Skeleton.Bones[1].BindScale);
        Assert.Equal(new Quaternion(0f, 0f, 0f, 1f), model.Skeleton.Bones[2].BindRotation);
        Assert.Equal(HandTranslation, model.Skeleton.Bones[2].BindTranslation);
        Assert.Equal(1f, model.Skeleton.Bones[2].BindScale);
        Assert.Equal(DuplicateArmTranslation, model.Skeleton.Bones[3].BindTranslation);
        Assert.Equal(1f, model.Skeleton.Bones[3].BindScale);

        // Bounds are computed from the unchanged stored positions: exact literals.
        Assert.Equal(BoxMin, mesh.BoundingBox.Min);
        Assert.Equal(BoxMax, mesh.BoundingBox.Max);
        var center = (BoxMin + BoxMax) / 2f;
        Assert.Equal(center, mesh.BoundingSphere.Center);
        Assert.Equal(Vector3.Distance(center, BoxMax), mesh.BoundingSphere.Radius);

        // Unbound import: material stays provisional opaque with no base color texture.
        var material = Assert.Single(mesh.Materials);
        Assert.NotNull(material.PbrMetallicRoughness);
        Assert.Equal(RonModelImporter.RonProvisionalAlphaMode, material.PbrMetallicRoughness!.AlphaMode);
        Assert.Equal(ImportedAlphaMode.Opaque, RonModelImporter.RonProvisionalAlphaMode);
        Assert.Null(material.PbrMetallicRoughness.BaseColorTexture);
    }

    [Fact]
    public void UnitScale_PreservesVertexBits_ScalesRootMatrixAndHierarchyBox()
    {
        // XML scales 1, 1.15 (hoplite), 0.9 (Euro_MTank) stay relative factors over the RoN
        // calibration. Stored vertices keep their bits; the product lands once on the root bind
        // scale and root bind translation, so every bind-pose world position, origin included,
        // equals the original source world position times the product. Children keep raw stored
        // translations: the hierarchy applies the product exactly once, never twice.
        var scales = new[] { 1f, 1.15f, 0.9f };
        var models = new ImportedModel[scales.Length];
        var boxes = new AxisAlignedBoundingBox[scales.Length];
        var sourceWorlds = SourceWorldMatrices();

        for (var run = 0; run < scales.Length; run++)
        {
            var fileSystem = new MemoryFileSystem();
            fileSystem.AddFile(ModelPath, GoldenModelBytes());
            fileSystem.AddFile(TexturePath, OpaqueTextureBytes());
            var diagnostics = new ExternalImportDiagnostics();
            var importer = new RonModelImporter(diagnostics);

            var binding = new RonUnitBinding(
                UnitKey,
                ModelPath,
                ResolvedModelPath: null,
                TexturePath,
                ResolvedTexturePath: null,
                scales[run],
                Skeleton: null,
                Animations: [],
                BoundingVolumes: null,
                Events: []);
            models[run] = importer.ImportUnit(binding, new AssetImportContext(fileSystem, null))!;
            Assert.NotNull(models[run]);
            Assert.Empty(diagnostics.Entries);
            Assert.Equal(UnitKey, models[run]!.Name);
            Assert.Equal(UnitKey, models[run]!.Skeleton.Name);

            var mesh = Assert.IsType<ImportedMesh>(models[run]!.SubObjects[0].RenderObject);

            // Stored positions are untouched by the scale: exact bits across every run.
            for (var i = 0; i < Positions.Length; i++)
            {
                AssertVertex(mesh.Vertices[i], Positions[i], Normals[i], (uint)BoneOfVertex[i]);
            }

            // The root bind alone carries the product, on the scale and on the translation: the
            // S*R*T composition adds the root translation unscaled, so it is pre-multiplied.
            var product = scales[run] * Calibration;
            var root = models[run]!.Skeleton.Bones[0];
            Assert.Equal(product, root.BindScale);
            Assert.Equal(RootTranslation * product, root.BindTranslation);
            AssertBasisLength(root.BindLocalMatrix, product);

            // Children keep raw data: unscaled binds and the stored translations verbatim, so
            // nothing is scaled twice.
            for (var b = 1; b < 4; b++)
            {
                Assert.Equal(1f, models[run]!.Skeleton.Bones[b].BindScale);
            }

            Assert.Equal(ArmTranslation, models[run]!.Skeleton.Bones[1].BindTranslation);
            Assert.Equal(HandTranslation, models[run]!.Skeleton.Bones[2].BindTranslation);
            Assert.Equal(DuplicateArmTranslation, models[run]!.Skeleton.Bones[3].BindTranslation);

            // Full transform check, not only extents: each vertex's bind-pose world position and
            // every bone origin equal the original source world position times the product.
            var worlds = ImportedWorldMatrices(models[run]!.Skeleton);
            var expectedRootMatrix = Matrix4x4.CreateScale(product)
                * Matrix4x4.CreateFromQuaternion(new Quaternion(0f, 0f, 0f, 1f))
                * Matrix4x4.CreateTranslation(RootTranslation * product);
            Assert.Equal(expectedRootMatrix, worlds[0]);
            for (var i = 0; i < Positions.Length; i++)
            {
                var source = Vector3.Transform(Positions[i], sourceWorlds[BoneOfVertex[i]]);
                var actual = Vector3.Transform(mesh.Vertices[i].Position, worlds[BoneOfVertex[i]]);
                AssertClose3(source * product, actual);
            }

            for (var b = 1; b < worlds.Length; b++)
            {
                AssertClose3(sourceWorlds[b].Translation * product, worlds[b].Translation);
            }

            // The mesh's stored-space bounds never move with the scale.
            if (run > 0)
            {
                var firstMesh = Assert.IsType<ImportedMesh>(models[0]!.SubObjects[0].RenderObject);
                Assert.Equal(firstMesh.BoundingBox.Min, mesh.BoundingBox.Min);
                Assert.Equal(firstMesh.BoundingBox.Max, mesh.BoundingBox.Max);
            }

            boxes[run] = HierarchySpaceBox(models[run]!, mesh);
        }

        // Every hierarchy-space bound scales by the relative factor from the scale 1 run.
        AssertScaled(boxes[0], boxes[1], 1.15f);
        AssertScaled(boxes[0], boxes[2], 0.9f);

        // Root animation offset composition regression (the NifAnimationConverter
        // CreateTranslationOffset precedent, the contract C14c root keys must satisfy): a root
        // key pre-multiplied by the same product as the bind composes with the calibrated root
        // bind so the runtime offset collapses to the source-space offset, and the bind key
        // itself yields the exact zero offset (the rest pose).
        var hopliteRoot = models[1]!.Skeleton.Bones[0];
        Vector3 key = new(6f, 1f, -2f);
        var product1 = 1.15f * Calibration;
        var offset = Vector3.Transform(key * product1 - hopliteRoot.BindTranslation, Quaternion.Inverse(hopliteRoot.BindRotation)) / hopliteRoot.BindScale;
        var sourceOffset = Vector3.Transform(key - RootTranslation, Quaternion.Inverse(hopliteRoot.BindRotation));
        AssertClose3(sourceOffset, offset);

        var bindOffset = Vector3.Transform(RootTranslation * product1 - hopliteRoot.BindTranslation, Quaternion.Inverse(hopliteRoot.BindRotation)) / hopliteRoot.BindScale;
        Assert.Equal(Vector3.Zero, bindOffset);

        // Composing the offset through the calibrated root bind reproduces the source key at the
        // product: scaled keys, scaled bind translation, and bind scale cancel consistently.
        AssertClose3(key * product1, Vector3.Transform(offset, hopliteRoot.BindLocalMatrix));
    }

    [Fact]
    public void TextureBinding_UsesNormalizedXmlVirtualPathWithOpaquePbr()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        fileSystem.AddFile(TexturePath, OpaqueTextureBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        var model = importer.ImportUnit(Binding(scale: 1f), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        Assert.Empty(diagnostics.Entries);

        // The bound source is the normalized XML texture path, never a stem inferred from the
        // model ("synthetic_model" would not produce "unit_base").
        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var binding = Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture;
        Assert.NotNull(binding);
        Assert.Equal(ImportedImageSourceKind.VirtualPath, binding!.ImageSource.Kind);
        Assert.Equal(TexturePath, binding.ImageSource.VirtualPath);
        Assert.Equal(TexturePath, binding.ImageSource.DiagnosticName);
        Assert.Equal(0, binding.UvSet);
        Assert.Equal(ImportedTextureRole.BaseColor, binding.Role);
        Assert.Equal(ImportedChannelRemap.None, binding.ChannelRemap);
        Assert.Equal(RonModelImporter.RonProvisionalAlphaMode, Assert.Single(mesh.Materials).PbrMetallicRoughness!.AlphaMode);
    }

    [Fact]
    public void Texture_DecodedByDefaultDecoderPreservesAlpha_AndDiagnosticExactCountAndPath()
    {
        // One of the two texels carries alpha 128: alpha survives the default decode unchanged
        // and the provisional policy reports exactly that texel count with the texture path.
        var pixels = new (byte R, byte G, byte B, byte A)[] { (255, 0, 0, 255), (0, 255, 0, 128) };
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        fileSystem.AddFile(TexturePath, UncompressedTga32(pixels));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        var model = importer.ImportUnit(Binding(scale: 1f), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RonModelImporter.AlphaPolicyProvisionalReason, entry.Reason);
        Assert.Equal(TexturePath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("non_opaque_texels 1", entry.Slot);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        var source = Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture!.ImageSource;

        // The default image decoder reads the bound source back byte-exact, alpha included.
        var decoded = ImportedImageDecoder.Decode(source, fileSystem);
        Assert.Equal(2, decoded.Width);
        Assert.Equal(1, decoded.Height);
        Assert.Equal(
            new byte[]
            {
                255, 0, 0, 255,
                0, 255, 0, 128,
            },
            decoded.RgbaPixels.ToArray());
    }

    [Fact]
    public void MissingTexture_ImportsUntexturedWithDiagnostics()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        var model = importer.ImportUnit(Binding(scale: 1f), new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RonModelImporter.TextureMissingReason, entry.Reason);
        Assert.Equal(TexturePath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);

        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        Assert.Null(Assert.Single(mesh.Materials).PbrMetallicRoughness!.BaseColorTexture);
    }

    [Fact]
    public void TopLeftOriginTexture_ThrowsUnsupportedDiagnosticWithoutModel()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        fileSystem.AddFile(TexturePath, UncompressedTga32(OpaquePixels(), descriptor: 0x28));
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        // Unsupported textures throw: no model is returned for the bound unit.
        Assert.ThrowsAny<Exception>(() => importer.ImportUnit(Binding(scale: 1f), new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Unsupported, entry.Status);
        Assert.Equal("tga_origin_top_left", entry.Reason);
        Assert.Equal(TexturePath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
    }

    [Fact]
    public void MalformedCoverage_ThrowsFailedDiagnosticWithoutModel()
    {
        var bytes = SyntheticBh3Builder.Concat(GoldenModelBytes(), new byte[] { 0xab });
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        var exception = Assert.Throws<BigHugeGamesMalformedException>(
            () => importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null)));
        Assert.Equal("coverage_mismatch", exception.Reason);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal("coverage_mismatch", entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
    }

    [Fact]
    public void MultiPartRoot_ThrowsUnsupportedDiagnosticWithoutModel()
    {
        var secondPairNormals = new[] { new Vector3(0f, 0f, -1f), new Vector3(-0.6f, 0.8f, 0f), new Vector3(0.5f, 0.5f, 0.5f) };
        var secondMesh = SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(new[]
            {
                new Vector4(17.5f, -18.25f, 19f, 1f),
                new Vector4(20.5f, 21f, -22.5f, 1f),
                new Vector4(-23f, 24.5f, 25.25f, 1f),
            }),
            SyntheticBh3Builder.NormalsChunk(secondPairNormals),
            SyntheticBh3Builder.UvChunk(new[] { new Vector2(0.25f, 0.5f), new Vector2(0.5f, 0.75f), new Vector2(1f, 0.125f) }),
            SyntheticBh3Builder.IndexChunk((ushort)0, (ushort)1, (ushort)0));
        var bytes = SyntheticBh3Builder.Model(
            GoldenMeshChunk(),
            GoldenBoneNodes(),
            secondMesh,
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("second", 0, 3, IdentityRotation, new Vector3(7f, 8f, 9f))));

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        // The first pair is never imported as a partial single-pair model.
        var exception = Assert.Throws<BigHugeGamesUnsupportedException>(
            () => importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null)));
        Assert.Equal("multi_part_root", exception.Reason);

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Unsupported, entry.Status);
        Assert.Equal("multi_part_root", entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
    }

    [Fact]
    public void UnknownChunk_ImportsFullyWithClassifiedIdSizeDiagnostic()
    {
        var bytes = SyntheticBh3Builder.Model(
            SyntheticBh3Builder.MeshChunk(
                SyntheticBh3Builder.PositionsChunk(StoredPositions()),
                SyntheticBh3Builder.NormalsChunk(Normals),
                SyntheticBh3Builder.UvChunk(Uvs),
                SyntheticBh3Builder.IndexChunk(StoredIndices),
                SyntheticBh3Builder.Chunk(9, new byte[] { 1, 2, 3 })),
            GoldenBoneNodes());

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        var model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);

        // Offset 328: root header 8, mesh header 8, positions 108, normals 108, uvs 60, indices
        // 36. Size 11: the 8-byte header plus the 3-byte payload.
        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RonModelImporter.UnknownChunkSkippedReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Null(entry.UnitKey);
        Assert.Equal("chunk /0/1[0]/9[4] id 9 size 11", entry.Slot);

        // The mesh still imports fully.
        var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
        Assert.Equal(ReversedIndices, mesh.Indices);
        Assert.Equal(6, mesh.Vertices.Count);
    }

    [Fact]
    public void ZeroQuaternion_IsRejectedRatherThanBoundAsIdentity()
    {
        // The bone record carries the zero quaternion; a silent identity bind would hide the
        // malformed bind pose, so the import fails classified before any geometry is built.
        var bytes = SyntheticBh3Builder.Model(
            GoldenMeshChunk(),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("root", 0, 2, new Quaternion(0f, 0f, 0f, 0f), RootTranslation),
                SyntheticBh3Builder.BoneNode(
                    SyntheticBh3Builder.BoneRecord("arm", 2, 2, ArmRotation, ArmTranslation)),
                SyntheticBh3Builder.BoneNode(
                    SyntheticBh3Builder.BoneRecord("hand", 4, 2, IdentityRotation, HandTranslation))));

        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        Assert.Throws<InvalidDataException>(() => importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonModelImporter.BoneRotationInvalidReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal("bone 0 'root'", entry.Slot);
    }

    [Theory]
    [InlineData(-0.5f)]
    [InlineData(float.NaN)]
    public void InvalidScale_IsRejected(float scale)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, GoldenModelBytes());
        fileSystem.AddFile(TexturePath, OpaqueTextureBytes());
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new RonModelImporter(diagnostics);

        Assert.Throws<InvalidDataException>(() => importer.ImportUnit(Binding(scale), new AssetImportContext(fileSystem, null)));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, entry.Status);
        Assert.Equal(RonModelImporter.UnitScaleInvalidReason, entry.Reason);
        Assert.Equal(ModelPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
    }

    // ---- fixture composition -----------------------------------------------------------

    private static Vector4[] StoredPositions()
    {
        var stored = new Vector4[Positions.Length];
        for (var i = 0; i < Positions.Length; i++)
        {
            stored[i] = new Vector4(Positions[i], 1f);
        }

        return stored;
    }

    private static byte[] GoldenMeshChunk()
    {
        return SyntheticBh3Builder.MeshChunk(
            SyntheticBh3Builder.PositionsChunk(StoredPositions()),
            SyntheticBh3Builder.NormalsChunk(Normals),
            SyntheticBh3Builder.UvChunk(Uvs),
            SyntheticBh3Builder.IndexChunk(StoredIndices));
    }

    private static byte[] GoldenBoneNodes()
    {
        return SyntheticBh3Builder.BoneNode(
            SyntheticBh3Builder.BoneRecord("root", 0, 2, IdentityRotation, RootTranslation),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("arm", 2, 2, ArmRotation, ArmTranslation),
                SyntheticBh3Builder.BoneNode(
                    SyntheticBh3Builder.BoneRecord("hand", 4, 2, IdentityRotation, HandTranslation))),
            SyntheticBh3Builder.BoneNode(
                SyntheticBh3Builder.BoneRecord("arm", 4, 0, IdentityRotation, DuplicateArmTranslation)));
    }

    private static byte[] GoldenModelBytes()
    {
        return SyntheticBh3Builder.Model(GoldenMeshChunk(), GoldenBoneNodes());
    }

    private static RonUnitBinding Binding(float scale)
    {
        return new RonUnitBinding(
            UnitKey,
            ModelPath,
            ResolvedModelPath: null,
            TexturePath,
            ResolvedTexturePath: null,
            scale,
            Skeleton: null,
            Animations: [],
            BoundingVolumes: null,
            Events: []);
    }

    private static (byte R, byte G, byte B, byte A)[] OpaquePixels()
    {
        return new (byte, byte, byte, byte)[] { (255, 0, 0, 255), (0, 255, 0, 255) };
    }

    private static byte[] OpaqueTextureBytes()
    {
        return UncompressedTga32(OpaquePixels());
    }

    private static byte[] UncompressedTga32((byte R, byte G, byte B, byte A)[] topDownPixels, byte descriptor = 0x08)
    {
        // One row of uncompressed 32-bit truecolour, bottom-up origin; with height 1 the file
        // order equals the logical top-down order.
        var width = topDownPixels.Length;
        var bytes = new byte[18 + 4 * width];
        bytes[2] = 2; // uncompressed truecolour
        bytes[12] = (byte)width;
        bytes[14] = 1; // height
        bytes[16] = 32;
        bytes[17] = descriptor;
        for (var i = 0; i < width; i++)
        {
            var pixel = topDownPixels[i];
            bytes[18 + i * 4] = pixel.B;
            bytes[18 + i * 4 + 1] = pixel.G;
            bytes[18 + i * 4 + 2] = pixel.R;
            bytes[18 + i * 4 + 3] = pixel.A;
        }

        return bytes;
    }

    // ---- assertion helpers -------------------------------------------------------------

    private static void AssertVertex(ImportedVertex vertex, Vector3 position, Vector3 normal, uint boneIndex)
    {
        // Rigid skinning plus bit-exact passthrough of the stored geometry: the fixture floats
        // round-trip through the little-endian layout without change, so exact equality of the
        // same literals is equality of their bits.
        Assert.Equal(position.X, vertex.Position.X);
        Assert.Equal(position.Y, vertex.Position.Y);
        Assert.Equal(position.Z, vertex.Position.Z);
        Assert.Equal(normal, vertex.Normal);
        Assert.Equal(boneIndex, vertex.BoneIndex0);
        Assert.Equal(1f, vertex.BoneWeight0);
        Assert.Equal(0u, vertex.BoneIndex1);
        Assert.Equal(0u, vertex.BoneIndex2);
        Assert.Equal(0u, vertex.BoneIndex3);
        Assert.Equal(0f, vertex.BoneWeight1);
        Assert.Equal(0f, vertex.BoneWeight2);
        Assert.Equal(0f, vertex.BoneWeight3);
    }

    private static void AssertBasisLength(Matrix4x4 matrix, float expectedScale)
    {
        // Row-vector convention: the basis rows carry the uniform scale factor.
        AssertClose(expectedScale, MathF.Sqrt((matrix.M11 * matrix.M11) + (matrix.M12 * matrix.M12) + (matrix.M13 * matrix.M13)));
        AssertClose(expectedScale, MathF.Sqrt((matrix.M21 * matrix.M21) + (matrix.M22 * matrix.M22) + (matrix.M23 * matrix.M23)));
        AssertClose(expectedScale, MathF.Sqrt((matrix.M31 * matrix.M31) + (matrix.M32 * matrix.M32) + (matrix.M33 * matrix.M33)));
    }

    private static void AssertClose(float expected, float actual)
    {
        Assert.True(MathF.Abs(expected - actual) <= 1e-4f, $"expected {expected}, actual {actual}");
    }

    private static void AssertClose3(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) <= 1e-3f, $"expected {expected}, actual {actual}");
    }

    /// <summary>
    /// The original source composition from raw fixture literals: bone local S(1)*R*T with the
    /// stored translations and the importer's stored-quaternion inverse convention (the only pose
    /// definition available), composed local-then-parent in the row-vector convention.
    /// </summary>
    private static Matrix4x4[] SourceWorldMatrices()
    {
        var armRotation = Quaternion.Inverse(ArmRotation); // the importer's stored-quaternion inverse convention
        var root = Matrix4x4.CreateScale(1f) * Matrix4x4.CreateFromQuaternion(IdentityRotation) * Matrix4x4.CreateTranslation(RootTranslation);
        var arm = Matrix4x4.CreateScale(1f) * Matrix4x4.CreateFromQuaternion(armRotation) * Matrix4x4.CreateTranslation(ArmTranslation);
        var hand = Matrix4x4.CreateScale(1f) * Matrix4x4.CreateFromQuaternion(IdentityRotation) * Matrix4x4.CreateTranslation(HandTranslation);
        var duplicate = Matrix4x4.CreateScale(1f) * Matrix4x4.CreateFromQuaternion(IdentityRotation) * Matrix4x4.CreateTranslation(DuplicateArmTranslation);
        var armWorld = arm * root;
        return [root, armWorld, hand * armWorld, duplicate * root];
    }

    private static Matrix4x4[] ImportedWorldMatrices(ImportedSkeleton skeleton)
    {
        var bones = skeleton.Bones;
        var worlds = new Matrix4x4[bones.Count];
        for (var b = 0; b < bones.Count; b++)
        {
            worlds[b] = bones[b].ParentIndex < 0
                ? bones[b].BindLocalMatrix
                : bones[b].BindLocalMatrix * worlds[bones[b].ParentIndex];
        }

        return worlds;
    }

    private static AxisAlignedBoundingBox HierarchySpaceBox(ImportedModel model, ImportedMesh mesh)
    {
        // World position of each stored vertex under the bind pose: the bone's chain of local
        // bind matrices up to the scaled root.
        var bones = model.Skeleton.Bones;
        var worlds = new Matrix4x4[bones.Count];
        for (var b = 0; b < bones.Count; b++)
        {
            // Row-vector convention: the bone's local bind applies first, then the ancestors
            // (the ComposeWorld precedent in NifTransformConverter).
            worlds[b] = bones[b].ParentIndex < 0
                ? bones[b].BindLocalMatrix
                : bones[b].BindLocalMatrix * worlds[bones[b].ParentIndex];
        }

        var points = new Vector3[mesh.Vertices.Count];
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = Vector3.Transform(mesh.Vertices[i].Position, worlds[BoneOfVertex[i]]);
        }

        return AxisAlignedBoundingBox.CreateFromPoints(points);
    }

    private static void AssertScaled(AxisAlignedBoundingBox reference, AxisAlignedBoundingBox scaled, float factor)
    {
        // The uniform root scale left-multiplies every bone world matrix, so the hierarchy-space
        // box size scales by the factor exactly; the box position may sit anywhere the root
        // translation convention puts it. Magnitudes reach a few dozen units, so a 1e-2 absolute
        // tolerance is 0.02 percent.
        var referenceSize = reference.Max - reference.Min;
        var scaledSize = scaled.Max - scaled.Min;
        Assert.True(MathF.Abs(scaledSize.X - (referenceSize.X * factor)) <= 1e-2f, $"Size.X {scaledSize.X} != {referenceSize.X * factor}");
        Assert.True(MathF.Abs(scaledSize.Y - (referenceSize.Y * factor)) <= 1e-2f, $"Size.Y {scaledSize.Y} != {referenceSize.Y * factor}");
        Assert.True(MathF.Abs(scaledSize.Z - (referenceSize.Z * factor)) <= 1e-2f, $"Size.Z {scaledSize.Z} != {referenceSize.Z * factor}");
    }
}
