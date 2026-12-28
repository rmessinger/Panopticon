using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Panopticon.Tests.Data.Dds;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of weighted-mesh texture binding and of equipment-record materials.</summary>
public sealed class WarscapeWeightedTextureTests
{
    private const string LodPath = "unitmodels/euro_line_infantry_lod1.variant_weighted_mesh";
    private const string ConventionBase = "unitmodels/textures/euro_line_infantry";
    private const string Key = "euroline";
    private const string ModelPath = "unitmodels/test/unit_lod1.variant_weighted_mesh";
    private const uint DxtOne = 0x31545844;
    private const uint Dxt5FourCc = 0x35545844;

    [Fact]
    public void DatabaseBaseWinsOverTheFileNameConvention()
    {
        const string dbBase = "unitmodels/textures/db_named";
        WarscapeSyntheticContent content = Content(dbBase);
        content.AddBinary(dbBase + "_diffuse.dds");

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();

            WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), LodPath, diagnostics);

            Assert.Equal(dbBase, binding.BaseName);
            Assert.NotEqual(ConventionBase, binding.BaseName);
            Assert.Contains(diagnostics.Entries, entry => entry.Slot is not null && entry.Slot.Contains(dbBase + "_diffuse.dds", StringComparison.Ordinal));
        }, content);
    }

    [Fact]
    public void SeveralDatabaseBasesPreferTheConventionBase()
    {
        WarscapeSyntheticContent content = Content("unitmodels/textures/zz_other", ConventionBase);

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), LodPath, null);

            Assert.Equal(ConventionBase, binding.BaseName);
        }, content);
    }

    [Fact]
    public void SeveralDatabaseBasesWithoutTheConventionTakeTheOrdinalFirst()
    {
        WarscapeSyntheticContent content = Content("unitmodels/textures/zeta", "unitmodels/textures/alpha");

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), LodPath, null);

            Assert.Equal("unitmodels/textures/alpha", binding.BaseName);
        }, content);
    }

    [Fact]
    public void LodNotInTheTableUsesTheConvention()
    {
        WarscapeSyntheticContent content = Content("unitmodels/textures/db_named");
        const string unlisted = "unitmodels/euro_line_infantry_lod2.variant_weighted_mesh";

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), unlisted, null);

            Assert.Equal(ConventionBase, binding.BaseName);
        }, content);
    }

    [Fact]
    public void MissingDiffuseRecordsOneDiagnosticAndNoBaseColour()
    {
        WarscapeSyntheticContent content = Content("unitmodels/textures/db_named");

        WarscapeTestHelpers.Mount(fileSystem =>
        {
            var diagnostics = new ExternalImportDiagnostics();

            WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), LodPath, diagnostics);

            Assert.Null(binding.Diffuse);
            Assert.Null(binding.DiffusePath);
            Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "missing_texture"));
        }, content);
    }

    [Fact]
    public void MissingDiffuseImportsUntexturedWithOneDiagnostic()
    {
        var diagnostics = new ExternalImportDiagnostics();
        byte[] bytes = WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Parts =
            [
                new WarscapeWeightedPartSpec
                {
                    Name = "body",
                    Vertices =
                    [
                        Consistent(Vector3.Zero),
                        Consistent(new Vector3(1, 0, 0)),
                        Consistent(new Vector3(0, 1, 0)),
                    ],
                    Indices = [0, 1, 2],
                },
            ],
        });
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var importer = new WarscapeWeightedModelImporter(diagnostics, [Reference()]);

        ImportedModel model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null))!;

        var mesh = (ImportedMesh)model.SubObjects[0].RenderObject;
        Assert.Null(mesh.Materials[0].PbrMetallicRoughness!.BaseColorTexture);
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "missing_texture"));
    }

    [Fact]
    public void EquipmentRecordGetsDiffuseNormalAndGlossThroughTheRigidPath()
    {
        const string diffuse = "RigidModels/DummyTextures/eq_diffuse";
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(diffuse + ".dds", SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        var diagnostics = new ExternalImportDiagnostics();
        ImportedMesh mesh = ImportEquipment(fileSystem, diagnostics, EquipmentMesh(diffuse, "eq_normal", "eq_gloss"));

        Assert.True(mesh.Hidden);
        Assert.NotNull(mesh.Materials[0].PbrMetallicRoughness!.BaseColorTexture);
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "missing_normal_map"));
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "gloss_map_unmapped"));
        Assert.Equal(0, diagnostics.Entries.Count(entry => entry.Reason == "missing_texture"));
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "equipment_records_hidden"));
    }

    [Fact]
    public void EquipmentRecordWithMissingDiffuseIsHiddenUntexturedWithADiagnostic()
    {
        using var fileSystem = new MemoryFileSystem();
        var diagnostics = new ExternalImportDiagnostics();
        ImportedMesh mesh = ImportEquipment(fileSystem, diagnostics, EquipmentMesh("RigidModels/DummyTextures/eq_diffuse", string.Empty, string.Empty));

        Assert.True(mesh.Hidden);
        Assert.Null(mesh.Materials[0].PbrMetallicRoughness!.BaseColorTexture);
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "missing_texture"));
        Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "equipment_records_hidden"));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(255, false)]
    public void WeightedLodNormalMapBindsOnlyWhenItsDxt5AlphaIsReal(byte alpha, bool bound)
    {
        using var fileSystem = new MemoryFileSystem();
        string baseName = WarscapeWeightedTextureIndex.For(fileSystem).BaseFor(ModelPath);
        fileSystem.AddFile(baseName + "_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        fileSystem.AddFile(baseName + "_normal.dds", Dxt5(alpha));
        var diagnostics = new ExternalImportDiagnostics();

        WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), ModelPath, diagnostics);

        if (bound)
        {
            Assert.NotNull(binding.Normal);
            Assert.Equal(ImportedTextureRole.Normal, binding.Normal.Role);
            Assert.Equal(ImportedChannelRemap.NormalXInRedYInAlpha, binding.Normal.ChannelRemap);
            Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason.Contains("normal", StringComparison.Ordinal));
        }
        else
        {
            Assert.Null(binding.Normal);
            Assert.Equal(1, diagnostics.Entries.Count(entry => entry.Reason == "normal_map_layout_unmapped"));
        }

        Assert.Equal(baseName + "_normal.dds", binding.NormalPath);
    }

    [Fact]
    public void LodWithoutANormalFileRecordsMissingNormalMapNamingTheExpectedPath()
    {
        using var fileSystem = new MemoryFileSystem();
        string baseName = WarscapeWeightedTextureIndex.For(fileSystem).BaseFor(ModelPath);
        fileSystem.AddFile(baseName + "_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        var diagnostics = new ExternalImportDiagnostics();

        WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), ModelPath, diagnostics);

        Assert.Null(binding.Normal);
        Assert.Null(binding.NormalPath);
        ExternalImportDiagnostic missing = Assert.Single(diagnostics.Entries, entry => entry.Reason == "missing_normal_map");
        Assert.Equal($"normal '{baseName}_normal.dds'", missing.Slot);
        Assert.Equal(ModelPath, missing.Path);
    }

    /// <summary>A 4x4 DXT5 with every texel at <paramref name="alpha"/>.</summary>
    private static byte[] Dxt5(byte alpha)
    {
        byte[] payload = SyntheticDdsBuilder.BuildPayload(4, 4, 16);
        payload[0] = alpha;
        payload[1] = alpha;
        return SyntheticDdsBuilder.Build(4, 4, Dxt5FourCc, payload);
    }

    [Fact]
    public void LodWithoutAGlossFileRecordsMissingGlossMapNamingTheExpectedPath()
    {
        using var fileSystem = new MemoryFileSystem();
        string baseName = WarscapeWeightedTextureIndex.For(fileSystem).BaseFor(ModelPath);
        fileSystem.AddFile(baseName + "_diffuse.dds", SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8)));
        var diagnostics = new ExternalImportDiagnostics();

        WarscapeWeightedTextureBinding binding = WarscapeWeightedTextures.Bind(fileSystem, new WarscapeTextureResolver(), ModelPath, diagnostics);

        Assert.Null(binding.GlossPath);
        ExternalImportDiagnostic missing = Assert.Single(diagnostics.Entries, entry => entry.Reason == "missing_gloss_map");
        Assert.Equal($"gloss '{baseName}_gloss_map.dds'", missing.Slot);
        Assert.Equal(ModelPath, missing.Path);
        Assert.DoesNotContain(diagnostics.Entries, entry => entry.Reason == "gloss_map_unmapped");
    }

    private static WarscapeSyntheticContent Content(params string[] bases)
    {
        var content = new WarscapeSyntheticContent(WarscapeTitle.Empire);
        WarscapeSchemas schemas = content.Schemas;
        foreach (string textureBase in bases)
        {
            content.AddRow(schemas.WarscapeAnimated, ("key", Key), ("texture_filename_base", textureBase), ("category", "infantry"));
        }

        content.AddRow(schemas.WarscapeAnimatedLod, ("key", Key), ("filename", LodPath), ("range", 0f), ("animated", Key));
        return content;
    }

    private static ImportedMesh ImportEquipment(MemoryFileSystem fileSystem, ExternalImportDiagnostics diagnostics, WarscapeRigidMeshSpec mesh)
    {
        fileSystem.AddFile(ModelPath, WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Equipment = [new WarscapeWeightedEquipmentSpec { Mesh = mesh }],
        }));

        var importer = new WarscapeWeightedModelImporter(diagnostics, []);
        ImportedModel model = importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null))!;
        ImportedSubObject sub = Assert.Single(model.SubObjects);
        return (ImportedMesh)sub.RenderObject;
    }

    private static WarscapeRigidMeshSpec EquipmentMesh(string diffuse, string normal, string gloss)
    {
        return new WarscapeRigidMeshSpec
        {
            Version = 5,
            DiffuseFlag = 1,
            Diffuse = diffuse,
            Normal = normal,
            Gloss = gloss,
            Vertices =
            [
                RigidVertexSpec.At(Vector3.Zero, Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(Vector3.UnitX, Vector3.UnitZ, Vector2.Zero),
                RigidVertexSpec.At(Vector3.UnitY, Vector3.UnitZ, Vector2.Zero),
            ],
            Indices = [0, 1, 2],
        };
    }

    private static WarscapeWeightedVertexSpec Consistent(Vector3 p)
    {
        return new WarscapeWeightedVertexSpec
        {
            Influences =
            [
                new WarscapeWeightedInfluenceSpec(0, p, Vector3.UnitZ, 0.5f),
                new WarscapeWeightedInfluenceSpec(1, p - new Vector3(-1, 0, 0), Vector3.UnitZ, 0.5f),
            ],
        };
    }

    private static WarscapeWeightedReference Reference()
    {
        Vector3[] offsets = [Vector3.Zero, new(-1, 0, 0)];
        var bones = offsets.Select((offset, index) => new ImportedBone($"bone{index}", -1, offset, Quaternion.Identity)).ToArray();
        var worlds = offsets.Select(offset => Matrix4x4.CreateTranslation(offset)).ToArray();
        return new WarscapeWeightedReference("human", new ImportedSkeleton("human", bones), worlds);
    }
}
