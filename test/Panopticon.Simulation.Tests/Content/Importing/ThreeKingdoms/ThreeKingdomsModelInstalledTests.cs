#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Loaders;
using Panopticon.Data.Dds;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsModelInstalledTests
{
    private readonly ITestOutputHelper _output;

    public ThreeKingdomsModelInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledProofModelsImportAndDecodeExpectedTextures()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new ThreeKingdomsModelImporter(diagnostics);

        ImportedModel helmet = importer.ImportModel(
            "variantmeshes/_variantmodels/character/human/male/chinese/components/helmets/hat_felt/hat_felt_02.wsmodel",
            context)!;
        Assert.Single(helmet.SubObjects);
        ImportedMesh helmetMesh = Assert.IsType<ImportedMesh>(helmet.SubObjects[0].RenderObject);
        Assert.Equal(727, helmetMesh.Vertices.Count);
        Assert.Equal(998 * 3, helmetMesh.Indices.Count);
        Assert.InRange(helmetMesh.BoundingBox.Min.Z, 1.45f, 1.55f);
        Assert.InRange(helmetMesh.BoundingBox.Max.Z, 1.73f, 1.83f);
        ValidateMaterial(helmetMesh, fileSystem, diagnostics);
        AssertTextureFormat(helmetMesh, ImportedTextureRole.BaseColor, DdsImageFormat.Bc1, true, fileSystem);
        AssertTextureFormat(helmetMesh, ImportedTextureRole.Normal, DdsImageFormat.Bc3, false, fileSystem);
        AssertTextureFormat(helmetMesh, ImportedTextureRole.MetallicRoughness, DdsImageFormat.Bc3, false, fileSystem);

        ImportedModel horse = importer.ImportModel(
            "variantmeshes/_variantmodels/mount/horse/horse_body_bay_dark_socks_01.wsmodel",
            context)!;
        Assert.Single(horse.SubObjects);
        ImportedMesh horseMesh = Assert.IsType<ImportedMesh>(horse.SubObjects[0].RenderObject);
        Assert.Equal(2234, horseMesh.Vertices.Count);
        Assert.Equal(3766 * 3, horseMesh.Indices.Count);
        ValidateMaterial(horseMesh, fileSystem, diagnostics);
        AssertTextureFormat(horseMesh, ImportedTextureRole.BaseColor, DdsImageFormat.Bc1, true, fileSystem);
        AssertTextureFormat(horseMesh, ImportedTextureRole.MetallicRoughness, DdsImageFormat.Bc7, false, fileSystem);
        DecodeMask(horseMesh, fileSystem);

        Assert.DoesNotContain(
            diagnostics.Entries,
            entry => entry.Reason.Contains("missing_texture", StringComparison.Ordinal));
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledRmv2CoverageTally()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var versions = new SortedDictionary<uint, int>();
        var meshTally = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int parsed = 0;
        int lodFieldNotSupported = 0;
        int otherNotSupported = 0;
        int invalidData = 0;
        int otherFailures = 0;
        int variantTotal = 0;
        int variantMeshes = 0;

        foreach (FileSystemEntry entry in fileSystem.GetFilesInDirectory(
                     string.Empty,
                     "*.rigid_model_v2",
                     SearchOption.AllDirectories))
        {
            bool isVariantMesh = entry.FilePath.StartsWith("variantmeshes/", StringComparison.OrdinalIgnoreCase);
            if (isVariantMesh)
            {
                variantTotal++;
            }

            try
            {
                using Stream stream = entry.Open();
                ThreeKingdomsRmv2File file = ThreeKingdomsRmv2File.Read(stream, entry.FilePath);
                parsed++;
                versions[file.Version] = versions.GetValueOrDefault(file.Version) + 1;
                if (isVariantMesh)
                {
                    variantMeshes++;
                }

                foreach (ThreeKingdomsRmv2Lod lod in file.Lods)
                {
                    foreach (ThreeKingdomsRmv2Mesh mesh in lod.Meshes)
                    {
                        string key = $"{file.Version}/{mesh.MaterialType}/{mesh.VertexFormat}/{mesh.Stride}/{mesh.IsSupportedLayout}";
                        meshTally[key] = meshTally.GetValueOrDefault(key) + 1;
                    }
                }
            }
            catch (NotSupportedException exception)
            {
                if (exception.Message.Contains("LOD count field", StringComparison.Ordinal))
                {
                    lodFieldNotSupported++;
                }
                else
                {
                    otherNotSupported++;
                }
            }
            catch (InvalidDataException exception)
            {
                invalidData++;
                _output.WriteLine($"RMV2 invalid data: {entry.FilePath}: {exception.Message}");
            }
            catch (Exception)
            {
                otherFailures++;
            }
        }

        _output.WriteLine(
            $"RMV2 census: parsed={parsed}; variantsParsed={variantMeshes}/{variantTotal}; " +
            $"lodFieldNotSupported={lodFieldNotSupported}; otherNotSupported={otherNotSupported}; " +
            $"invalidData={invalidData}; otherFailures={otherFailures}; versions={FormatCounts(versions)}");
        foreach ((string key, int count) in meshTally)
        {
            _output.WriteLine($"RMV2 meshes: {key}={count}");
        }

        Assert.True(parsed > 0);
        Assert.Equal(variantTotal, variantMeshes);
        Assert.Equal(0, otherFailures);
        Assert.Equal(0, otherNotSupported);
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledWsmodelImportTally()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var importer = new ThreeKingdomsModelImporter(new ExternalImportDiagnostics());
        int imported = 0;
        int invalidData = 0;
        int unsupported = 0;
        int otherFailures = 0;
        var reasons = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (FileSystemEntry entry in fileSystem.GetFilesInDirectory(
                     string.Empty,
                     "*.wsmodel",
                     SearchOption.AllDirectories))
        {
            if (!entry.FilePath.StartsWith("variantmeshes/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                if (importer.ImportModel(entry.FilePath, context) is not null)
                {
                    imported++;
                }
            }
            catch (InvalidDataException exception)
            {
                invalidData++;
                _output.WriteLine($"wsmodel failure: {entry.FilePath}: {exception.Message}");
                string category = exception.Message.Contains("geometry", StringComparison.OrdinalIgnoreCase)
                    ? "missing-or-invalid-geometry"
                    : "invalid-data";
                reasons[category] = reasons.GetValueOrDefault(category) + 1;
            }
            catch (NotSupportedException exception)
            {
                unsupported++;
                _output.WriteLine($"wsmodel failure: {entry.FilePath}: {exception.Message}");
                string category = exception.Message.Contains("no LODs", StringComparison.Ordinal)
                    ? "zero-lods"
                    : "unsupported-model";
                reasons[category] = reasons.GetValueOrDefault(category) + 1;
            }
            catch (Exception exception)
            {
                otherFailures++;
                _output.WriteLine($"wsmodel failure: {entry.FilePath}: {exception.Message}");
                reasons[$"other:{exception.GetType().Name}"] = reasons.GetValueOrDefault($"other:{exception.GetType().Name}") + 1;
            }
        }

        _output.WriteLine(
            $"wsmodel census: imported={imported}; invalidData={invalidData}; unsupported={unsupported}; " +
            $"otherFailures={otherFailures}; reasons={FormatCounts(reasons)}");
        Assert.Equal(0, otherFailures);
    }

    [ThreeKingdomsFact]
    [Trait("Category", "Interactive")]
    public void InstalledProofSkinsResolveSkeletonsAndReconstructBind()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var importer = new ThreeKingdomsModelImporter(new ExternalImportDiagnostics());

        ImportedModel helmet = importer.ImportModel(
            "variantmeshes/_variantmodels/character/human/male/chinese/components/helmets/hat_felt/hat_felt_02.wsmodel",
            context)!;
        AssertReferencedSkin(helmet, "male01", 121);

        ImportedModel horse = importer.ImportModel(
            "variantmeshes/_variantmodels/mount/horse/horse_body_bay_dark_socks_01.wsmodel",
            context)!;
        AssertReferencedSkin(horse, "horse01_3k", 54);
    }

    private void AssertReferencedSkin(ImportedModel model, string skeletonName, int boneCount)
    {
        Assert.Equal(ImportedSkeletonOrigin.Referenced, model.SkeletonOrigin);
        Assert.Equal(skeletonName, model.Skeleton.Name);
        Assert.Equal(boneCount, model.Skeleton.Bones.Count);
        ImportedMesh mesh = Assert.IsType<ImportedMesh>(Assert.Single(model.SubObjects).RenderObject);
        Assert.True(mesh.IsSkinned);

        // Bind world comes from BindLocalMatrix parent chains, independent of the stored InverseBindMatrix.
        Matrix4x4[] worlds = BindWorlds(model.Skeleton);
        float maxSumError = 0f;
        float maxReconstructionError = 0f;
        foreach (ImportedVertex vertex in mesh.Vertices)
        {
            uint[] indices = { vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2, vertex.BoneIndex3 };
            float[] weights = { vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.BoneWeight3 };
            Assert.All(weights, weight => Assert.True(float.IsFinite(weight)));
            foreach (uint index in indices)
            {
                Assert.True(index < boneCount, $"{skeletonName}: bone index {index} outside {boneCount} bones.");
            }

            maxSumError = Math.Max(maxSumError, MathF.Abs(weights.Sum() - 1f));
            var reconstructed = Vector3.Zero;
            for (int slot = 0; slot < 4; slot++)
            {
                if (weights[slot] == 0f)
                {
                    continue;
                }

                Matrix4x4 skin = model.Skeleton.Bones[(int)indices[slot]].InverseBindMatrix * worlds[indices[slot]];
                reconstructed += weights[slot] * Vector3.Transform(vertex.Position, skin);
            }

            maxReconstructionError = Math.Max(maxReconstructionError, Vector3.Distance(reconstructed, vertex.Position));
        }

        _output.WriteLine(
            $"{skeletonName}: vertices={mesh.Vertices.Count}; maxWeightSumError={maxSumError:G3}; " +
            $"maxBindReconstructionError={maxReconstructionError:G3}");
        Assert.InRange(maxSumError, 0f, 1e-5f);
        Assert.InRange(maxReconstructionError, 0f, 1e-3f);
    }

    private static Matrix4x4[] BindWorlds(ImportedSkeleton skeleton)
    {
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (int bone = 0; bone < worlds.Length; bone++)
        {
            ImportedBone imported = skeleton.Bones[bone];
            worlds[bone] = imported.ParentIndex < 0
                ? imported.BindLocalMatrix
                : imported.BindLocalMatrix * worlds[imported.ParentIndex];
        }

        return worlds;
    }

    private static void ValidateMaterial(
        ImportedMesh mesh,
        FileSystem fileSystem,
        ExternalImportDiagnostics diagnostics)
    {
        ImportedMaterial material = Assert.Single(mesh.Materials);
        ImportedPbrMetallicRoughness pbr = Assert.IsType<ImportedPbrMetallicRoughness>(material.PbrMetallicRoughness);
        Assert.NotNull(pbr.BaseColorTexture);
        Assert.NotNull(pbr.NormalTexture);
        Assert.NotNull(pbr.MetallicRoughnessTexture);
        Assert.Null(pbr.OcclusionTexture);
        Assert.DoesNotContain(
            diagnostics.Entries,
            entry => entry.Reason.Contains("missing_texture", StringComparison.Ordinal));
        Decode(pbr.BaseColorTexture!, fileSystem);
        Decode(pbr.NormalTexture!, fileSystem);
        Decode(pbr.MetallicRoughnessTexture!, fileSystem);
    }

    private static void AssertTextureFormat(
        ImportedMesh mesh,
        ImportedTextureRole role,
        DdsImageFormat expectedFormat,
        bool expectedSrgb,
        FileSystem fileSystem)
    {
        ImportedMaterial material = Assert.Single(mesh.Materials);
        ImportedPbrMetallicRoughness pbr = material.PbrMetallicRoughness!;
        ImportedTextureBinding binding = role switch
        {
            ImportedTextureRole.BaseColor => pbr.BaseColorTexture!,
            ImportedTextureRole.Normal => pbr.NormalTexture!,
            ImportedTextureRole.MetallicRoughness => pbr.MetallicRoughnessTexture!,
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };
        FileSystemEntry entry = fileSystem.GetFile(binding.ImageSource.VirtualPath)!;
        DdsFile dds = DdsFile.FromFileSystemEntry(entry);
        Assert.Equal(expectedFormat, dds.ImageFormat);
        Assert.Equal(expectedSrgb, dds.IsSrgb);
        Decode(binding, fileSystem);
    }

    private static void DecodeMask(ImportedMesh mesh, FileSystem fileSystem)
    {
        ImportedMaterial material = Assert.Single(mesh.Materials);
        string maskPath = material.Properties.Single(property => property.Name == "ThreeKingdomsMask").TextureName!;
        var source = ImportedImageSource.CreateVirtualPath(maskPath);
        DecodedImportedImage image = ImportedImageDecoder.Decode(source, fileSystem);
        Assert.True(image.Width > 0);
        DdsFile dds = DdsFile.FromFileSystemEntry(fileSystem.GetFile(maskPath)!);
        Assert.Equal(DdsImageFormat.Bc3, dds.ImageFormat);
        Assert.True(dds.IsSrgb);
    }

    private static void Decode(ImportedTextureBinding binding, FileSystem fileSystem)
    {
        DecodedImportedImage image = ImportedImageDecoder.Decode(binding.ImageSource, fileSystem);
        Assert.True(image.Width > 0);
        Assert.True(image.Height > 0);
    }

    private static string FormatCounts(IEnumerable<KeyValuePair<string, int>> counts)
    {
        return string.Join(",", counts.Select(pair => $"{pair.Key}:{pair.Value}"));
    }

    private static string FormatCounts(IEnumerable<KeyValuePair<uint, int>> counts)
    {
        return string.Join(",", counts.Select(pair => $"{pair.Key}:{pair.Value}"));
    }
}
