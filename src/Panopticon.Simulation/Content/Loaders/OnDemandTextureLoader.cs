using System;
using System.IO;
using Panopticon.Data.Dds;
using Panopticon.Data.Tga;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Utilities.Extensions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Veldrid;
using Veldrid.ImageSharp;

namespace Panopticon.Content.Loaders;

internal sealed class OnDemandTextureLoader : IVariantAwareAssetLoader<TextureAsset>
{
    /// <summary>
    /// Role key for cutout variants: alpha-tested textures whose mips are
    /// rebuilt to preserve the cutout coverage fraction (WI-G5-02).
    /// </summary>
    public const string CutoutRole = "cutout";

    /// <summary>
    /// Role key for opaque colour variants: textures sampled by materials that neither alpha-test
    /// nor blend, where the authored alpha channel is unused data rather than coverage. Mips are
    /// filtered in linear light with RGB independent of alpha, so an alpha of 0 does not zero RGB.
    /// Only affects the Linear colour space; other modes keep the plain role.
    /// </summary>
    public const string OpaqueRole = "opaque";

    /// <summary>
    /// Role key for data variants: attenuation and lookup maps sampled as authored
    /// encoded data (WI-G6-02); keeps authored mips and UNorm formats under every preset.
    /// </summary>
    public const string DataRole = "data";

    /// <summary>Mirrors FailsAlphaTest in Assets/Shaders/Common.h.</summary>
    internal const float CutoutCutoff = 0.37647f;

    private static readonly string[] PossibleFileExtensions = new[]
    {
        ".dds",
        ".tga",
        ".jpg"
    };

    private readonly bool _generateMipMaps;
    private readonly bool _srgbColour;
    private readonly IPathResolver _pathResolver;

    public OnDemandTextureLoader(
        bool generateMipMaps,
        IPathResolver pathResolver,
        ColourSpaceMode colourSpace = ColourSpaceMode.LegacyGamma)
    {
        _generateMipMaps = generateMipMaps;
        _srgbColour = colourSpace == ColourSpaceMode.Linear;
        _pathResolver = pathResolver;
    }

    public TextureAsset Load(string name, AssetLoadContext context)
    {
        return Load(name, string.Empty, context);
    }

    public TextureAsset Load(string name, string role, AssetLoadContext context)
    {
        // Find it in the file system.
        FileSystemEntry entry = null;
        foreach (var path in _pathResolver.GetPaths(name, context.Language))
        {
            foreach (var possibleFileExtension in PossibleFileExtensions)
            {
                var possibleFilePath = Path.ChangeExtension(path, possibleFileExtension);
                entry = context.FileSystem.GetFile(possibleFilePath);
                if (entry != null)
                {
                    break;
                }
            }

            if (entry != null)
            {
                break;
            }
        }

        if (entry == null)
        {
            return null;
        }

        Texture texture;
        if (role == CutoutRole)
        {
            texture = LoadCutoutImpl(entry, context.FileSystem, context.GraphicsDevice);
        }
        else if (role == DataRole || !_srgbColour)
        {
            texture = LoadImpl(entry, context.FileSystem, context.GraphicsDevice);
        }
        else if (role == OpaqueRole)
        {
            texture = LoadColourImpl(entry, context.FileSystem, context.GraphicsDevice, premultiplyAlpha: false);
        }
        else if (role.Length == 0)
        {
            texture = LoadColourImpl(entry, context.FileSystem, context.GraphicsDevice);
        }
        else
        {
            throw new InvalidOperationException($"Unknown texture role \"{role}\".");
        }

        texture.Name = entry.FilePath;
        return new TextureAsset(texture, name);
    }

    private Texture LoadImpl(FileSystemEntry entry, FileSystem fileSystem, GraphicsDevice graphicsDevice)
    {
        switch (Path.GetExtension(entry.FilePath).ToLowerInvariant())
        {
            case ".dds":
                if (!DdsFile.IsDdsFile(entry))
                {
                    goto case ".tga";
                }

                var ddsFile = DdsFile.FromFileSystemEntry(entry);
                return CreateTextureFromDds(ddsFile, graphicsDevice);

            case ".tga":
                var tgaFile = TgaFile.FromFileSystemEntry(entry);
                return CreateTextureFromTga(tgaFile, graphicsDevice);

            case ".jpg":
                return CreateTextureFromJpg(entry, fileSystem, graphicsDevice);

            default:
                throw new InvalidOperationException();
        }
    }

    private Texture CreateTextureFromDds(DdsFile ddsFile, GraphicsDevice graphicsDevice)
    {
        return graphicsDevice.CreateStaticTexture2D(
            ddsFile.Header.Width,
            ddsFile.Header.Height,
            1,
            ddsFile.MipMaps,
            ddsFile.PixelFormat,
            false);
    }

