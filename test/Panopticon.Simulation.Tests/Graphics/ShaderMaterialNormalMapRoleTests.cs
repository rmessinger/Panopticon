using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Tests.Content;
using Panopticon.Tests.Content.Importing;
using Veldrid;
using Xunit;

namespace Panopticon.Tests.Graphics;

/// <summary>
/// Materializes a NormalMapped quad and observes which (name, role) textures the material path loads.
/// The normal map must load under the data role, so a linear host keeps it UNorm.
/// </summary>
[Collection("GraphicsTests")]
public sealed class ShaderMaterialNormalMapRoleTests
{
    private const string DiffuseName = "diffuse.tga";
    private const string NormalName = "normal.tga";

    [GraphicsFact]
    public void LinearHost_BindsNormalMapAsDataAndDiffuseAsSrgb()
    {
        AssertBindings(ColourSpaceMode.Linear, PixelFormat.R8_G8_B8_A8_UNorm_SRgb);
    }

    [GraphicsFact]
    public void LegacyHost_BindsDiffuseAndNormalMapAsUnorm()
    {
        AssertBindings(ColourSpaceMode.LegacyGamma, PixelFormat.R8_G8_B8_A8_UNorm);
    }

    private static void AssertBindings(ColourSpaceMode colourSpace, PixelFormat expectedDiffuseFormat)
    {
        var files = new MemoryFileSystem();
        files.AddFile("art/textures/" + DiffuseName, ShaderMaterialTestData.Tga(2, 2, (_, _) => (200, 100, 50)));
        files.AddFile("art/textures/" + NormalName, ShaderMaterialTestData.FlatNormalTga());

        var strategy = OnDemandAssetLoadStrategy.CreateTextureOnly(PathResolvers.StandardTexture);
        strategy.ColourSpace = colourSpace;
        using var graphics = new TestGraphicsContext(files, strategy);

        var imported = ShaderMaterialTestData.QuadModel(ShaderMaterialTestData.NormalMapped(DiffuseName, NormalName));
        ImportedModelMaterializer.MaterializeModel(imported, graphics.Context);

        var store = graphics.Context.AssetStore;
        var diffuse = store.Textures.FindLoaded(DiffuseName, string.Empty);
        Assert.NotNull(diffuse);
        Assert.Equal(expectedDiffuseFormat, diffuse.Texture.Format);

        if (colourSpace == ColourSpaceMode.Linear)
        {
            // Linear host: the normal map must be the data-role variant, UNorm.
            var normal = store.Textures.FindLoaded(NormalName, OnDemandTextureLoader.DataRole);
            Assert.NotNull(normal);
            Assert.Equal(PixelFormat.R8_G8_B8_A8_UNorm, normal.Texture.Format);
            return;
        }

        // Legacy host: every role the normal map loads under is UNorm, so the role choice is not observable here.
        var normalVariants = new[] { string.Empty, OnDemandTextureLoader.DataRole }
            .Select(role => store.Textures.FindLoaded(NormalName, role))
            .Where(texture => texture is not null)
            .ToList();
        Assert.NotEmpty(normalVariants);
        Assert.All(normalVariants, texture => Assert.Equal(PixelFormat.R8_G8_B8_A8_UNorm, texture!.Texture.Format));
    }
}
