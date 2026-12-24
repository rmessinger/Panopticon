using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

public sealed class Rmv2ModelImporterTests
{
    private const string Path = @"rigidmodels\test\synthetic.rigid_model_v2";

    private const string ClipPath = @"rigidmodels\test\synthetic.anim";

    private static readonly Vector3 BoneOffset = new(0.0f, 0.712f, 0.0f);

    [Fact]
    public void MissingFile_ReturnsNull()
    {
        var importer = new Rmv2ModelImporter();

        Assert.Null(importer.ImportModel(Path, new AssetImportContext(new MemoryFileSystem(), null)));
        Assert.Null(importer.ImportModel(string.Empty, new AssetImportContext(new MemoryFileSystem(), null)));
        Assert.Null(importer.ImportSkeleton(Path, new AssetImportContext(new MemoryFileSystem(), null)));
        Assert.Equal("RMV2", importer.Id);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(2u)]
    public void ImportsStaticModelWithConvertedGeometry(uint version)
    {
        var mesh = TriangleMesh(version);
        var bytes = SyntheticRmv2Builder.Build(version, "skel", new[] { mesh });

        var importer = new Rmv2ModelImporter();
        var model = importer.ImportModel(Path, Context(bytes));

        Assert.NotNull(model);
        Assert.Equal(ImportedSkeletonOrigin.Default, model!.SkeletonOrigin);
        Assert.Equal("[Default]", model.Skeleton.Name);
        Assert.Single(model.SubObjects);

        var subObject = model.SubObjects[0];
        Assert.Equal($"{Path}.0.model", subObject.FullName);
        Assert.Equal("model", subObject.DisplayName);
        Assert.Equal(0, subObject.ParentBoneIndex);

        var imported = Assert.IsType<ImportedMesh>(subObject.RenderObject);
        Assert.False(imported.IsSkinned);
        Assert.Equal(new ushort[] { 0, 2, 1 }, imported.Indices);

        // Source (x, y, z) maps to engine (z, -x, y).
        AssertNear(new Vector3(0.0f, -1.0f, 0.0f), imported.Vertices[0].Position);
        AssertNear(new Vector3(0.0f, 0.0f, 2.0f), imported.Vertices[1].Position);
        AssertNear(new Vector3(3.0f, 0.0f, 0.0f), imported.Vertices[2].Position);

        AssertNear(new Vector3(1.0f, 0.0f, 0.0f), imported.Vertices[0].Normal);
        AssertNear(new Vector3(0.0f, -1.0f, 0.0f), imported.Vertices[0].Tangent!.Value);
        AssertNear(new Vector3(0.0f, 0.0f, 1.0f), imported.Vertices[0].Binormal!.Value);

        // Stored (u, v) imports as (u, 1 - v); see Rmv2ModelImporter.ToEngineUv.
        Assert.Equal(new Vector2(0.25f, 1.0f - 0.5f), imported.MeshParts[0].TextureCoordinates0![0]);
        Assert.Equal(new Vector2(0.25f, 1.0f - 0.75f), imported.MeshParts[0].TextureCoordinates0![2]);
        Assert.Equal(0u, imported.MeshParts[0].StartIndex);
        Assert.Equal(3u, imported.MeshParts[0].IndexCount);
    }

    [Fact]
    public void Version2Stride32_ImportsSecondUvSet()
    {
        var model = new Rmv2ModelImporter().ImportModel(Path, Context(
            SyntheticRmv2Builder.Build(2, "skel", new[] { TriangleMesh(2) })));

        var part = ((ImportedMesh)model!.SubObjects[0].RenderObject).MeshParts[0];

        Assert.NotNull(part.TextureCoordinates1);
        Assert.Equal(new Vector2(0.75f, 1.0f - 0.5f), part.TextureCoordinates1![0]);
        Assert.Equal(new Vector2(0.5f, 1.0f - 0.25f), part.TextureCoordinates1![1]);
    }