    private Texture CreateTextureFromTga(TgaFile tgaFile, GraphicsDevice graphicsDevice)
    {
        var rgbaData = TgaFile.ConvertPixelsToRgba8(tgaFile);

        using (var tgaImage = Image.LoadPixelData<Rgba32>(
            rgbaData,
            tgaFile.Header.Width,
            tgaFile.Header.Height))
        {
            var imageSharpTexture = new ImageSharpTexture(
                tgaImage,
                _generateMipMaps);

            return CreateFromImageSharpTexture(imageSharpTexture, graphicsDevice);
        }
    }

    private Texture CreateTextureFromJpg(FileSystemEntry entry, FileSystem fileSystem, GraphicsDevice graphicsDevice)
    {
        ImageSharpTexture colorTexture;
        using (var stream = entry.Open())
        {
            colorTexture = new ImageSharpTexture(stream);
        }

        // Sometimes there's a .png sidecar file which contains the alpha channel.
        using (var stream = entry.Open())
        {
            var pngFilePath = Path.ChangeExtension(entry.FilePath, ".png");
            var pngEntry = fileSystem.GetFile(pngFilePath);
            if (pngEntry != null)
            {
                using var pngStream = pngEntry.Open();

                var alphaTexture = new ImageSharpTexture(pngStream);

                if (!colorTexture.Images[0].DangerousTryGetSinglePixelMemory(out var colorPixelSpan))
                {
                    throw new InvalidOperationException("Unable to get image pixelspan.");
                }

                if (!alphaTexture.Images[0].DangerousTryGetSinglePixelMemory(out var alphaPixelSpan))
                {
                    throw new InvalidOperationException("Unable to get image pixelspan.");
                }

                for (var i = 0; i < colorPixelSpan.Length; i++)
                {
                    colorPixelSpan.Span[i].A = alphaPixelSpan.Span[i].A;
                }
            }
        }

        return CreateFromImageSharpTexture(colorTexture, graphicsDevice);
    }

    private Texture CreateFromImageSharpTexture(ImageSharpTexture imageSharpTexture, GraphicsDevice graphicsDevice)
    {
        return imageSharpTexture.CreateDeviceTexture(
            graphicsDevice,
            graphicsDevice.ResourceFactory);
    }

    /// <summary>
    /// Cutout variant: decode the base image to RGBA (authoring format's authored
    /// mips are discarded) and rebuild the chain with coverage-preserving alpha.
    /// The JPG path merges the PNG alpha sidecar into the base before chaining,
    /// which the regular path only does for mip 0.
    /// </summary>
    private Texture LoadCutoutImpl(FileSystemEntry entry, FileSystem fileSystem, GraphicsDevice graphicsDevice)
    {
        switch (Path.GetExtension(entry.FilePath).ToLowerInvariant())
        {
            case ".dds":
                if (!DdsFile.IsDdsFile(entry))
                {
                    goto case ".tga";
                }

                var ddsFile = DdsFile.FromFileSystemEntry(entry);
                using (var ddsBase = DdsBlockDecoder.DecodeBaseMip(ddsFile))
                {
                    return CreateCutoutTexture(ddsBase, graphicsDevice);
                }

            case ".tga":
                var tgaFile = TgaFile.FromFileSystemEntry(entry);
                var rgbaData = TgaFile.ConvertPixelsToRgba8(tgaFile);
                using (var tgaBase = Image.LoadPixelData<Rgba32>(
                    rgbaData,
                    tgaFile.Header.Width,
                    tgaFile.Header.Height))
                {
                    return CreateCutoutTexture(tgaBase, graphicsDevice);
                }

            case ".jpg":
                using (var jpgBase = LoadJpgBaseWithSidecarAlpha(entry, fileSystem))
                {
                    return CreateCutoutTexture(jpgBase, graphicsDevice);
                }

            default:
                throw new InvalidOperationException();
        }
    }

    private Image<Rgba32> LoadJpgBaseWithSidecarAlpha(FileSystemEntry entry, FileSystem fileSystem)
    {
        Image<Rgba32> colorImage;
        using (var stream = entry.Open())
        {
            colorImage = Image.Load<Rgba32>(stream);
        }

        var pngFilePath = Path.ChangeExtension(entry.FilePath, ".png");
        var pngEntry = fileSystem.GetFile(pngFilePath);
        if (pngEntry == null)
        {
            return colorImage;
        }

        using var alphaImage = Image.Load<Rgba32>(pngEntry.Open());
        if (!colorImage.DangerousTryGetSinglePixelMemory(out var colorSpan)
            || !alphaImage.DangerousTryGetSinglePixelMemory(out var alphaSpan))
        {
            throw new InvalidOperationException("Unable to get image pixelspan.");
        }

        for (var i = 0; i < colorSpan.Length; i++)
        {
            colorSpan.Span[i].A = alphaSpan.Span[i].A;
        }

        return colorImage;
    }

