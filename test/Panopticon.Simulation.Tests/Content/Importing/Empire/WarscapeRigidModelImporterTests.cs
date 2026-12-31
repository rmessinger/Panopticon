using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Warscape;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Panopticon.Tests.Data.Dds;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of the legacy rigid-model importer on in-memory packs.</summary>
public sealed class WarscapeRigidModelImporterTests
{
    private const string ModelPath = "rigidmodels/a/model.rigid_model";
    private const uint DxtOne = 0x31545844;
    private const uint Dxt5 = 0x35545844;
    private const uint FourCcSixteenBit = 36;

    private static readonly (Vector3 Min, Vector3 Max) UnitBounds = (Vector3.Zero, new Vector3(10, 10, 10));

    [Fact]
    public void AxisConversionAndWindingFollowTheSourceToEngineBasis()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        var mesh = new WarscapeRigidMeshSpec
        {
            Diffuse = "unit_diffuse",
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(1, 2, 3), new Vector3(1, 0, 0), new Vector2(0.25f, 0.75f)),
                RigidVertexSpec.At(new Vector3(4, 5, 6), new Vector3(1, 0, 0), Vector2.Zero),
                RigidVertexSpec.At(new Vector3(7, 8, 9), new Vector3(1, 0, 0), Vector2.Zero),
            ],
            Indices = [0, 1, 2],
        };
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([mesh], UnitBounds));

        ImportedMesh imported = FirstMesh(Import(fileSystem, null));

        Assert.Equal(new ushort[] { 0, 2, 1 }, imported.Indices);
        Assert.Equal(new Vector3(3, -1, 2), imported.Vertices[0].Position);
        Assert.Equal(new Vector3(9, -7, 8), imported.Vertices[2].Position);
        AssertNear(new Vector3(0, -1, 0), imported.Vertices[0].Normal);
        AssertNear(new Vector3(0, -1, 0), imported.Vertices[0].Tangent!.Value);
        AssertNear(new Vector3(0, 0, 1), imported.Vertices[0].Binormal!.Value);
        Assert.Equal(new Vector2(0.25f, 0.25f), imported.MeshParts[0].TextureCoordinates0![0]);
        Assert.Equal(new Vector3(3, -7, 2), imported.BoundingBox.Min);
        Assert.Equal(new Vector3(9, -1, 8), imported.BoundingBox.Max);
    }

    [Fact]
    public void EachMeshRecordBecomesOneSubObjectWithUniqueNames()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        var mesh = Triangle("unit_diffuse");
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([mesh, mesh, mesh], UnitBounds));

        ImportedModel model = Import(fileSystem, null);

        Assert.Equal(3, model.SubObjects.Count);
        Assert.Equal(3, model.SubObjects.Select(subObject => subObject.FullName).Distinct(StringComparer.Ordinal).Count());
        Assert.All(model.SubObjects, subObject => Assert.Equal(0, subObject.ParentBoneIndex));
        Assert.Equal(ImportedSkeletonOrigin.Default, model.SkeletonOrigin);
        Assert.Equal("[Default]", model.Skeleton.Name);
    }

    [Theory]
    [InlineData("rigidmodels/naval/ship.rigid_model")]
    [InlineData(@"RigidModels\Naval\ship.rigid_model")]
    [InlineData("RIGIDMODELS/NAVAL/SHIP.rigid_model")]
    public void NavalPathIsRejectedBeforeParsing(string shipPath)
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(shipPath.Replace('\\', '/'), new byte[] { 1, 2, 3 });

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            new WarscapeRigidModelImporter(null).ImportModel(shipPath, Context(fileSystem)));

        Assert.Equal("ship content is out of scope", exception.Message);
    }

    [Fact]
    public void ReferencedVertexOutsideStoredBoundsIsRejectedWithMeshAndVertex()
    {
        using var fileSystem = new MemoryFileSystem();
        var mesh = new WarscapeRigidMeshSpec
        {
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(1, 1, 1), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(2, 1, 1), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(50, 1, 1), Vector3.UnitZ, Vector2.Zero),
            ],
            Indices = [0, 1, 2],
        };
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([mesh], UnitBounds));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Import(fileSystem, null));

        Assert.Contains("mesh 0 vertex 2", exception.Message, StringComparison.Ordinal);
        Assert.Contains(ModelPath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnreferencedVertexOutsideBoundsIsIgnoredAndToleranceIsAccepted()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        var mesh = new WarscapeRigidMeshSpec
        {
            Diffuse = "unit_diffuse",
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(1, 1, 1), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(2, 1, 1), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(10.005f, 1, 1), Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(new Vector3(999, 999, 999), Vector3.UnitZ, Vector2.Zero),
            ],
            Indices = [0, 1, 2],
        };
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([mesh], UnitBounds));

        ImportedMesh imported = FirstMesh(Import(fileSystem, null));

        Assert.Equal(4, imported.Vertices.Count);
    }

    [Fact]
    public void MissingFileReturnsNullAndSkeletonIsNotReferenced()
    {
        using var fileSystem = new MemoryFileSystem();
        var importer = new WarscapeRigidModelImporter(null);

        Assert.Null(importer.ImportModel("rigidmodels/a/none.rigid_model", Context(fileSystem)));
        Assert.Null(importer.ImportSkeleton(ModelPath, Context(fileSystem)));
    }

    [Theory]
    [InlineData("rigidmodels/tex/exact.dds", "rigidmodels/tex/exact.dds")]
    [InlineData("rigidmodels/tex/plain", "rigidmodels/tex/plain.dds")]
    [InlineData("bare_diffuse", "rigidmodels/a/bare_diffuse.dds")]
    [InlineData("bare_diffuse", "rigidmodels/a/textures/bare_diffuse.dds")]
    [InlineData("bare_diffuse", "rigidmodels/a/aaa_textures/bare_diffuse.dds")]
    [InlineData("bare_diffuse", "rigidmodels/textures/bare_diffuse.dds")]
    [InlineData("bare_diffuse", "rigidmodels/aaa_textures/bare_diffuse.dds")]
    [InlineData("bare_diffuse", "elsewhere/deep/bare_diffuse.dds")]
    public void TextureResolvesByEachRule(string textureName, string filePath)
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, filePath);
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle(textureName)], UnitBounds));

        ImportedMaterial material = FirstMaterial(Import(fileSystem, null));

        Assert.Equal(filePath, material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
    }

    [Fact]
    public void NearestDirectoryWinsWhenAncestorsAlsoHoldTheTexture()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/aaa_textures/x.dds");
        AddDxt1(fileSystem, "rigidmodels/textures/x.dds");
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("x")], UnitBounds));

        ImportedMaterial material = FirstMaterial(Import(fileSystem, null));

        Assert.Equal("rigidmodels/a/aaa_textures/x.dds", material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
    }

    [Fact]
    public void SeveralBaseNameMatchesPickTheLongestSharedDirectoryPrefix()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "zzz/dup.dds");
        AddDxt1(fileSystem, "rigidmodels/a/deep/dup.dds");
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("dup")], UnitBounds));

        ImportedMaterial material = FirstMaterial(Import(fileSystem, null));

        Assert.Equal("rigidmodels/a/deep/dup.dds", material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
    }

    [Fact]
    public void TiedBaseNameMatchesLeaveTheTextureUnresolved()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "x/dup.dds");
        AddDxt1(fileSystem, "y/dup.dds");
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("dup")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Null(material.PbrMetallicRoughness!.BaseColorTexture);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "missing_texture");
    }

    [Fact]
    public void MissingDiffuseTextureRecordsADiagnosticAndNoBaseColour()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("absent_diffuse")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedModel model = Import(fileSystem, diagnostics);
        ImportedMaterial material = FirstMaterial(model);

        Assert.Null(material.PbrMetallicRoughness!.BaseColorTexture);
        ExternalImportDiagnostic missing = Assert.Single(diagnostics.Entries, candidate => candidate.Reason == "missing_texture");
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, missing.Status);
        Assert.Equal(ModelPath, missing.Path);
        Assert.Equal(1.0f, material.PbrMetallicRoughness.RoughnessFactor);
        Assert.Equal(0.0f, material.PbrMetallicRoughness.MetallicFactor);
    }

    [Fact]
    public void FourCc36DdsIsNotBoundAndRecordsUnsupportedDds()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("rigidmodels/a/unit_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, FourCcSixteenBit, new byte[8]));
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Null(material.PbrMetallicRoughness!.BaseColorTexture);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "unsupported_dds");
    }

    [Fact]
    public void BgraDdsBindsAsBaseColourWithoutADiagnostic()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("rigidmodels/a/unit_diffuse.dds", UncompressedDds(redMask: 0x00FF0000, blueMask: 0x000000FF));
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Equal("rigidmodels/a/unit_diffuse.dds", material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason.StartsWith("unsupported_dds", StringComparison.Ordinal));
    }

    [Fact]
    public void UncompressedDdsWithAnUnlistedRedMaskIsNotBoundAndRecordsUnsupportedDds()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("rigidmodels/a/unit_diffuse.dds", UncompressedDds(redMask: 0x0000FF00, blueMask: 0x00FF0000));
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Null(material.PbrMetallicRoughness!.BaseColorTexture);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "unsupported_dds");
    }

    [Fact]
    public void Dxt5NormalWithRealAlphaBindsWithTheXInRedYInAlphaRemap()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        AddDxt5(fileSystem, "rigidmodels/a/unit_normal.dds", alpha: 0);
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse", normal: "unit_normal")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        ImportedTextureBinding normal = material.PbrMetallicRoughness!.NormalTexture!;
        Assert.Equal("rigidmodels/a/unit_normal.dds", normal.ImageSource.VirtualPath);
        Assert.Equal(ImportedTextureRole.Normal, normal.Role);
        Assert.Equal(ImportedChannelRemap.NormalXInRedYInAlpha, normal.ChannelRemap);
        Assert.Equal("unit_normal", material.Properties.Single(property => property.Name == WarscapeMaterialConverter.NormalPropertyName).TextureName);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason.Contains("normal", StringComparison.Ordinal));
    }

    [Fact]
    public void Dxt5NormalWithConstantOpaqueAlphaIsNotBoundAndRecordsLayoutUnmapped()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        AddDxt5(fileSystem, "rigidmodels/a/unit_normal.dds", alpha: 255);
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse", normal: "unit_normal")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Null(material.PbrMetallicRoughness!.NormalTexture);
        Assert.Equal("unit_normal", material.Properties.Single(property => property.Name == WarscapeMaterialConverter.NormalPropertyName).TextureName);
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "normal_map_layout_unmapped"));
    }

    [Fact]
    public void Dxt1NormalIsNotBoundAndRecordsLayoutUnmapped()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        AddDxt1(fileSystem, "rigidmodels/a/unit_normal.dds");
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse", normal: "unit_normal")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Null(material.PbrMetallicRoughness!.NormalTexture);
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "normal_map_layout_unmapped"));
    }

    [Fact]
    public void UndecodableNormalIsNotBoundAndRecordsUnsupportedDds()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        fileSystem.AddFile("rigidmodels/a/unit_normal.dds", SyntheticDdsBuilder.Build(4, 4, FourCcSixteenBit, new byte[8]));
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse", normal: "unit_normal")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedModel model = Import(fileSystem, diagnostics);

        Assert.Null(FirstMaterial(model).PbrMetallicRoughness!.NormalTexture);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "unsupported_dds");
    }

    [Fact]
    public void NormalNameThatResolvesToNoFileRecordsMissingNormalMap()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse", normal: "absent_normal")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Null(material.PbrMetallicRoughness!.NormalTexture);
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "missing_normal_map"));
        Assert.Equal(0, diagnostics.Entries.Count(entry => entry.Reason == "missing_texture"));
    }

    [Fact]
    public void RgbaOrderedUncompressedDdsIsBound()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("rigidmodels/a/unit_diffuse.dds", UncompressedDds(redMask: 0x000000FF, blueMask: 0x00FF0000));
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([Triangle("unit_diffuse")], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Equal("rigidmodels/a/unit_diffuse.dds", material.PbrMetallicRoughness!.BaseColorTexture!.ImageSource.VirtualPath);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason.StartsWith("unsupported_dds", StringComparison.Ordinal));
    }

    [Fact]
    public void GlossMapIsNamedAndReportedButNotBoundAndAnUnresolvedNormalIsReported()
    {
        using var fileSystem = new MemoryFileSystem();
        AddDxt1(fileSystem, "rigidmodels/a/unit_diffuse.dds");
        var mesh = Triangle("unit_diffuse", normal: "dummy_normal", gloss: "dummy_gloss");
        fileSystem.AddFile(ModelPath, WarscapeRigidBuilder.Build([mesh], UnitBounds));
        var diagnostics = new ExternalImportDiagnostics();

        ImportedMaterial material = FirstMaterial(Import(fileSystem, diagnostics));

        Assert.Null(material.PbrMetallicRoughness!.NormalTexture);
        Assert.Equal("dummy_normal", material.Properties.Single(property => property.Name == WarscapeMaterialConverter.NormalPropertyName).TextureName);
        Assert.Equal("dummy_gloss", material.Properties.Single(property => property.Name == WarscapeMaterialConverter.GlossPropertyName).TextureName);
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "missing_normal_map");
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "gloss_map_unmapped");
    }

    [Theory]
    [InlineData("unit_alpha_lod0.rigid_model", "unit_diffuse", ImportedAlphaMode.Mask)]
    [InlineData("unit_lod0.rigid_model", "unit_alpha_diffuse", ImportedAlphaMode.Mask)]
    [InlineData("unit_lod0.rigid_model", "unit_diffuse", ImportedAlphaMode.Opaque)]
    public void AlphaModeFollowsTheModelOrDiffuseName(string modelFile, string diffuse, ImportedAlphaMode expected)
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile("rigidmodels/a/unit_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        fileSystem.AddFile("rigidmodels/a/unit_alpha_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        fileSystem.AddFile("rigidmodels/a/" + modelFile, WarscapeRigidBuilder.Build([Triangle(diffuse)], UnitBounds));

        ImportedMaterial material = FirstMaterial(Import(fileSystem, null, "rigidmodels/a/" + modelFile));

        Assert.Equal(expected, material.PbrMetallicRoughness!.AlphaMode);
        Assert.Equal(0.5f, material.PbrMetallicRoughness.AlphaCutoff);
    }

    [Fact]
    public void FactoryRoutesWarscapeRigidWithoutChangingOtherFormats()
    {
        var options = new ExternalImporterOptions(GltfImportOptions.Default, null, new ExternalImportDiagnostics());

        Assert.True(ExternalFormatFactory.TryCreateModelImporter("WARSCAPE_RIGID", options, out IModelImporter? rigid));
        Assert.IsType<WarscapeRigidModelImporter>(rigid);
        Assert.Equal("WARSCAPE_RIGID", rigid!.Id);
        Assert.True(ExternalFormatFactory.TryCreateModelImporter("RMV2_3K", options, out IModelImporter? threeKingdoms));
        Assert.Equal("RMV2_3K", threeKingdoms!.Id);
    }

    private static ImportedModel Import(MemoryFileSystem fileSystem, ExternalImportDiagnostics? diagnostics, string path = ModelPath)
    {
        return new WarscapeRigidModelImporter(diagnostics).ImportModel(path, Context(fileSystem))!;
    }

    private static AssetImportContext Context(FileSystem fileSystem)
    {
        return new AssetImportContext(fileSystem, null);
    }

    private static WarscapeRigidMeshSpec Triangle(string diffuse, string normal = "", string gloss = "")
    {
        return new WarscapeRigidMeshSpec
        {
            Diffuse = diffuse,
            Normal = normal,
            Gloss = gloss,
            Vertices =
            [
                RigidVertexSpec.At(new Vector3(1, 1, 1), Vector3.UnitZ, new Vector2(0.5f, 0.5f)),
                RigidVertexSpec.At(new Vector3(2, 1, 1), Vector3.UnitZ, new Vector2(0.5f, 0.5f)),
                RigidVertexSpec.At(new Vector3(1, 2, 1), Vector3.UnitZ, new Vector2(0.5f, 0.5f)),
            ],
            Indices = [0, 1, 2],
        };
    }

    private static void AddDxt1(MemoryFileSystem fileSystem, string path)
    {
        fileSystem.AddFile(path, SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
    }

    /// <summary>A 4x4 DXT5 with every texel at <paramref name="alpha"/>: equal alpha endpoints and zero indices.</summary>
    private static void AddDxt5(MemoryFileSystem fileSystem, string path, byte alpha)
    {
        byte[] payload = SyntheticDdsBuilder.BuildPayload(4, 4, 16);
        payload[0] = alpha;
        payload[1] = alpha;
        fileSystem.AddFile(path, SyntheticDdsBuilder.Build(4, 4, Dxt5, payload));
    }

    /// <summary>A 4x4 uncompressed 32-bit DDS with the given channel masks and alpha in the top byte.</summary>
    private static byte[] UncompressedDds(uint redMask, uint blueMask)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("DDS "));
            writer.Write(124u);
            writer.Write(0x1007u);
            writer.Write(4u);
            writer.Write(4u);
            writer.Write(16u);
            writer.Write(0u);
            writer.Write(1u);
            for (int reserved = 0; reserved < 11; reserved++)
            {
                writer.Write(0u);
            }

            writer.Write(32u);
            writer.Write(0x41u);
            writer.Write(0u);
            writer.Write(32u);
            writer.Write(redMask);
            writer.Write(0x0000FF00u);
            writer.Write(blueMask);
            writer.Write(0xFF000000u);
            writer.Write(0x1000u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(new byte[4 * 4 * 4]);
        }

        return stream.ToArray();
    }

    private static ImportedMesh FirstMesh(ImportedModel model)
    {
        return Assert.IsType<ImportedMesh>(Assert.Single(model.SubObjects).RenderObject);
    }

    private static ImportedMaterial FirstMaterial(ImportedModel model)
    {
        return Assert.Single(FirstMesh(model).Materials);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.InRange(Vector3.Distance(expected, actual), 0, 1e-5f);
    }
}
