using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Tests.Data;
using Panopticon.Tools.TestHarness;
using Xunit;

namespace Panopticon.Tests.Content.Importing;

/// <summary>
/// OP #566 proof-model checks for the BFME family. The import tests need no graphics device; the
/// materialization tests need one (RequiresGraphicsDevice). Each game runs only when its install
/// environment variable is set.
/// </summary>
public sealed class SageW3dProofImportTests
{
    private static readonly string[] AllowedFamilies =
    [
        ImportedMaterial.FixedFunctionFamily,
        "NormalMapped",
        "Simple",
    ];

    [GameFact(SageGame.Bfme)]
    public void BfmeProofModelsImportWithResolvableTextures()
    {
        AssertProofModelsImport(SageGame.Bfme);
    }

    [GameFact(SageGame.Bfme2)]
    public void Bfme2ProofModelsImportWithResolvableTextures()
    {
        AssertProofModelsImport(SageGame.Bfme2);
    }

    [GameFact(SageGame.Bfme2Rotwk)]
    public void RotwkProofModelsImportWithResolvableTextures()
    {
        AssertProofModelsImport(SageGame.Bfme2Rotwk);
    }

    [GameFact(SageGame.Bfme2, RequiresGraphicsDevice = true)]
    public void Bfme2WbcaveMaterializesPerFaceNormalMapped()
    {
        AssertMaterializes(SageGame.Bfme2, "wbcave_d2a", "NormalMapped", materialCount: 2);
    }

