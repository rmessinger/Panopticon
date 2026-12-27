#nullable enable

using System;
using System.IO;
using Panopticon.Content.Importing.Nif;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.FileFormats.Nif;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Utilities;
using Panopticon.Utilities.Extensions;
using Veldrid;

namespace Panopticon.Content.Importing.Units.Ee2;

/// <summary>
/// Supplies EE2 fixed-function textures from their texcache containers. DXT mips are preserved
/// block-for-block; pixels are never transcoded. A name resolves only through the file system it is
/// given, so the caller's source archives decide what is available.
/// </summary>
internal sealed class Ee2TexcacheTextureProvider : IImportedTextureProvider
{
    private readonly FileSystem _fileSystem;

    public Ee2TexcacheTextureProvider(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
    }

    public bool Exists(string name) => TryResolve(name, out _);

    public Veldrid.Texture Create(GraphicsDevice device, string name)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (!TryResolve(name, out var texcachePath))
        {
            throw new InvalidOperationException($"No texcache entry supplies texture '{name}'.");
        }

        var entry = _fileSystem.GetFile(texcachePath)
            ?? throw new InvalidOperationException($"Texcache entry disappeared: {texcachePath}");

        // Zip entry streams are not seekable; buffer before parsing.
        using var buffered = new MemoryStream();
        using (var stream = entry.Open())
        {
            stream.CopyTo(buffered);
        }

        buffered.Position = 0;

        var file = NifFile.Read(buffered);
        if (file.Blocks.Count != 1 || file.Blocks[0] is not NifPixelData pixelData)
        {
            throw new InvalidDataException(
                $"Texcache '{texcachePath}' does not hold a single NiPixelData block.");
        }

        return CreateTexture(device, pixelData, texcachePath);
    }

    private bool TryResolve(string name, out string texcachePath)
    {
        return NifMaterialConverter.TryResolveTexcache(name, new AssetImportContext(_fileSystem, null), out texcachePath);
    }

    public static Veldrid.Texture CreateTexture(GraphicsDevice graphicsDevice, NifPixelData pixelData, string debugName)
    {
        var mips = new TextureMipMapData[pixelData.Mips.Count];
        for (var i = 0; i < mips.Length; i++)
        {
            var mip = pixelData.Mips[i];
            var size = pixelData.GetMipSize(i);
            var data = new byte[size];
            Array.Copy(pixelData.PixelData, (long)mip.Offset, data, 0, size);
            var bytesPerRow = pixelData.BytesPerBlock * Math.Max(1u, (mip.Width + 3) / 4);
            mips[i] = new TextureMipMapData(
                data,
                bytesPerRow,
                (uint)size,
                mip.Width,
                mip.Height);
        }

        var texture = graphicsDevice.CreateStaticTexture2D(
            mips[0].Width,
            mips[0].Height,
            1,
            mips,
            MapPixelFormat(pixelData.Format),
            isCubemap: false);
        texture.Name = debugName;
        return texture;
    }

    public static PixelFormat MapPixelFormat(uint nifFormat)
    {
        return nifFormat switch
        {
            NifPixelData.FormatDxt1 => PixelFormat.BC1_Rgba_UNorm,
            NifPixelData.FormatDxt3 => PixelFormat.BC2_UNorm,
            NifPixelData.FormatDxt5 => PixelFormat.BC3_UNorm,
            _ => throw new NotSupportedException($"NIF pixel format {nifFormat} has no BC mapping."),
        };
    }
}
