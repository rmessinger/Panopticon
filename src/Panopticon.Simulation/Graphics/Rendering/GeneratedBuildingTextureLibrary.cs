using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Graphics.Mathematics;
using Panopticon.Rendering;
using SixLabors.ImageSharp.PixelFormats;
using Veldrid;
using Veldrid.ImageSharp;
using ImageSharp = SixLabors.ImageSharp.Image;

namespace Panopticon.Graphics.Rendering;

internal sealed class GeneratedBuildingTextureLibrary : DisposableBase
{
    private readonly Dictionary<int, Entry> _entries = new();
    public int Count => _entries.Count;

    public GeneratedBuildingTextureLibrary(GraphicsLoadContext loadContext, BuildingTextureSet? textures)
    {
        if (textures is null)
        {
            return;
        }

        try
        {
            foreach (var binding in textures.Bindings)
            {
                var file = textures.Files.FirstOrDefault(candidate => candidate.Name == binding.Texture);
                var fileIsRgba8 = file is not null && file.Encoding == "rgba8";
                var fileBytesMatch = file is not null && file.Width > 0 && file.Height > 0 &&
                    (long)file.Width * file.Height * 4 == file.Bytes.Length;
                var bindingValuesValid =
                    float.IsFinite((float)binding.TintRed) && binding.TintRed > 0 &&
                    float.IsFinite((float)binding.TintGreen) && binding.TintGreen > 0 &&
                    float.IsFinite((float)binding.TintBlue) && binding.TintBlue > 0 &&
                    float.IsFinite((float)binding.AmbientFraction) && binding.AmbientFraction > 0;
                if (!fileIsRgba8 || !fileBytesMatch || !bindingValuesValid)
                {
                    throw new InvalidDataException($"Invalid generated building texture file '{binding.Texture}'.");
                }

                using var baseImage = ImageSharp.LoadPixelData<Rgba32>(file.Bytes, file.Width, file.Height);
                var imageTexture = loadContext.ShaderResources.LinearColourSpace
                    ? new ImageSharpTexture(LinearMipBuilder.GenerateLinearMipmaps(baseImage), srgb: true)
                    : new ImageSharpTexture(baseImage, mipmap: true);
                Texture texture;
                try
                {
                    texture = AddDisposable(imageTexture.CreateDeviceTexture(loadContext.GraphicsDevice, loadContext.GraphicsDevice.ResourceFactory));
                    texture.Name = $"GeneratedBuilding texture {file.Name}";
                    GeneratedBuildingRenderer.TestTextureCreated?.Invoke(texture);
                }
                finally
                {
                    foreach (var image in imageTexture.Images)
                    {
                        if (!ReferenceEquals(image, baseImage))
                        {
                            image.Dispose();
                        }
                    }
                }

                var material = loadContext.ShaderResources.FixedFunction.CreateTransientMaterial(
                    FaceCullMode.Back, true, ComparisonKind.LessEqual, false,
                    BlendFactor.One, BlendFactor.Zero, BlendFactor.Zero,
                    GeneratedBuildingRenderer.TexturedMaterialConstants(binding), texture,
                    loadContext.StandardGraphicsResources.NullTexture);
                AddDisposable(material);
                _entries.Add(binding.MaterialVariant, new Entry(material.Material,
                    GeneratedBuildingRenderer.TintFor(binding, loadContext.ShaderResources.LinearColourSpace)));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool TryGet(int materialVariant, out Material material, out Vector3 tint)
    {
        if (_entries.TryGetValue(materialVariant, out var entry))
        {
            material = entry.Material;
            tint = entry.Tint;
            return true;
        }

        material = null;
        tint = default;
        return false;
    }

    private readonly record struct Entry(Material Material, Vector3 Tint);
}