    [Fact]
    public void PlaceholderMaterial_CarriesTextureSetAndMaterialId()
    {
        var mesh = TriangleMesh(2) with
        {
            MaterialId = 21,
            TextureSlots = new[] { "rigidmodels/artillery/textures/armstrong_gun" },
        };

        var model = new Rmv2ModelImporter().ImportModel(Path, Context(
            SyntheticRmv2Builder.Build(2, "skel", new[] { mesh })));

        var imported = (ImportedMesh)model!.SubObjects[0].RenderObject;
        var material = Assert.Single(imported.Materials);
        Assert.Equal(ImportedMaterial.PbrMetallicRoughnessFamily, material.ShaderFamily);
        Assert.Equal(
            "rigidmodels/artillery/textures/armstrong_gun",
            material.Properties.Single(p => p.Name == "Shogun2TextureSet").TextureName);
        Assert.Equal(21, material.Properties.Single(p => p.Name == "Shogun2MaterialId").Int32Value);
    }

    [Fact]
    public void RigidMaterialWithBaseColourTextureStaysOpaque()
    {
        // RMV2 rigid models are not alpha masked; only VMPF parts take the variant cutoff.
        var mesh = TriangleMesh(2) with { TextureSlots = new[] { "rigidmodels/test/tex/rigid" } };
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Path, SyntheticRmv2Builder.Build(2, "skel", new[] { mesh }));
        fileSystem.AddFile("rigidmodels/test/tex/rigid_basecolor.dds", new byte[] { 0 });

        var model = new Rmv2ModelImporter().ImportModel(Path, new AssetImportContext(fileSystem, null));

