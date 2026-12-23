using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

public sealed class VmpfPartImporterTests
{
    private const string Path = "variantmodels/unitparts/test/mesh.variant_part_mesh";
    private const string ManClip = "animations/shogun_animation/battle/men/reference/shogun2_tpose.anim";
    private const string Stem = "variantmodels/unitparts/horse/_horseparts/chestnut/texture";
    private const float Tolerance = 0.001f;

    private static readonly byte[] Flat = { 128, 128, 255 };

    /// <summary>
    /// Two-bone clip at frame 0: bone 0 is a root translated to (1,0,0) with identity rotation; bone 1 is a
    /// root rotated 90 degrees about Z with no translation. World 0 = T(1,0,0); world 1 = Rz(90).
    /// </summary>
    private static byte[] TwoBoneClip()
    {
        return SyntheticAnimBuilder.Build(
            new[] { ("bone0", -1), ("bone1", -1) },
            new[]
            {
                new[]
                {
                    (new Vector3(1, 0, 0), Quaternion.Identity),
                    (Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2.0f)),
                },
            });
    }

    [Fact]
    public void SkinnedPartKeepsInfluencePositionsInModelSpaceAtBind()
    {
        // Vertex 0: weight 204 (0.8), p0 = origin in bone 0 -> model (1,0,0) -> engine (0,-1,0);
        //   p1 = (1,0,0) in bone 1 -> model (0,1,0) -> engine (0,0,1). Blend 0.8 / 0.2 gives (0,-0.8,0.2).
        // Vertex 1: weight 255, p0 = (1,0,0) in bone 1 -> engine (0,0,1); position1 (5,5,5) is ignored.
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(TwoVertices(), indices: new ushort[] { 0, 1, 1 }));

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        Assert.True(mesh.IsSkinned);
        AssertNear(new Vector3(0.0f, -1.0f, 0.0f), mesh.Vertices[0].Position);
        AssertNear(new Vector3(0.0f, 0.0f, 1.0f), mesh.Vertices[0].SecondaryPosition!.Value);
        AssertNear(new Vector3(0.0f, 0.0f, 1.0f), mesh.Vertices[1].Position);
        AssertNearUv(new Vector2(0.5f, 0.75f), mesh.MeshParts[0].TextureCoordinates0![0]);
        AssertNearUv(new Vector2(0.0f, 1.0f), mesh.MeshParts[0].TextureCoordinates0![1]);
        Assert.Null(mesh.Vertices[1].SecondaryPosition);
    }

    [Fact]
    public void SingleInfluenceVertexBindsWeightOneToItsBone()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(new[] { SingleInfluence(1) }, new ushort[] { 0, 0, 0 }));

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        var vertex = mesh.Vertices[0];
        Assert.True(mesh.IsSkinned);
        Assert.Equal(ImportedSkeletonOrigin.Embedded, model.SkeletonOrigin);
        Assert.Equal(2, model.Skeleton.Bones.Count);
        Assert.Equal(1u, vertex.BoneIndex0);
        Assert.Equal(1.0f, vertex.BoneWeight0);
        Assert.Equal(0.0f, vertex.BoneWeight1);
        Assert.Null(vertex.SecondaryPosition);
    }

    [Fact]
    public void TwoInfluenceVertexSplitsWeightsAndSetsSecondaryPosition()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(TwoVertices(), indices: new ushort[] { 0, 1, 1 }));

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var vertex = ((ImportedMesh)model!.SubObjects.Single().RenderObject).Vertices[0];
        Assert.Equal(0u, vertex.BoneIndex0);
        Assert.Equal(1u, vertex.BoneIndex1);
        AssertWithin(204.0f / 255.0f, vertex.BoneWeight0, 1e-6f);
        AssertWithin(1.0f - 204.0f / 255.0f, vertex.BoneWeight1, 1e-6f);
        AssertWithin(1.0f, vertex.BoneWeight0 + vertex.BoneWeight1, 1e-6f);
        Assert.NotNull(vertex.SecondaryPosition);
    }

    [Fact]
    public void SkinningAtBindReproducesInfluencePositionsAndTheStaticBlend()
    {
        var clip = AnimFile.Read(new MemoryStream(TwoBoneClip()), ManClip);
        var skeleton = Shogun2SkeletonImporter.CreateSkeleton("man_shogun", clip);
        var worlds = SyntheticVmpfBuilder.BindWorlds(skeleton);
        var skinnedBytes = SkinnedFile(TwoVertices(), indices: new ushort[] { 0, 1, 1 });
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, skinnedBytes);

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        var oracle = VmpfFile.Read(new MemoryStream(skinnedBytes), Path).Parts[0].GetBindPose(clip.ComputeWorldTransforms(0));
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var vertex = mesh.Vertices[i];
            AssertNear(vertex.Position, SyntheticVmpfBuilder.SkinPoint(skeleton, worlds, vertex.BoneIndex0, vertex.Position), 1e-4f);
            if (vertex.SecondaryPosition is { } secondary)
            {
                AssertNear(secondary, SyntheticVmpfBuilder.SkinPoint(skeleton, worlds, vertex.BoneIndex1, secondary), 1e-4f);
            }

            var blended = SyntheticVmpfBuilder.SkinVertex(skeleton, worlds, vertex);
            AssertNear(Shogun2AxisSystem.ToEnginePosition(oracle.Positions[i]), blended, 1e-4f);
        }
    }

    [Fact]
    public void PosedFrameMovesSkinnedVerticesWhileBindStaysFixed()
    {
        // Frame 1 rotates bone 1 from 90 to 180 degrees about Z; bone 0 is unchanged.
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneTwoFrameClip());
        fileSystem.AddFile(Path, SkinnedFile(TwoVertices(), indices: new ushort[] { 0, 1, 1 }));
        var context = new AssetImportContext(fileSystem, null);

        var model = new Rmv2ModelImporter().ImportModel(Path, context);
        var animation = new Shogun2AnimationImporter().ImportAnimation(ManClip, context);

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        var bindWorlds = SyntheticVmpfBuilder.ComposeRuntimeWorlds(animation!, model.Skeleton, 0);
        var posedWorlds = SyntheticVmpfBuilder.ComposeRuntimeWorlds(animation!, model.Skeleton, 1);
        var maxMove = 0.0f;
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var bind = SyntheticVmpfBuilder.SkinVertex(model.Skeleton, bindWorlds, mesh.Vertices[i]);
            var posed = SyntheticVmpfBuilder.SkinVertex(model.Skeleton, posedWorlds, mesh.Vertices[i]);
            Assert.True(float.IsFinite(posed.X) && float.IsFinite(posed.Y) && float.IsFinite(posed.Z));
            maxMove = MathF.Max(maxMove, Vector3.Distance(bind, posed));
        }

        Assert.True(maxMove > 0.01f, $"max displacement {maxMove}");
        AssertNear(new Vector3(0.0f, -1.0f, 0.0f), mesh.Vertices[0].Position);
    }

    [Fact]
    public void SkinnedPartRequiresInfluenceBonesWithinTheClip()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        var spec = new SkinnedVertexSpec
        {
            Position0 = new Vector3(1, 0, 0),
            Position1 = new Vector3(1, 0, 0),
            Normal0 = Flat,
            Normal1 = Flat,
            Bone0 = 0,
            Bone1 = 7,
            Weight0 = 128,
            Tangent0 = Flat,
            Binormal0 = Flat,
            Tangent1 = Flat,
            Binormal1 = Flat,
        };
        fileSystem.AddFile(Path, SkinnedFile(new[] { spec }, new ushort[] { 0, 0, 0 }));

        var ex = Assert.Throws<InvalidDataException>(() =>
            new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null)));

        Assert.Contains("part 0", ex.Message);
        Assert.Contains("vertex 0", ex.Message);
        Assert.Contains("bone 7", ex.Message);
    }

    [Fact]
    public void WindingIsReversedOnImportAndTriangleIndicesFlip()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(new[] { SingleInfluence(0), SingleInfluence(1), SingleInfluence(0) }, new ushort[] { 0, 1, 2 }));

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        Assert.Equal(new ushort[] { 0, 2, 1 }, mesh.Indices.ToArray());
    }

    [Fact]
    public void UnmappedSkeletonFailsWithNamedMessage()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Path, SkinnedFile(new[] { SingleInfluence(0) }, new ushort[] { 0, 0, 0 }, skeleton: "campaign_ship"));

        var ex = Assert.Throws<NotSupportedException>(() =>
            new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null)));

        Assert.Contains("no reference clip mapped for skeleton 'campaign_ship'", ex.Message);
    }

    [Fact]
    public void Version0SkinnedPartWithoutSkeletonNameFails()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Path, SkinnedFile(new[] { SingleInfluence(0) }, new ushort[] { 0, 0, 0 }, version: 0));

        var ex = Assert.Throws<NotSupportedException>(() =>
            new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null)));

        Assert.Contains("version 0 skinned part has no skeleton name", ex.Message);
    }

    [Fact]
    public void BoneIndexBeyondClipFailsWithPathPartVertexAndBone()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        var spec = SingleInfluence(5);
        fileSystem.AddFile(Path, SkinnedFile(new[] { spec }, new ushort[] { 0, 0, 0 }));

        var ex = Assert.Throws<InvalidDataException>(() =>
            new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null)));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("part 0", ex.Message);
        Assert.Contains("vertex 0", ex.Message);
        Assert.Contains("bone 5", ex.Message);
    }

    [Fact]
    public void ImportPartWithExplicitStemBindsCompleteEditionSet()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(new[] { SingleInfluence(0) }, new ushort[] { 0, 0, 0 }));
        fileSystem.AddFile(Stem + "_basecolor.dds", new byte[] { 0 });
        fileSystem.AddFile(Stem + "_mra.dds", new byte[] { 0 });
        fileSystem.AddFile(Stem + "_normal.dds", new byte[] { 0 });

        var model = new Rmv2ModelImporter().ImportPart(Path, Stem, new AssetImportContext(fileSystem, null));

        var material = Assert.Single(((ImportedMesh)model!.SubObjects.Single().RenderObject).Materials);
        var pbr = material.PbrMetallicRoughness!;
        Assert.Equal(Stem + "_basecolor.dds", pbr.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.Equal(Stem + "_mra.dds", pbr.MetallicRoughnessTexture!.ImageSource.VirtualPath);
        Assert.Equal(ImportedChannelRemap.NormalXInAlphaYInGreen, pbr.NormalTexture!.ChannelRemap);
    }

    [Fact]
    public void ImportPartRejectsStemsWithBackslashesOrExtension()
    {
        var importer = new Rmv2ModelImporter();
        var context = new AssetImportContext(new MemoryFileSystem(), null);

        Assert.Throws<ArgumentException>(() => importer.ImportPart(Path, @"variantmodels\tex\texture", context));
        Assert.Throws<ArgumentException>(() => importer.ImportPart(Path, "tex/texture.dds", context));
    }

    [Fact]
    public void Format0PartImportsPositionsAsStoredWithAxisConversionAndNote()
    {
        var fileSystem = new MemoryFileSystem();
        var vertex = SyntheticVmpfBuilder.RigidVertex(new Vector3(1, 2, 3), Flat, Flat, Flat, Vector2.Zero);
        fileSystem.AddFile(Path, SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 0,
            Parts = new[] { new SyntheticVmpfPart { VertexBlock = vertex, Indices = new ushort[] { 0, 0, 0 } } },
        }));

        var importer = new Rmv2ModelImporter();
        var model = importer.ImportModel(Path, new AssetImportContext(fileSystem, null));

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        AssertNear(new Vector3(3, -1, 2), mesh.Vertices[0].Position);
        Assert.False(mesh.IsSkinned);
        Assert.Equal(ImportedSkeletonOrigin.Default, model.SkeletonOrigin);
        Assert.Equal("[Default]", model.Skeleton.Name);
        Assert.Contains(importer.Diagnostics.Notes, n => n.Contains("stored"));
    }

    [Fact]
    public void PartMaterialIsAlphaMaskedAtVariantCutoff()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(new[] { SingleInfluence(0) }, new ushort[] { 0, 0, 0 }));
        fileSystem.AddFile(Stem + "_basecolor.dds", new byte[] { 0 });

        var model = new Rmv2ModelImporter().ImportPart(Path, Stem, new AssetImportContext(fileSystem, null));

        var pbr = Assert.Single(((ImportedMesh)model!.SubObjects.Single().RenderObject).Materials).PbrMetallicRoughness!;
        Assert.Equal(ImportedAlphaMode.Mask, pbr.AlphaMode);
        Assert.Equal(128f / 255f, pbr.AlphaCutoff);
    }

    [Fact]
    public void PartMaterialFromLegacyDiffuseIsAlphaMasked()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(new[] { SingleInfluence(0) }, new ushort[] { 0, 0, 0 }));
        fileSystem.AddFile(Stem + "_diffuse.dds", new byte[] { 0 });

        var model = new Rmv2ModelImporter().ImportPart(Path, Stem, new AssetImportContext(fileSystem, null));

        var pbr = Assert.Single(((ImportedMesh)model!.SubObjects.Single().RenderObject).Materials).PbrMetallicRoughness!;
        Assert.NotNull(pbr.BaseColorTexture);
        Assert.Equal(ImportedAlphaMode.Mask, pbr.AlphaMode);
        Assert.Equal(128f / 255f, pbr.AlphaCutoff);
    }

    [Fact]
    public void Format0UvImportsAsStoredUWithVFlippedForEngineSampling()
    {
        // Stored uv is top-origin; the imported uv is (u, 1 - v) because the PBR shader flips v on every sample.
        var fileSystem = new MemoryFileSystem();
        var block = SyntheticVmpfBuilder.ConcatBlocks(
            SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, Flat, Flat, Flat, new Vector2(0.25f, 0.1f)),
            SyntheticVmpfBuilder.RigidVertex(Vector3.UnitX, Flat, Flat, Flat, new Vector2(0.5f, 0.2f)),
            SyntheticVmpfBuilder.RigidVertex(Vector3.UnitY, Flat, Flat, Flat, new Vector2(0.75f, 0.9f)));
        fileSystem.AddFile(Path, SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 0,
            Parts = new[] { new SyntheticVmpfPart { VertexBlock = block, Indices = new ushort[] { 0, 1, 2 } } },
        }));

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var uvs = ((ImportedMesh)model!.SubObjects.Single().RenderObject).MeshParts[0].TextureCoordinates0!;
        AssertNearUv(new Vector2(0.25f, 0.9f), uvs[0]);
        AssertNearUv(new Vector2(0.5f, 0.8f), uvs[1]);
        AssertNearUv(new Vector2(0.75f, 0.1f), uvs[2]);
    }

    [Fact]
    public void Format2GroupsLodPartsAndPlacesBoneLessPartsInModelSpace()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, NamedFile(new[]
        {
            Named("ashi_lod1", -1, new Vector3(9, 9, 9)),
            Named("ashi_lod0", -1, new Vector3(1, 0, 0)),
            Named("Other", -1, new Vector3(0, 0, 0)),
            Named("bone_part", 1, new Vector3(1, 0, 0)),
            Named("plain_mesh", -1, new Vector3(2, 0, 0)),
        }));

        var importer = new Rmv2ModelImporter();
        var model = importer.ImportModel(Path, new AssetImportContext(fileSystem, null));

        Assert.Equal(
            new[] { $"{Path}.1.ashi_lod0", $"{Path}.2.Other", $"{Path}.3.bone_part", $"{Path}.4.plain_mesh" },
            model!.SubObjects.Select(s => s.FullName).ToArray());

        var lod0 = (ImportedMesh)model.SubObjects[0].RenderObject;
        AssertNear(new Vector3(0, -1, 0), lod0.Vertices[0].Position);
        Assert.False(lod0.IsSkinned);
        Assert.Equal(ImportedSkeletonOrigin.Default, model.SkeletonOrigin);
        AssertNearUv(new Vector2(0.0f, 1.0f), lod0.MeshParts[0].TextureCoordinates0![0]);

        var bonePart = (ImportedMesh)model.SubObjects[2].RenderObject;
        AssertNear(new Vector3(0, 0, 1), bonePart.Vertices[0].Position);
        Assert.False(bonePart.IsSkinned);
    }

    /// <summary>Vertex 0: two influences, weight 0.8 on bone 0 and 0.2 on bone 1. Vertex 1: single influence on bone 1.</summary>
    private static SkinnedVertexSpec[] TwoVertices()
    {
        return new[]
        {
            new SkinnedVertexSpec
            {
                Position0 = Vector3.Zero,
                Position1 = new Vector3(1, 0, 0),
                Uv = new Vector2(0.5f, 0.25f),
                Normal0 = Flat,
                Normal1 = Flat,
                Bone0 = 0,
                Bone1 = 1,
                Weight0 = 204,
                Tangent0 = Flat,
                Binormal0 = Flat,
                Tangent1 = Flat,
                Binormal1 = Flat,
            },
            new SkinnedVertexSpec
            {
                Position0 = new Vector3(1, 0, 0),
                Position1 = new Vector3(5, 5, 5),
                Uv = Vector2.Zero,
                Normal0 = Flat,
                Normal1 = Flat,
                Bone0 = 1,
                Bone1 = 0,
                Weight0 = 255,
                Tangent0 = Flat,
                Binormal0 = Flat,
                Tangent1 = Flat,
                Binormal1 = Flat,
            },
        };
    }

    /// <summary>Same bind as <see cref="TwoBoneClip"/> with a second frame in which bone 1 is rotated 180 degrees about Z.</summary>
    private static byte[] TwoBoneTwoFrameClip()
    {
        var root = new Vector3(1, 0, 0);
        return SyntheticAnimBuilder.Build(
            new[] { ("bone0", -1), ("bone1", -1) },
            new[]
            {
                new[]
                {
                    (root, Quaternion.Identity),
                    (Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2.0f)),
                },
                new[]
                {
                    (root, Quaternion.Identity),
                    (Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI)),
                },
            });
    }

    private static void AssertWithin(float expected, float actual, float tolerance)
    {
        Assert.InRange(actual, expected - tolerance, expected + tolerance);
    }

    [Fact]
    public void NamedPathBakesFrameZeroBoneWorldAndKeepsDefaultParent()
    {
        // Existing ImportModel path: stored (1,0,0) in bone 1 (Rz 90) bakes to (0,1,0), engine (0,0,1).
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, NamedFile(new[] { NamedMulti("rigid_equip_Yari_lod01", 1, Vector3.UnitX) }));

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var sub = model!.SubObjects.Single();
        Assert.Equal(0, sub.ParentBoneIndex);
        AssertNear(new Vector3(0, 0, 1), ((ImportedMesh)sub.RenderObject).Vertices[0].Position);
    }

    [Fact]
    public void NamedPropImportsStoredPositionsInBoneSpaceWithReferenceSkeleton()
    {
        // Stored (1,0,0) stays unbaked: engine (0,-1,0), not the bone 1 world position (0,0,1).
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, NamedFile(new[] { NamedMulti("rigid_equip_Yari_lod01", 1, Vector3.UnitX) }));

        var model = VmpfPartImporter.ImportNamedProp(Path, "Yari", null, new AssetImportContext(fileSystem, null), new Shogun2ImportDiagnostics());

        Assert.Equal(2, model!.Skeleton.Bones.Count);
        var sub = model.SubObjects.Single();
        Assert.Equal(1, sub.ParentBoneIndex);
        AssertNear(new Vector3(0, -1, 0), ((ImportedMesh)sub.RenderObject).Vertices[0].Position);
    }

    [Fact]
    public void NamedPropSelectsLowestLodPartWithMostVertices()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, NamedFile(new[]
        {
            NamedMulti("rigid_equip_Yari_lod02", 1, Vector3.UnitX, Vector3.UnitY),
            NamedMulti("rigid_equip_Yari_lod1", 1, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.One),
            NamedMulti("rigid_equip_Yari_lod3", 1, Vector3.UnitX),
            NamedMulti("rigid_equip_Long_yari_lod0", 1, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.One, Vector3.Zero, Vector3.UnitX),
        }));

        var model = VmpfPartImporter.ImportNamedProp(Path, "Yari", null, new AssetImportContext(fileSystem, null), new Shogun2ImportDiagnostics());

        // Matched parts hold 2, 4 and 1 vertices at LODs 2, 1 and 3. LOD 1 is the highest detail and the largest.
        var sub = Assert.Single(model!.SubObjects);
        Assert.Equal($"{Path}.1.rigid_equip_Yari_lod1", sub.FullName);
        Assert.Equal(4, ((ImportedMesh)sub.RenderObject).Vertices.Count);
    }

    [Theory]
    [InlineData("rigid_equip_Yari_lod01", "yari")]
    [InlineData("rigid_equip_Yari_lod1", "YARI")]
    [InlineData("rigid_equip_Yari_lod01", "Yari")]
    public void NamedPropMatchesCaseInsensitivelyAndBothLodSpellings(string partName, string propName)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, NamedFile(new[] { NamedMulti(partName, 1, Vector3.UnitX) }));

        var model = VmpfPartImporter.ImportNamedProp(Path, propName, null, new AssetImportContext(fileSystem, null), new Shogun2ImportDiagnostics());

        Assert.Equal(1, Assert.Single(model!.SubObjects).ParentBoneIndex);
    }

    [Fact]
    public void NamedPropWithNoMatchReturnsNullAndWarns()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Path, NamedFile(new[] { NamedMulti("rigid_equip_Yari_lod01", 1, Vector3.UnitX) }));
        var diagnostics = new Shogun2ImportDiagnostics();

        var model = VmpfPartImporter.ImportNamedProp(Path, "Missing", null, new AssetImportContext(fileSystem, null), diagnostics);

        Assert.Null(model);
        Assert.Contains(diagnostics.Warnings, w => w.Contains("no prop 'Missing'", StringComparison.Ordinal));
    }

    [Fact]
    public void NamedPropFromMissingFileReturnsNull()
    {
        var model = VmpfPartImporter.ImportNamedProp(Path, "Yari", null, new AssetImportContext(new MemoryFileSystem(), null), new Shogun2ImportDiagnostics());

        Assert.Null(model);
    }

    [Fact]
    public void NamedPropWithoutBoneThrows()
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, NamedFile(new[] { NamedMulti("rigid_equip_Yari_lod01", -1, Vector3.UnitX) }));

        Assert.Throws<InvalidDataException>(() =>
            VmpfPartImporter.ImportNamedProp(Path, "Yari", null, new AssetImportContext(fileSystem, null), new Shogun2ImportDiagnostics()));
    }

    private static SyntheticVmpfPart NamedMulti(string name, int bone, params Vector3[] positions)
    {
        return new SyntheticVmpfPart
        {
            Name = name,
            Bone = bone,
            VertexBlock = SyntheticVmpfBuilder.ConcatBlocks(
                positions.Select(p => SyntheticVmpfBuilder.RigidVertex(p, Flat, Flat, Flat, Vector2.Zero)).ToArray()),
            Indices = new ushort[] { 0, 0, 0 },
        };
    }

    private static SkinnedVertexSpec SingleInfluence(byte bone)
    {
        return new SkinnedVertexSpec
        {
            Position0 = new Vector3(1, 0, 0),
            Normal0 = Flat,
            Normal1 = Flat,
            Bone0 = bone,
            Bone1 = 0,
            Weight0 = 255,
            Tangent0 = Flat,
            Binormal0 = Flat,
            Tangent1 = Flat,
            Binormal1 = Flat,
        };
    }

    private static byte[] SkinnedFile(
        SkinnedVertexSpec[] vertices,
        ushort[] indices,
        string skeleton = "man_shogun",
        uint version = 3)
    {
        var block = SyntheticVmpfBuilder.ConcatBlocks(
            vertices.Select(v => SyntheticVmpfBuilder.SkinnedVertex(v, version)).ToArray());
        return SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Version = version,
            VertexFormat = 1,
            SkeletonName = skeleton,
            Parts = new[]
            {
                new SyntheticVmpfPart { VertexBlock = block, Indices = indices },
            },
        });
    }

    private static SyntheticVmpfPart Named(string name, int bone, Vector3 position)
    {
        return new SyntheticVmpfPart
        {
            Name = name,
            Bone = bone,
            VertexBlock = SyntheticVmpfBuilder.RigidVertex(position, Flat, Flat, Flat, Vector2.Zero),
            Indices = new ushort[] { 0, 0, 0 },
        };
    }

    private static byte[] NamedFile(SyntheticVmpfPart[] parts)
    {
        return SyntheticVmpfBuilder.Build(new SyntheticVmpfFile
        {
            Version = 3,
            VertexFormat = 2,
            SkeletonName = "man_shogun",
            Parts = parts,
        });
    }

    private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = Tolerance)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        Assert.InRange(actual.Z, expected.Z - tolerance, expected.Z + tolerance);
    }

    private static void AssertNearUv(Vector2 expected, Vector2 actual)
    {
        Assert.InRange(actual.X, expected.X - Tolerance, expected.X + Tolerance);
        Assert.InRange(actual.Y, expected.Y - Tolerance, expected.Y + Tolerance);
    }
}
