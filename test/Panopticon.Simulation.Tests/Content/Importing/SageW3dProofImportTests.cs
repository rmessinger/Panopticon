using System;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Importing;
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

    private static void AssertProofModelsImport(SageGame game)
    {
        var installation = InstalledFilesTestData.GetInstallation(game);
        using var fileSystem = installation.CreateFileSystem();
        var importer = installation.Game.CreateAssetLoadStrategy().ModelImporter;
        var context = new AssetImportContext(fileSystem, SageW3dProofScenario.Language);
        var resolver = SageTextureInstaller.ResolverFor(game);

        foreach (var name in SageW3dProofScenario.ModelNames(game))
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