        var pbr = Assert.Single(((ImportedMesh)model!.SubObjects[0].RenderObject).Materials).PbrMetallicRoughness!;
        Assert.NotNull(pbr.BaseColorTexture);
        Assert.Equal(ImportedAlphaMode.Opaque, pbr.AlphaMode);
    }

    [Fact]
    public void AxisSystem_MapsMeasuredBoneAndToeCoordinates()
    {
        // Deep dive section 3, "Handedness": LeftUpLeg and the toes of the reference clip.
        AssertNear(
            new Vector3(0.0063f, 0.0970f, 0.9589f),
            Shogun2AxisSystem.ToEnginePosition(new Vector3(-0.0970f, 0.9589f, 0.0063f)),
            0.0001f);

        var toe = Shogun2AxisSystem.ToEnginePosition(new Vector3(-0.1107f, 0.0251f, 0.1372f));
        var foot = Shogun2AxisSystem.ToEnginePosition(new Vector3(-0.1107f, 0.0251f, -0.035f));
        Assert.True(toe.X > foot.X);
        Assert.Equal(0.1372f, toe.X, 4);
        Assert.Equal(0.0251f, toe.Z, 4);
    }

    [Fact]
    public void DuplicateMeshes_CollapseToOneWithWarning()
    {
        var first = TriangleMesh(2);
        var second = TriangleMesh(2) with
        {
            ModelName = "copy",
            Tail = SyntheticRmv2Builder.ConditionTail("rain=off;"),
        };

        var importer = new Rmv2ModelImporter();
        var model = importer.ImportModel(Path, Context(
            SyntheticRmv2Builder.Build(2, "skel", new[] { first, second })));

        Assert.Single(model!.SubObjects);
        Assert.Contains(importer.Diagnostics.Warnings, w => w.Contains("duplicate of mesh 0"));
        Assert.Contains(importer.Diagnostics.Warnings, w => w.Contains("rain=off;"));
    }

    [Fact]
    public void UnsupportedLayout_IsSkippedWithWarningWhileNeighboursImport()
    {
        var neighbour = TriangleMesh(2);
        var other = neighbour with
        {
            ModelName = "other",
            VertexBlock = SyntheticRmv2Builder.Concat(
                SyntheticRmv2Builder.Stride32Vertex(
                    new Vector3(5, 0, 0), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, Vector2.Zero, Vector2.Zero),
                SyntheticRmv2Builder.Stride32Vertex(
                    new Vector3(0, 5, 0), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, Vector2.Zero, Vector2.Zero),
                SyntheticRmv2Builder.Stride32Vertex(
                    new Vector3(0, 0, 5), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, Vector2.Zero, Vector2.Zero)),
        };
        var unsupported = SyntheticRmv2Mesh.FromBlock(28, new byte[2 * 28], 0, 1, 0) with
        {
            MaterialId = 8,
            ModelName = "flat",
        };

        var importer = new Rmv2ModelImporter();
        var model = importer.ImportModel(Path, Context(
            SyntheticRmv2Builder.Build(2, "skel", new[] { neighbour, unsupported, other })));

        Assert.Equal(2, model!.SubObjects.Count);
        Assert.Equal($"{Path}.0.model", model.SubObjects[0].FullName);
        Assert.Equal($"{Path}.2.other", model.SubObjects[1].FullName);
        Assert.Contains(
            importer.Diagnostics.Warnings,
            w => w.Contains("unsupported vertex layout: stride 28 material id 8"));
    }

    [Fact]
    public void ZeroLods_Throw()
    {
        var bytes = SyntheticRmv2Builder.Build(2, "skel");

        var ex = Assert.Throws<NotSupportedException>(() =>
            new Rmv2ModelImporter().ImportModel(Path, Context(bytes)));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("no LODs", ex.Message);
    }

    [Fact]
    public void MeshWithMoreThan65535Vertices_Throws()
    {
        var mesh = SyntheticRmv2Mesh.FromBlock(12, new byte[65536 * 12], 0, 1, 2) with
        {
            ModelName = "big_mesh",
        };
        var bytes = SyntheticRmv2Builder.Build(2, "skel", new[] { mesh });

        var ex = Assert.Throws<NotSupportedException>(() =>
            new Rmv2ModelImporter().ImportModel(Path, Context(bytes)));

        Assert.Contains(Path, ex.Message);
        Assert.Contains("big_mesh", ex.Message);
    }

    [Fact]
    public void Diagnostics_ClearAtStartOfEachImport()
    {
        var importer = new Rmv2ModelImporter();
        var duplicated = SyntheticRmv2Builder.Build(2, "skel", new[] { TriangleMesh(2), TriangleMesh(2) });
        var clean = SyntheticRmv2Builder.Build(2, "skel", new[] { TriangleMesh(2) });

        importer.ImportModel(Path, Context(duplicated));
        Assert.NotEmpty(importer.Diagnostics.Warnings);

        importer.ImportModel(Path, Context(clean));
        Assert.Empty(importer.Diagnostics.Warnings);
    }

    [Fact]
    public void BoneBoundMesh_PosesOnSkeletonClipFrameZero()
    {
        var model = SyntheticRmv2Builder.Build(1, ClipPath, new[] { BoundTriangle(1) });
        var importer = new Rmv2ModelImporter();

        var imported = (ImportedMesh)importer.ImportModel(Path, ContextWithClip(model, TwoBoneClip(BoneOffset)))!
            .SubObjects[0].RenderObject;

        // Source (x, y, z) plus bone 1's (0, 0.712, 0) translation, then the source-to-engine conversion.
        AssertNear(new Vector3(0.0f, -1.0f, 0.712f), imported.Vertices[0].Position);
        AssertNear(new Vector3(0.0f, 0.0f, 2.712f), imported.Vertices[1].Position);
        AssertNear(new Vector3(3.0f, 0.0f, 0.712f), imported.Vertices[2].Position);
        AssertNear(new Vector3(1.0f, 0.0f, 0.0f), imported.Vertices[0].Normal);
        Assert.Empty(importer.Diagnostics.Warnings);
        Assert.Contains(importer.Diagnostics.Notes, note => note.Contains("1 bone-bound meshes posed on", StringComparison.Ordinal));
    }

    [Fact]
    public void BoneBoundMeshWithoutSkeletonName_ImportsUnposedWithWarning()
    {
        var model = SyntheticRmv2Builder.Build(1, string.Empty, new[] { BoundTriangle(1) });
        var importer = new Rmv2ModelImporter();

        var imported = (ImportedMesh)importer.ImportModel(Path, ContextWithClip(model, null))!.SubObjects[0].RenderObject;

        AssertNear(new Vector3(0.0f, -1.0f, 0.0f), imported.Vertices[0].Position);
        var warning = Assert.Single(importer.Diagnostics.Warnings);
        Assert.Contains("mesh 0", warning, StringComparison.Ordinal);
        Assert.Contains("no skeleton name", warning, StringComparison.Ordinal);
        Assert.Contains("imported unposed", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void BoneBoundMeshWithMissingClip_ImportsUnposedWithWarning()
    {
        var model = SyntheticRmv2Builder.Build(1, ClipPath, new[] { BoundTriangle(1) });
        var importer = new Rmv2ModelImporter();

        var imported = (ImportedMesh)importer.ImportModel(Path, ContextWithClip(model, null))!.SubObjects[0].RenderObject;

        AssertNear(new Vector3(0.0f, -1.0f, 0.0f), imported.Vertices[0].Position);
        var warning = Assert.Single(importer.Diagnostics.Warnings);
        Assert.Contains("rigidmodels/test/synthetic.anim", warning, StringComparison.Ordinal);
        Assert.Contains("is missing", warning, StringComparison.Ordinal);
        Assert.Contains("imported unposed", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void BoneIndexBeyondClip_ThrowsWithPathMeshBoneAndClip()
    {
        var model = SyntheticRmv2Builder.Build(1, ClipPath, new[] { BoundTriangle(5) });

        var ex = Assert.Throws<InvalidDataException>(() =>
            new Rmv2ModelImporter().ImportModel(Path, ContextWithClip(model, TwoBoneClip(BoneOffset))));

        Assert.Contains(Path, ex.Message, StringComparison.Ordinal);
        Assert.Contains("mesh 0", ex.Message, StringComparison.Ordinal);
        Assert.Contains("bone 5", ex.Message, StringComparison.Ordinal);
        Assert.Contains("rigidmodels/test/synthetic.anim", ex.Message, StringComparison.Ordinal);
        Assert.Contains("2 bones", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Factory_MapsRmv2AndKeepsGltf()
    {
        Assert.True(ExternalFormatFactory.TryCreateModelImporter(
            Rmv2ModelImporter.FormatId,
            new ExternalImporterOptions(GltfImportOptions.Default, null, null),
            out var rmv2Importer));
        Assert.IsType<Rmv2ModelImporter>(rmv2Importer);

        Assert.True(ExternalFormatFactory.TryCreateModelImporter(
            ExternalAssetInspection.GltfFormatId,
            new ExternalImporterOptions(GltfImportOptions.Default, null, null),
            out var gltfImporter));
        Assert.IsType<GltfModelImporter>(gltfImporter);
    }

    /// <summary>
    /// Triangle with positions (1,0,0), (0,2,0), (0,0,3). Version 2 uses stride 32; versions 0 and 1 use
    /// stride 44, which stores f32 values.
    /// </summary>
    private static SyntheticRmv2Mesh TriangleMesh(uint version)
    {
        var positions = new[] { new Vector3(1, 0, 0), new Vector3(0, 2, 0), new Vector3(0, 0, 3) };
        var uv0 = new[] { new Vector2(0.25f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.25f, 0.75f) };
        var uv1 = new[] { new Vector2(0.75f, 0.5f), new Vector2(0.5f, 0.25f), new Vector2(0.25f, 0.25f) };

        var block = new byte[0];
        for (var i = 0; i < 3; i++)
        {
            var vertex = version == 2
                ? SyntheticRmv2Builder.Stride32Vertex(
                    positions[i], Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, uv0[i], uv1[i])
                : SyntheticRmv2Builder.Stride44Vertex(
                    positions[i], Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, uv0[i], uv1[i]);
            block = SyntheticRmv2Builder.Concat(block, vertex);
        }

        return SyntheticRmv2Mesh.FromBlock(version == 2 ? 32 : 44, block, 0, 1, 2) with
        {
            ModelName = "model",
        };
    }

    private static SyntheticRmv2Mesh BoundTriangle(int bone)
    {
        return TriangleMesh(1) with { Tail = SyntheticRmv2Builder.BoneTail(bone) };
    }

    /// <summary>Two-bone clip; frame 0 places bone 1 at the given translation with identity rotation.</summary>
    private static byte[] TwoBoneClip(Vector3 bone1Translation)
    {
        return SyntheticAnimBuilder.Build(
            new[] { ("root", -1), ("arm", 0) },
            new[]
            {
                new[] { (Vector3.Zero, Quaternion.Identity), (bone1Translation, Quaternion.Identity) },
            });
    }

    private static AssetImportContext ContextWithClip(byte[] model, byte[]? clip)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Path, model);
        if (clip is not null)
        {
            fileSystem.AddFile(ClipPath, clip);
        }

        return new AssetImportContext(fileSystem, null);
    }

    private static AssetImportContext Context(byte[] bytes)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(Path, bytes);
        return new AssetImportContext(fileSystem, null);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual, float tolerance = 0.01f)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        Assert.InRange(actual.Z, expected.Z - tolerance, expected.Z + tolerance);
    }
}
