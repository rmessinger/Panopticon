#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Loaders;
using Panopticon.Data.Dds;
using Panopticon.IO;
using Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;
using Panopticon.Tests.Content;
using Panopticon.Tests.Data.Dds;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsModelImporterTests
{
    private const string ModelPath = "variantmeshes/test/unit.wsmodel";
    private const string GeometryPath = "variantmeshes/test/unit.rigid_model_v2";
    private const string MaterialPath = "variantmeshes/test/unit.xml.material";

    [Fact]
    public void WsmodelImportsConvertedGeometryAndUvCoordinates()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, WsModelXml(GeometryPath, MaterialPath));
        fileSystem.AddFile(GeometryPath, BuildModel());
        fileSystem.AddFile(MaterialPath, MaterialXml("shaders/weighted4_character.xml.shader", string.Empty));
        var importer = new ThreeKingdomsModelImporter(new ExternalImportDiagnostics());

        ImportedModel model = importer.ImportModel(ModelPath, Context(fileSystem))!;
        var mesh = Assert.IsType<ImportedMesh>(Assert.Single(model.SubObjects).RenderObject);

        Assert.False(mesh.IsSkinned);
        Assert.Equal(ImportedSkeletonOrigin.Default, model.SkeletonOrigin);
        Assert.Equal("[Default]", model.Skeleton.Name);
        Assert.Equal(new ushort[] { 0, 2, 1 }, mesh.Indices);
        AssertNear(new Vector3(9.75f, -3.25f, 6.5f), mesh.Vertices[0].Position);
        AssertNear(new Vector3(6.75f, -2.25f, 4.5f), mesh.Vertices[1].Position);
        Vector3 sourceNormal = new(
            96f / 255f * 2 - 1,
            64f / 255f * 2 - 1,
            32f / 255f * 2 - 1);
        Vector3 expectedNormal = Vector3.Normalize(
            Shogun2AxisSystem.ToEngineDirection(sourceNormal));
        AssertNear(expectedNormal, mesh.Vertices[0].Normal);
        Vector3 sourceTangent = new(
            192f / 255f * 2 - 1,
            160f / 255f * 2 - 1,
            128f / 255f * 2 - 1);
        AssertNear(Shogun2AxisSystem.ToEngineDirection(sourceTangent), mesh.Vertices[0].Tangent!.Value);
        Assert.Equal(new Vector2(0.25f, 0.25f), mesh.MeshParts[0].TextureCoordinates0![0]);
        Assert.Equal(new Vector2(0.5f, 0), mesh.MeshParts[0].TextureCoordinates1![0]);
    }

    [Fact]
    public void MaterialSlotsMapToPbrRolesAndMaskMetadata()
    {
        using var fileSystem = new MemoryFileSystem();
        AddMaterialTextures(fileSystem);
        var diagnostics = new ExternalImportDiagnostics();
        ImportedMaterial material = ThreeKingdomsMaterialConverter.Convert(
            "unit",
            "shaders/weighted4_character.xml.shader",
            TexturePaths(),
            fileSystem,
            diagnostics,
            ModelPath);
        ImportedPbrMetallicRoughness pbr = material.PbrMetallicRoughness!;

        Assert.Equal(ImportedTextureRole.BaseColor, pbr.BaseColorTexture!.Role);
        Assert.Equal(ImportedTextureRole.Normal, pbr.NormalTexture!.Role);
        Assert.Equal(ImportedChannelRemap.NormalXInAlphaYInGreen, pbr.NormalTexture.ChannelRemap);
        Assert.Equal(ImportedTextureRole.MetallicRoughness, pbr.MetallicRoughnessTexture!.Role);
        Assert.Equal(ImportedChannelRemap.MetallicFromRed, pbr.MetallicRoughnessTexture.ChannelRemap);
        Assert.Null(pbr.OcclusionTexture);
        Assert.Equal(1.0f, pbr.MetallicFactor);
        Assert.Equal(ImportedAlphaMode.Opaque, pbr.AlphaMode);
        Assert.Equal("shaders/weighted4_character.xml.shader", Property(material, "ThreeKingdomsShader"));
        Assert.Equal("textures/mask.dds", Property(material, "ThreeKingdomsMask"));
        Assert.DoesNotContain(material.Properties, property => property.Name == "ThreeKingdomsMask" && property.TextureName is null);
    }

    [Theory]
    [InlineData("shaders/weighted4_character_alpha.xml.shader", ImportedAlphaMode.Mask)]
    [InlineData("shaders/weighted4_character.xml.shader", ImportedAlphaMode.Opaque)]
    public void AlphaModeUsesShaderName(string shader, ImportedAlphaMode expectedMode)
    {
        using var fileSystem = new MemoryFileSystem();
        AddMaterialTextures(fileSystem);
        ImportedMaterial material = ThreeKingdomsMaterialConverter.Convert(
            "material_alpha_off",
            shader,
            TexturePaths(),
            fileSystem,
            null,
            ModelPath);

        Assert.Equal(expectedMode, material.PbrMetallicRoughness!.AlphaMode);
        Assert.Equal(0.5f, material.PbrMetallicRoughness.AlphaCutoff);
    }

    [Fact]
    public void WsmodelMaterialOverridesEmbeddedTextures()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, WsModelXml(GeometryPath, MaterialPath));
        fileSystem.AddFile(GeometryPath, BuildEmbeddedBaseModel());
        AddMaterialTextures(fileSystem);
        fileSystem.AddFile("VariantMeshes/test/embedded.dds", new byte[] { 1 });

        ImportedModel model = new ThreeKingdomsModelImporter(null).ImportModel(ModelPath, Context(fileSystem))!;
        ImportedMaterial material = Assert.Single(Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject).Materials);

        Assert.Equal(
            "textures/base.dds",
            material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
    }

    [Fact]
    public void RigidModelUsesEmbeddedTextures()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(GeometryPath, BuildEmbeddedTexturesModel());
        fileSystem.AddFile("rigidmodels/a/tex/x.dds", new byte[] { 1 });
        fileSystem.AddFile("VariantMeshes/test/embedded.dds", new byte[] { 1 });
        fileSystem.AddFile("VariantMeshes/test/normal.dds", new byte[] { 1 });
        var diagnostics = new ExternalImportDiagnostics();

        ImportedModel model = new ThreeKingdomsModelImporter(diagnostics).ImportModel(
            GeometryPath,
            Context(fileSystem))!;
        ImportedMaterial material = Assert.Single(Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject).Materials);

        Assert.Equal(
            "rigidmodels/a/tex/x.dds",
            material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.Equal(
            "VariantMeshes/test/normal.dds",
            material.PbrMetallicRoughness.NormalTexture!.ImageSource.VirtualPath);
        Assert.Equal(0.0f, material.PbrMetallicRoughness.MetallicFactor);
    }

    [Fact]
    public void MissingWsmodelMaterialFallsBackToEmbeddedTextures()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, WsModelXml(GeometryPath, "variantmeshes/test/missing.xml.material"));
        fileSystem.AddFile(GeometryPath, BuildEmbeddedBaseModel());
        fileSystem.AddFile("VariantMeshes/test/embedded.dds", new byte[] { 1 });
        var diagnostics = new ExternalImportDiagnostics();

        ImportedModel model = new ThreeKingdomsModelImporter(diagnostics).ImportModel(ModelPath, Context(fileSystem))!;
        ImportedMaterial material = Assert.Single(Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject).Materials);

        Assert.Equal(
            "VariantMeshes/test/embedded.dds",
            material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason.Contains("wsmodel_material_file_missing", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingGeometryNamesBothPaths()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, WsModelXml(GeometryPath, MaterialPath));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsModelImporter(null).ImportModel(ModelPath, Context(fileSystem)));
        Assert.Contains(ModelPath, exception.Message);
        Assert.Contains(GeometryPath, exception.Message);
    }

    [Fact]
    public void UnsupportedOnlyMeshesThrowWithPathAndLayoutReason()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(GeometryPath, ThreeKingdomsRmv2Builder.Build(
            8,
            new[]
            {
                new ThreeKingdomsRmv2Builder.LodSpec(
                    1,
                    0,
                    new[] { new ThreeKingdomsRmv2Builder.MeshSpec(68, 8, 32) })
            }));
        var diagnostics = new ExternalImportDiagnostics();

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            new ThreeKingdomsModelImporter(diagnostics).ImportModel(GeometryPath, Context(fileSystem)));
        Assert.Contains(GeometryPath, exception.Message);
        Assert.Contains("material type 68", exception.Message);
        Assert.Contains("vertex format 8", exception.Message);
        Assert.Contains("stride 32", exception.Message);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason.Contains("unsupported_mesh_layout", StringComparison.Ordinal));
    }

    [Fact]
    public void ZeroLodsThrowWithPath()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(GeometryPath, ThreeKingdomsRmv2Builder.Build(8, Array.Empty<ThreeKingdomsRmv2Builder.LodSpec>()));

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem)));
        Assert.Contains(GeometryPath, exception.Message);
    }

    [Fact]
    public void TruncatedMeshThrowsWithPath()
    {
        using var fileSystem = new MemoryFileSystem();
        byte[] bytes = BuildModel();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(152), 100000);
        fileSystem.AddFile(GeometryPath, bytes);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem)));
        Assert.Contains(GeometryPath, exception.Message);
    }

    [Fact]
    public void MetallicFromRedCopiesRedToBlueAndPreservesOtherChannels()
    {
        byte[] pixels = [14, 35, 72, 91, 21, 42, 63, 84];

        ImportedChannelRemapApplier.Apply(ImportedChannelRemap.MetallicFromRed, pixels, 2, 1);

        Assert.Equal(new byte[] { 14, 35, 14, 91, 21, 42, 21, 84 }, pixels);
    }

    [Fact]
    public void FactoryRoutesThreeKingdomsWithoutChangingShogun2()
    {
        var options = new ExternalImporterOptions(GltfImportOptions.Default, null, new ExternalImportDiagnostics());

        Assert.True(ExternalFormatFactory.TryCreateModelImporter("RMV2_3K", options, out IModelImporter? threeKingdoms));
        Assert.IsType<ThreeKingdomsModelImporter>(threeKingdoms);
        Assert.True(ExternalFormatFactory.TryCreateModelImporter("RMV2", options, out IModelImporter? shogun2));
        Assert.IsType<Rmv2ModelImporter>(shogun2);
    }

    [Fact]
    public void ImportedImageDecoderWrapsTruncatedAndBc2SrgbDdsErrorsWithPath()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(
            "textures/truncated.dds",
            SyntheticDdsBuilder.Build(4, 4, 0x31545844, Array.Empty<byte>()));
        fileSystem.AddFile(
            "textures/bc2_srgb.dds",
            SyntheticDdsBuilder.Build(4, 4, 0x30315844, new byte[16], dxgiFormat: 75));

        foreach (string path in new[] { "textures/truncated.dds", "textures/bc2_srgb.dds" })
        {
            var source = ImportedImageSource.CreateVirtualPath(path);
            InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
                ImportedImageDecoder.Decode(source, fileSystem));
            Assert.Contains(path, exception.Message);
        }
    }

    [Fact]
    public void Format3AndFormat4ModelsImportAsReferencedSkins()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(SkeletonFile, ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(FourBones()));
        byte[] format3 = BuildWeightedGeometry(3, new byte[] { 2, 3, 64, 0 }, 32);
        SetVertexSkin(format3, 32, 1, new byte[] { 1, 0, 255, 0 });
        fileSystem.AddFile(GeometryPath, format3);

        ImportedModel model = new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem))!;
        ImportedMesh mesh = Assert.IsType<ImportedMesh>(Assert.Single(model.SubObjects).RenderObject);

        Assert.Equal(ImportedSkeletonOrigin.Referenced, model.SkeletonOrigin);
        Assert.Equal(SkeletonName, model.Skeleton.Name);
        Assert.Equal(4, model.Skeleton.Bones.Count);
        Assert.True(mesh.IsSkinned);
        ImportedVertex first = mesh.Vertices[0];
        Assert.Equal((2u, 3u, 0u, 0u), (first.BoneIndex0, first.BoneIndex1, first.BoneIndex2, first.BoneIndex3));
        AssertNear(64f / 255f, first.BoneWeight0);
        AssertNear(1f - 64f / 255f, first.BoneWeight1);
        Assert.Equal(0f, first.BoneWeight2);
        Assert.Equal(0f, first.BoneWeight3);
        ImportedVertex second = mesh.Vertices[1];
        Assert.Equal((1u, 0u, 0u, 0u), (second.BoneIndex0, second.BoneIndex1, second.BoneIndex2, second.BoneIndex3));
        AssertNear(1f, second.BoneWeight0);
        AssertNear(0f, second.BoneWeight1);

        byte[] format4 = BuildWeightedGeometry(4, new byte[] { 0, 1, 2, 3, 64, 64, 64, 63 }, 36);
        fileSystem.AddFile(GeometryPath, format4);
        ImportedModel model4 = new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem))!;
        ImportedMesh mesh4 = Assert.IsType<ImportedMesh>(Assert.Single(model4.SubObjects).RenderObject);

        Assert.Equal(ImportedSkeletonOrigin.Referenced, model4.SkeletonOrigin);
        Assert.True(mesh4.IsSkinned);
        ImportedVertex quad = mesh4.Vertices[0];
        Assert.Equal((0u, 1u, 2u, 3u), (quad.BoneIndex0, quad.BoneIndex1, quad.BoneIndex2, quad.BoneIndex3));
        AssertNear(64f / 255f, quad.BoneWeight0);
        AssertNear(63f / 255f, quad.BoneWeight3);
        AssertNear(1f, quad.BoneWeight0 + quad.BoneWeight1 + quad.BoneWeight2 + quad.BoneWeight3);
    }

    [Fact]
    public void MixedModelKeepsStaticMeshNonSkinned()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(SkeletonFile, ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(FourBones()));
        fileSystem.AddFile(GeometryPath, ThreeKingdomsRmv2Builder.Build(
            8,
            new[]
            {
                new ThreeKingdomsRmv2Builder.LodSpec(
                    75,
                    4,
                    new[]
                    {
                        new ThreeKingdomsRmv2Builder.MeshSpec(68, 0, 32),
                        new ThreeKingdomsRmv2Builder.MeshSpec(68, 4, 36),
                    })
            }));

        ImportedModel model = new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem))!;
        var staticMesh = Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject);
        var weightedMesh = Assert.IsType<ImportedMesh>(model.SubObjects[1].RenderObject);

        Assert.Equal(ImportedSkeletonOrigin.Referenced, model.SkeletonOrigin);
        Assert.False(staticMesh.IsSkinned);
        Assert.All(staticMesh.Vertices, vertex =>
        {
            Assert.Equal(0u, vertex.BoneIndex0 + vertex.BoneIndex1 + vertex.BoneIndex2 + vertex.BoneIndex3);
            Assert.Equal(0f, vertex.BoneWeight0 + vertex.BoneWeight1 + vertex.BoneWeight2 + vertex.BoneWeight3);
        });
        Assert.True(weightedMesh.IsSkinned);
    }

    [Fact]
    public void OutOfRangeFormat3InfluenceFailsWithModelMeshVertexSlotContext()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(SkeletonFile, ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(FourBones()[..3]));
        byte[] bytes = BuildWeightedGeometry(3, new byte[] { 1, 2, 64, 0 }, 32);
        SetVertexSkin(bytes, 32, 2, new byte[] { 0, 3, 64, 0 });
        fileSystem.AddFile(GeometryPath, bytes);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem)));
        Assert.Contains(GeometryPath, exception.Message);
        Assert.Contains("LOD 0 mesh 0", exception.Message);
        Assert.Contains("vertex 2", exception.Message);
        Assert.Contains("influence slot 1 selects bone 3", exception.Message);
        Assert.Contains("3 bones", exception.Message);
    }

    [Fact]
    public void OutOfRangeFormat4InfluenceFailsWithModelMeshVertexSlotContext()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(SkeletonFile, ThreeKingdomsSkeletonImporterTests.BuildStaticSkeleton(FourBones()));
        byte[] bytes = BuildWeightedGeometry(4, new byte[] { 0, 1, 2, 4, 64, 64, 64, 63 }, 36);
        fileSystem.AddFile(GeometryPath, bytes);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem)));
        Assert.Contains(GeometryPath, exception.Message);
        Assert.Contains("LOD 0 mesh 0", exception.Message);
        Assert.Contains("vertex 0", exception.Message);
        Assert.Contains("influence slot 3 selects bone 4", exception.Message);
        Assert.Contains("4 bones", exception.Message);
    }

    [Fact]
    public void WeightedModelWithEmptySkeletonNameFailsWithModelContext()
    {
        using var fileSystem = new MemoryFileSystem();
        byte[] bytes = BuildWeightedGeometry(3, new byte[] { 0, 0, 255, 0 }, 32);
        Array.Clear(bytes, 12, 128);
        fileSystem.AddFile(GeometryPath, bytes);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem)));
        Assert.Contains(GeometryPath, exception.Message);
        Assert.Contains("empty skeleton name", exception.Message);
    }

    [Fact]
    public void WeightedModelWithMissingSkeletonFailsWithModelAndSkeletonPath()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(GeometryPath, BuildWeightedGeometry(4, new byte[] { 0, 1, 2, 3, 64, 64, 64, 63 }, 36));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            new ThreeKingdomsModelImporter(null).ImportModel(GeometryPath, Context(fileSystem)));
        Assert.Contains(GeometryPath, exception.Message);
        Assert.Contains("animations/skeletons/test_skeleton.anim", exception.Message);
    }

    private const string SkeletonName = "test_skeleton";
    private const string SkeletonFile = "animations/skeletons/test_skeleton.anim";

    private static (string Name, int Parent, System.Numerics.Vector3 Translation, (short X, short Y, short Z, short W) Rotation)[] FourBones()
    {
        return new[]
        {
            ("root", -1, new Vector3(1, 2, 3), ((short)23170, (short)0, (short)0, (short)23170)),
            ("spine", 0, new Vector3(0, 0, 2), ((short)0, (short)0, (short)0, (short)32767)),
            ("arm", 1, new Vector3(0, 1, 0), ((short)0, (short)0, (short)23170, (short)23170)),
            ("hand", 2, new Vector3(1, 0, 0), ((short)0, (short)0, (short)0, (short)32767)),
        };
    }

    private static byte[] BuildWeightedGeometry(ushort format, byte[] skin, int stride)
    {
        return ThreeKingdomsRmv2Builder.Build(
            8,
            new[]
            {
                new ThreeKingdomsRmv2Builder.LodSpec(
                    75,
                    4,
                    new[] { new ThreeKingdomsRmv2Builder.MeshSpec(68, format, stride, skin: skin) })
            });
    }

    /// <summary>Overwrites the influence block of one vertex in the single LOD 0 mesh of an RMV2 built by the test builder.</summary>
    private static void SetVertexSkin(byte[] bytes, int stride, int vertex, byte[] skin)
    {
        int sectionOffset = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(152)));
        int vertexOffset = sectionOffset
            + checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(sectionOffset + 8)));
        skin.CopyTo(bytes, vertexOffset + vertex * stride + 8);
    }

    private static void AssertNear(float expected, float actual)
    {
        Assert.InRange(MathF.Abs(expected - actual), 0, 1e-5f);
    }

    private static AssetImportContext Context(FileSystem fileSystem)
    {
        return new AssetImportContext(fileSystem, null);
    }

    private static byte[] BuildModel()
    {
        return ThreeKingdomsRmv2Builder.Build();
    }

    private static byte[] BuildEmbeddedBaseModel()
    {
        byte[] bytes = BuildModel();
        int sectionOffset = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(152)));
        int textureOffset = sectionOffset + 940;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(textureOffset), 27);
        byte[] textureName = Encoding.UTF8.GetBytes("embedded.dds");
        Array.Clear(bytes, textureOffset + 4, 256);
        textureName.CopyTo(bytes, textureOffset + 4);
        return bytes;
    }

    private static byte[] BuildEmbeddedTexturesModel()
    {
        byte[] bytes = ThreeKingdomsRmv2Builder.Build(
            8,
            new[]
            {
                new ThreeKingdomsRmv2Builder.LodSpec(
                    75,
                    4,
                    new[] { new ThreeKingdomsRmv2Builder.MeshSpec(68, 0, 32, textureCount: 2) })
            });
        int sectionOffset = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(152)));
        int textureOffset = sectionOffset + 940;
        WriteTexture(bytes, textureOffset, 27, "rigidmodels/a/tex/x.dds");
        WriteTexture(bytes, textureOffset + 260, 1, "normal.dds");
        return bytes;
    }

    private static void WriteTexture(byte[] bytes, int offset, uint type, string path)
    {
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), type);
        Array.Clear(bytes, offset + 4, 256);
        Encoding.UTF8.GetBytes(path).CopyTo(bytes, offset + 4);
    }

    private static string WsModelXml(string geometryPath, string materialPath)
    {
        return $"""
            <model version="1">
              <geometry>{geometryPath}</geometry>
              <materials><material part_index="0" lod_index="0">{materialPath}</material></materials>
            </model>
            """;
    }

    private static string MaterialXml(string shader, string prefix)
    {
        return $"""
            <material>
              <name>test</name>
              <shader>{shader}</shader>
              <textures>
                <texture><slot version="2">s_xml_base_colour</slot><source>{prefix}textures/base.dds</source></texture>
                <texture><slot version="2">s_xml_normal</slot><source>{prefix}textures/normal.dds</source></texture>
                <texture><slot version="2">s_xml_surface_map</slot><source>{prefix}textures/surface.dds</source></texture>
                <texture><slot version="2">s_xml_mask</slot><source>{prefix}textures/mask.dds</source></texture>
              </textures>
            </material>
            """;
    }

    private static System.Collections.Generic.IReadOnlyDictionary<string, string> TexturePaths()
    {
        return new System.Collections.Generic.Dictionary<string, string>
        {
            ["s_xml_base_colour"] = "textures/base.dds",
            ["s_xml_normal"] = "textures/normal.dds",
            ["s_xml_surface_map"] = "textures/surface.dds",
            ["s_xml_mask"] = "textures/mask.dds"
        };
    }

    private static void AddMaterialTextures(MemoryFileSystem fileSystem)
    {
        fileSystem.AddFile(MaterialPath, MaterialXml("shaders/weighted4_character.xml.shader", string.Empty));
        foreach (string path in TexturePaths().Values)
        {
            fileSystem.AddFile(path, new byte[] { 0 });
        }
    }

    private static string Property(ImportedMaterial material, string name)
    {
        return material.Properties.Single(property => property.Name == name).TextureName!;
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(Vector3.Distance(expected, actual), 0, 0.0001f);
    }
}
