#nullable enable annotations
using Panopticon.Graphics;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Rendering;
using Veldrid;

namespace Panopticon.Content.Loaders;

internal sealed class AssetLoadContext
{
    public FileSystem FileSystem { get; }
    public string Language { get; }

    /// <summary>
    /// Null under data-only loading (A1-2); only the on-demand loaders and render-resource
    /// construction read the graphics fields, and both are absent in that mode.
    /// </summary>
    public GraphicsDevice? GraphicsDevice { get; }
    public StandardGraphicsResources? StandardGraphicsResources { get; }
    public ShaderResourceManager? ShaderResources { get; }
    public ShaderSetStore? ShaderSetStore { get; }
    public AssetStore AssetStore { get; }

    /// <summary>
    /// Source id that namespaces fixed-function texture names for imported content. When set, a
    /// texture name resolves only as <c>{TextureNamespace}:{name}</c> inside the scopes already
    /// loaded; the bare name and the host's files are never consulted. Null keeps the host's names.
    /// </summary>
    public string? TextureNamespace { get; }

    public AssetLoadContext(
        FileSystem fileSystem,
        string? language,
        GraphicsDevice? graphicsDevice,
        StandardGraphicsResources? standardGraphicsResources,
        ShaderResourceManager? shaderResources,
        ShaderSetStore? shaderSetStore,
        AssetStore assetStore,
        string? textureNamespace = null)
    {
        FileSystem = fileSystem;
        Language = language;
        GraphicsDevice = graphicsDevice;
        StandardGraphicsResources = standardGraphicsResources;
        ShaderResources = shaderResources;
        ShaderSetStore = shaderSetStore;
        AssetStore = assetStore;
        TextureNamespace = textureNamespace;
    }

    /// <summary>The store name of a namespaced texture, e.g. <c>ee2:Tank.dds</c>.</summary>
    internal static string QualifyTextureName(string textureNamespace, string name) => $"{textureNamespace}:{name}";
}
