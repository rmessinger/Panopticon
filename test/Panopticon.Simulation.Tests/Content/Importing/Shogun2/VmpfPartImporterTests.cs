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
    public void SkinnedPartBindsTwoInfluenceAndSingleInfluenceVerticesInModelSpace()
    {
        // Vertex 0: weight 204 (0.8), p0 = origin in bone 0 -> (1,0,0); p1 = (1,0,0) in bone 1 -> (0,1,0).
        //   Blend 0.8 * (1,0,0) + 0.2 * (0,1,0) = (0.8, 0.2, 0); engine (z, -x, y) = (0, -0.8, 0.2).
        // Vertex 1: weight 255, p0 = (1,0,0) in bone 1 -> (0,1,0); position1 (5,5,5) is ignored.
        //   Engine (0, 0, 1).
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ManClip, TwoBoneClip());
        fileSystem.AddFile(Path, SkinnedFile(new[]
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
        }, indices: new ushort[] { 0, 1, 1 }));

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        AssertNear(new Vector3(0.0f, -0.8f, 0.2f), mesh.Vertices[0].Position);
        AssertNear(new Vector3(0.0f, 0.0f, 1.0f), mesh.Vertices[1].Position);
        Assert.False(mesh.IsSkinned);
        AssertNearUv(new Vector2(0.5f, 0.75f), mesh.MeshParts[0].TextureCoordinates0![0]);
        AssertNearUv(new Vector2(0.0f, 1.0f), mesh.MeshParts[0].TextureCoordinates0![1]);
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
        AssertNearUv(new Vector2(0.0f, 1.0f), lod0.MeshParts[0].TextureCoordinates0![0]);

        var bonePart = (ImportedMesh)model.SubObjects[2].RenderObject;
        AssertNear(new Vector3(0, 0, 1), bonePart.Vertices[0].Position);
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