    /// <summary>
    /// Colour variant for linear shading (WI-G6-02): mips are rebuilt in linear light and the
    /// upload is sRGB so sampling decodes to linear. Authored DDS block data is decoded and
    /// re-filtered; data-ish DDS formats (DuDv, float) stay authored and UNorm.
    /// </summary>
    private Texture LoadColourImpl(
        FileSystemEntry entry,
        FileSystem fileSystem,
        GraphicsDevice graphicsDevice,
        bool premultiplyAlpha = true)
    {
        switch (Path.GetExtension(entry.FilePath).ToLowerInvariant())
        {
            case ".dds":
                if (!DdsFile.IsDdsFile(entry))
                {
                    goto case ".tga";
                }

                var ddsFile = DdsFile.FromFileSystemEntry(entry);
                return CreateColourTextureFromDds(ddsFile, _generateMipMaps, graphicsDevice, premultiplyAlpha);

            case ".tga":
                var tgaFile = TgaFile.FromFileSystemEntry(entry);
                var rgbaData = TgaFile.ConvertPixelsToRgba8(tgaFile);
                using (var tgaBase = Image.LoadPixelData<Rgba32>(
                    rgbaData,
                    tgaFile.Header.Width,
                    tgaFile.Header.Height))
                {
                    return CreateLinearColourTexture(tgaBase, _generateMipMaps, graphicsDevice, premultiplyAlpha);
                }

            case ".jpg":
                using (var jpgBase = LoadJpgBaseWithSidecarAlpha(entry, fileSystem))
                {
                    return CreateLinearColourTexture(jpgBase, _generateMipMaps, graphicsDevice, premultiplyAlpha);
                }

            default:
                throw new InvalidOperationException();
        }
    }

    /// <summary>
    /// Decodes block-compressed DDS base mips for the linear colour path; uncompressed Rgba8
    /// repacks directly; DuDv and float formats are data and keep the authored upload.
    /// </summary>
    internal static Texture CreateColourTextureFromDds(
        DdsFile ddsFile,
        bool generateMipmaps,
        GraphicsDevice graphicsDevice,
        bool premultiplyAlpha = true)
    {
        var baseMip = ddsFile.MipMaps[0];
        switch (ddsFile.ImageFormat)
        {
            case DdsImageFormat.Bc1:
            case DdsImageFormat.Bc2:
            case DdsImageFormat.Bc3:
                using (var ddsBase = DdsBlockDecoder.DecodeBaseMip(baseMip, ddsFile.ImageFormat))
                {
                    return CreateLinearColourTexture(ddsBase, generateMipmaps, graphicsDevice, premultiplyAlpha);
                }

            case DdsImageFormat.Rgba8:
                using (var rgbaBase = Image.LoadPixelData<Rgba32>(
                    baseMip.Data,
                    (int)baseMip.Width,
                    (int)baseMip.Height))
                {
                    return CreateLinearColourTexture(rgbaBase, generateMipmaps, graphicsDevice, premultiplyAlpha);
                }

            default:
                return graphicsDevice.CreateStaticTexture2D(
                    ddsFile.Header.Width,
                    ddsFile.Header.Height,
                    1,
                    ddsFile.MipMaps,
                    ddsFile.PixelFormat,
                    false);
        }
    }

    /// <summary>
    /// Uploads an sRGB colour texture with a linear-light CPU mip chain, so sampling decodes
    /// to linear and minification no longer darkens (WI-G6-02). Alpha is never rescaled.
    /// </summary>
    internal static Texture CreateLinearColourTexture(
        Image<Rgba32> baseImage,
        bool generateMipmaps,
        GraphicsDevice graphicsDevice,
        bool premultiplyAlpha = true)
    {
        var imageSharpTexture = generateMipmaps
            ? new ImageSharpTexture(LinearMipBuilder.GenerateLinearMipmaps(baseImage, premultiplyAlpha), srgb: true)
            : new ImageSharpTexture(baseImage, mipmap: false, srgb: true);
        return imageSharpTexture.CreateDeviceTexture(graphicsDevice, graphicsDevice.ResourceFactory);
    }

    private Texture CreateCutoutTexture(Image<Rgba32> baseImage, GraphicsDevice graphicsDevice)
    {
        var chain = CoverageMipBuilder.GenerateCoverageMipmaps(baseImage, CutoutCutoff, linearRgb: _srgbColour);
        var imageSharpTexture = new ImageSharpTexture(chain, srgb: _srgbColour);
        return CreateFromImageSharpTexture(imageSharpTexture, graphicsDevice);
    }
}