    [GameFact(SageGame.Bfme2, RequiresGraphicsDevice = true)]
    public void Bfme2WbcaveMaterialsCarryDistinctDiffuseTextures()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.Bfme2);
        using var fileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        using var graphics = new TestGraphicsContext(fileSystem, strategy);

        var imported = strategy.ModelImporter.ImportModel("wbcave_d2a", new AssetImportContext(fileSystem, SageW3dProofScenario.Language));
        Assert.NotNull(imported);
        var model = ImportedModelMaterializer.MaterializeModel(imported, graphics.Context);
        Assert.Equal(imported.SubObjects.Count, model.SubObjects.Length);

        var mesh = Assert.Single(imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>());
        Assert.Equal(2, mesh.Materials.Count);
        Assert.All(mesh.Materials, material => Assert.Equal("NormalMapped", material.ShaderFamily));

        var perMaterial = mesh.Materials
            .Select(material => TextureNamesOf(material).OrderBy(name => name, StringComparer.Ordinal).ToArray())
            .ToList();
        Assert.NotEqual(perMaterial[0], perMaterial[1]);
        var all = perMaterial.SelectMany(names => names).ToList();
        Assert.Contains("WBStone_D1.tga", all, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("WBCave_D1.tga", all, StringComparer.OrdinalIgnoreCase);
    }

    [GameFact(SageGame.Bfme2Rotwk, RequiresGraphicsDevice = true)]
    public void RotwkKupetraryMaterializesNormalMappedMeshes()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.Bfme2Rotwk);
        using var fileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        using var graphics = new TestGraphicsContext(fileSystem, strategy);

        var imported = strategy.ModelImporter.ImportModel("kupetrary_skn", new AssetImportContext(fileSystem, SageW3dProofScenario.Language));
        Assert.NotNull(imported);
        var model = ImportedModelMaterializer.MaterializeModel(imported, graphics.Context);
        Assert.Equal(imported.SubObjects.Count, model.SubObjects.Length);

        var meshes = imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
        Assert.Equal(3, meshes.Count);
        Assert.All(meshes.SelectMany(mesh => mesh.Materials), material => Assert.Equal("NormalMapped", material.ShaderFamily));

        var all = meshes.SelectMany(mesh => mesh.Materials).SelectMany(TextureNamesOf).ToList();
        Assert.Contains("KUPetrary.tga", all, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("KUPetrary_Normal.tga", all, StringComparer.OrdinalIgnoreCase);
    }

    [GameFact(SageGame.Bfme2, RequiresGraphicsDevice = true)]
    public void Bfme2InstallerLoadsDiffuseAsSrgbUnderLinearHost()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.Bfme2);
        using var fileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();

        var loader = SageTextureInstaller.CreateSourceLoader(strategy, ColourSpaceMode.Linear);
        using var graphics = new TestGraphicsContext(fileSystem, strategy);
        var loaded = loader.Load("WBStone_D1.tga", string.Empty, graphics.Context);

        Assert.NotNull(loaded);
        Assert.EndsWith("_SRgb", loaded.Texture.Format.ToString());
    }

    [GameFact(SageGame.Bfme2, RequiresGraphicsDevice = true)]
    public void Bfme2InstalledNormalMapsBindDataRoleUnormUnderLinearHost()
    {
        Assert.Contains(OnDemandTextureLoader.DataRole, SageTextureInstaller.RequestedRoles);

        var installation = InstalledFilesTestData.GetInstallation(SageGame.Bfme2);
        using var fileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        strategy.ColourSpace = ColourSpaceMode.Linear;
        using var graphics = new TestGraphicsContext(fileSystem, strategy);

        var imported = strategy.ModelImporter.ImportModel("wbcave_d2a", new AssetImportContext(fileSystem, SageW3dProofScenario.Language));
        Assert.NotNull(imported);
        ImportedModelMaterializer.MaterializeModel(imported, graphics.Context);

        var normalMaps = imported.SubObjects
            .Select(subObject => subObject.RenderObject)
            .OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Materials)
            .SelectMany(material => material.Properties)
            .Where(property => property.Kind == ImportedMaterialPropertyKind.TextureName && property.Name == "NormalMap")
            .Select(property => property.TextureName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.NotEmpty(normalMaps);

        foreach (var name in normalMaps)
        {
            var bound = graphics.Context.AssetStore.Textures.FindLoaded(name, OnDemandTextureLoader.DataRole);
            Assert.NotNull(bound);
            Assert.False(
                bound.Texture.Format.ToString().EndsWith("_SRgb", StringComparison.Ordinal),
                $"Normal map '{name}' is bound as {bound.Texture.Format} under a linear host; expected a data (UNorm) format.");
        }
    }

    private static IEnumerable<string> TextureNamesOf(ImportedMaterial material)
    {
        return material.Properties
            .Where(property => property.Kind == ImportedMaterialPropertyKind.TextureName)
            .Select(property => property.TextureName);
    }

    [GameFact(SageGame.Bfme2, RequiresGraphicsDevice = true)]
    public void Bfme2WbspdptMeshFamiliesFollowDefaultFxPerMesh()
    {
        AssertMeshFamilies(SageGame.Bfme2, "wbspdpt_skn", meshCount: 6, simpleMeshes: ["SPI PIT", "ROCK"]);
    }

    [GameFact(SageGame.Bfme2, RequiresGraphicsDevice = true)]
    public void Bfme2GumaarmsSknlMeshFamiliesFollowDefaultW3dFxPerMesh()
    {
        AssertMeshFamilies(SageGame.Bfme2, "gumaarms_sknl", meshCount: 3, simpleMeshes: ["BAT_SHIELD"]);
    }

    [GameFact(SageGame.Bfme2Rotwk, RequiresGraphicsDevice = true)]
    public void RotwkKbpostgatenMaterializesPerFaceNormalMapped()
    {
        AssertMaterializes(SageGame.Bfme2Rotwk, "kbpostgaten_al", "NormalMapped", materialCount: 2);
    }

    [GameFact(SageGame.Bfme)]
    public void BfmeAnimatedClipsBindByPivotName()
    {
        AssertAnimatedClipsBind(SageGame.Bfme);
    }

    [GameFact(SageGame.Bfme2)]
    public void Bfme2AnimatedClipsBindByPivotName()
    {
        AssertAnimatedClipsBind(SageGame.Bfme2);
    }

    [GameFact(SageGame.Bfme2Rotwk)]
    public void RotwkAnimatedClipsBindByPivotName()
    {
        AssertAnimatedClipsBind(SageGame.Bfme2Rotwk);
    }

    [GameFact(SageGame.Bfme)]
    public void BfmeMumakilMeshHasSecondBoneWeights()
    {
        AssertHasSecondBoneWeights(SageGame.Bfme, "mumumakil_skn", "MUMAKIL_MESH");
    }

    [GameFact(SageGame.Bfme2Rotwk)]
    public void RotwkBrownWolfMeshHasSecondBoneWeights()
    {
        AssertHasSecondBoneWeights(SageGame.Bfme2Rotwk, "kuorcrider_skn", "BROWNWOLF01");
    }

    [Fact]
    public void BindToPivotNamesThrowsForOutOfRangePivotAndUnknownName()
    {
        var keyframes = new[] { ImportedKeyframe.FromFloat(TimeSpan.Zero, 1f) };
        var outOfRange = new ImportedAnimation(
            "skl.clip",
            TimeSpan.FromSeconds(1),
            [new ImportedAnimationChannel(5, ImportedAnimationChannelType.TranslationX, keyframes)]);
        var outOfRangeError = Assert.Throws<InvalidDataException>(
            () => SageW3dAnimatedProof.BindToPivotNames(outOfRange, ["ROOT"], ["ROOT"]));
        Assert.Contains("skl.clip", outOfRangeError.Message, StringComparison.Ordinal);
        Assert.Contains("pivot 5", outOfRangeError.Message, StringComparison.Ordinal);

        var unknown = new ImportedAnimation(
            "skl.clip",
            TimeSpan.FromSeconds(1),
            [new ImportedAnimationChannel(0, ImportedAnimationChannelType.TranslationX, keyframes)]);
        var unknownError = Assert.Throws<InvalidDataException>(
            () => SageW3dAnimatedProof.BindToPivotNames(unknown, ["ROOT"], ["OTHER"]));
        Assert.Contains("skl.clip", unknownError.Message, StringComparison.Ordinal);
        Assert.Contains("'ROOT'", unknownError.Message, StringComparison.Ordinal);
    }

    private static void AssertAnimatedClipsBind(SageGame game)
    {
        var entries = SageW3dAnimatedProof.Plan.Where(entry => entry.Game == game).ToList();
        Assert.NotEmpty(entries);

        var installation = InstalledFilesTestData.GetInstallation(game);
        using var fileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        var context = new AssetImportContext(fileSystem, SageW3dProofScenario.Language);
        var resolver = SageW3dProofScenario.ModelResolverFor(game);

        foreach (var entry in entries)
        {
            var imported = strategy.ModelImporter.ImportModel(entry.Model, context);
            Assert.NotNull(imported);
            var clip = new W3dAnimationImporter(resolver).ImportAnimation($"{entry.Skeleton}.{entry.Clip}", context);
            Assert.NotNull(clip);

            var pivots = SageW3dAnimatedProof.ReadPivotNames(fileSystem, resolver, entry.Skeleton);
            var bones = imported.Skeleton.Bones.Select(bone => bone.Name).ToList();
            var bound = SageW3dAnimatedProof.BindToPivotNames(clip, pivots, bones);

            Assert.Equal(clip.Channels.Count, bound.Channels.Count);
            Assert.All(bound.Channels, channel =>
            {
                Assert.Equal(ImportedAnimationTargetKind.BoneName, channel.Target.Kind);
                Assert.Contains(channel.Target.BoneName, bones, StringComparer.OrdinalIgnoreCase);
            });
        }
    }

    private static void AssertHasSecondBoneWeights(SageGame game, string modelName, string meshName)
    {
        var installation = InstalledFilesTestData.GetInstallation(game);
        using var fileSystem = installation.CreateFileSystem();
        var importer = installation.Game.CreateAssetLoadStrategy().ModelImporter;
        var imported = importer.ImportModel(modelName, new AssetImportContext(fileSystem, SageW3dProofScenario.Language));
        Assert.NotNull(imported);

        var mesh = Assert.IsType<ImportedMesh>(
            Assert.Single(imported.SubObjects, subObject => subObject.DisplayName == meshName).RenderObject);
        Assert.True(mesh.IsSkinned);
        Assert.Contains(mesh.Vertices, vertex => vertex.BoneWeight1 > 0f);
    }

    private static void AssertProofModelsImport(SageGame game)
    {
        var installation = InstalledFilesTestData.GetInstallation(game);
        using var fileSystem = installation.CreateFileSystem();
        var importer = installation.Game.CreateAssetLoadStrategy().ModelImporter;
        var context = new AssetImportContext(fileSystem, SageW3dProofScenario.Language);
        var resolver = SageTextureInstaller.ResolverFor(game);

        foreach (var name in SageW3dProofScenario.ModelNames(game).Concat(SageW3dProofScenario.SupplementaryModelNames(game)))
        {
            var imported = importer.ImportModel(name, context);
            Assert.NotNull(imported);

            var materials = imported.SubObjects
                .Select(subObject => subObject.RenderObject)
                .OfType<ImportedMesh>()
                .SelectMany(mesh => mesh.Materials)
                .ToList();
            Assert.NotEmpty(materials);
            foreach (var material in materials)
            {
                Assert.Contains(material.ShaderFamily, AllowedFamilies);
            }

            foreach (var textureName in SageW3dProofScenario.TextureNamesOf(imported).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Assert.NotNull(SageTextureInstaller.FindSourcePath(resolver, fileSystem, textureName, SageW3dProofScenario.Language));
            }
        }
    }

    /// <summary>
    /// Materializes a model and checks each mesh's single material family by mesh name: the listed
    /// meshes use the Simple family, every other mesh uses FixedFunction.
    /// </summary>
    private static void AssertMeshFamilies(SageGame game, string name, int meshCount, string[] simpleMeshes)
    {
        var installation = InstalledFilesTestData.GetInstallation(game);
        using var fileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        using var graphics = new TestGraphicsContext(fileSystem, strategy);

        var imported = strategy.ModelImporter.ImportModel(name, new AssetImportContext(fileSystem, SageW3dProofScenario.Language));
        Assert.NotNull(imported);

        var model = ImportedModelMaterializer.MaterializeModel(imported, graphics.Context);
        Assert.Equal(imported.SubObjects.Count, model.SubObjects.Length);

        var meshes = imported.SubObjects
            .Where(subObject => subObject.RenderObject is ImportedMesh)
            .Select(subObject => (Name: subObject.DisplayName, Mesh: (ImportedMesh)subObject.RenderObject))
            .ToList();
        Assert.Equal(meshCount, meshes.Count);
        foreach (var entry in meshes)
        {
            Assert.Single(entry.Mesh.Materials);
        }

        var simple = meshes
            .Where(entry => entry.Mesh.Materials[0].ShaderFamily == "Simple")
            .Select(entry => entry.Name)
            .OrderBy(entry => entry, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(simpleMeshes.OrderBy(entry => entry, StringComparer.Ordinal).ToArray(), simple);

        foreach (var entry in meshes.Where(entry => !simpleMeshes.Contains(entry.Name)))
        {
            Assert.Equal(ImportedMaterial.FixedFunctionFamily, entry.Mesh.Materials[0].ShaderFamily);
        }
    }

    private static void AssertMaterializes(SageGame game, string name, string expectedFamily, int materialCount)
    {
        var installation = InstalledFilesTestData.GetInstallation(game);
        using var fileSystem = installation.CreateFileSystem();
        var strategy = installation.Game.CreateAssetLoadStrategy();
        using var graphics = new TestGraphicsContext(fileSystem, strategy);

        var imported = strategy.ModelImporter.ImportModel(name, new AssetImportContext(fileSystem, SageW3dProofScenario.Language));
        Assert.NotNull(imported);

        var model = ImportedModelMaterializer.MaterializeModel(imported, graphics.Context);
        Assert.Equal(imported.SubObjects.Count, model.SubObjects.Length);

        var materials = imported.SubObjects
            .Select(subObject => subObject.RenderObject)
            .OfType<ImportedMesh>()
            .SelectMany(mesh => mesh.Materials)
            .ToList();
        Assert.All(materials, material => Assert.Equal(expectedFamily, material.ShaderFamily));
        Assert.Equal(materialCount, materials.Count);
    }
}
