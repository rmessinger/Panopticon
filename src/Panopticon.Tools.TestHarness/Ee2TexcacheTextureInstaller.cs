using System.Collections.Generic;
using Panopticon.Content.Importing.Units.Ee2;
using Panopticon.Graphics;
using Panopticon.IO;
using Veldrid;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Registers EE2 texcache textures under their bare source names for the standalone proof scenarios.
/// Decoding lives in <see cref="Ee2TexcacheTextureProvider"/>; the content publish path installs the
/// same textures under source-qualified names through <c>Ee2ModelProvider</c>.
/// </summary>
internal static class Ee2TexcacheTextureInstaller
{
    public static int Install(Game game, FileSystem fileSystem, IEnumerable<string> textureNames)
    {
        var provider = new Ee2TexcacheTextureProvider(fileSystem);
        var installed = 0;
        foreach (var textureName in textureNames)
        {
            if (game.AssetStore.Textures.GetByName(textureName) is not null || !provider.Exists(textureName))
            {
                continue;
            }

            var texture = provider.Create(game.GraphicsDevice, textureName);
            game.AssetStore.Textures.Add(new TextureAsset(texture, textureName));
            installed++;
        }

        return installed;
    }

    public static PixelFormat MapPixelFormat(uint nifFormat) => Ee2TexcacheTextureProvider.MapPixelFormat(nifFormat);
}
