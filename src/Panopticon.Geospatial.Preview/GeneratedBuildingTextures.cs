using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Graphics.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Veldrid.ImageSharp;

namespace Panopticon.Geospatial.Preview;

/// <summary>Converts R3-01 base-colour materials into package textures and bindings. Only base colour ships.</summary>
public static class GeneratedBuildingTextures
{
    public const int TextureSize = 512;

    private static readonly string[] Roles = ["wall_brick", "wall_plaster", "roof_slate", "roof_clay"];
    private static readonly JsonSerializerOptions CatalogOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions ProvenanceOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>Loads the material catalog, resamples its base-colour maps, and creates variant bindings.</summary>
    public static bool TryLoad(string directory, [NotNullWhen(true)] out BuildingTextureSet? textures, [NotNullWhen(false)] out string? error)
    {
        textures = null;
        error = null;

        if (!Directory.Exists(directory))
        {
            return Fail($"Material directory '{directory}' does not exist.", out error);
        }

        var catalogPath = Path.Combine(directory, "materials.json");
        var licensePath = Path.Combine(directory, "LICENSES.md");

        if (!File.Exists(catalogPath))
        {
            return Fail("The material directory is missing materials.json.", out error);
        }

        if (!File.Exists(licensePath))
        {
            return Fail("The material directory is missing LICENSES.md.", out error);
        }

        GeneratedBuildingTextureCatalog? catalog;

        try
        {
            catalog = JsonSerializer.Deserialize<GeneratedBuildingTextureCatalog>(File.ReadAllText(catalogPath), CatalogOptions);
        }
        catch (JsonException ex)
        {
            return Fail($"materials.json could not be parsed: {ex.Message}", out error);
        }

        if (catalog?.Materials is null)
        {
            return Fail("materials.json has no materials array.", out error);
        }

        var licenseText = File.ReadAllText(licensePath);
        var files = new List<BuildingTextureFile>(5);
        var textureRecords = new List<GeneratedBuildingTextureProvenanceTexture>(4);
        var means = new Dictionary<string, Vector3>(StringComparer.Ordinal);

        foreach (var role in Roles)
        {
            var matches = catalog.Materials.Where(material => material.Role == role).ToArray();

            if (matches.Length != 1)
            {
                return Fail($"materials.json must contain exactly one material for role '{role}'.", out error);
            }

            var material = matches[0];

            if (material.Maps is null || string.IsNullOrWhiteSpace(material.Maps.Basecolor))
            {
                return Fail($"Material for role '{role}' must specify a non-blank maps.basecolor file.", out error);
            }

            if (Path.GetFileName(material.Maps.Basecolor) != material.Maps.Basecolor)
            {
                return Fail($"Base-color image for role '{role}' must be a bare file name.", out error);
            }

            var sourcePath = Path.Combine(directory, material.Maps.Basecolor);

            if (!File.Exists(sourcePath))
            {
                return Fail($"Base-color image '{material.Maps.Basecolor}' for role '{role}' does not exist.", out error);
            }

            byte[] source;
            Image<Rgba32> image;

            try
            {
                source = File.ReadAllBytes(sourcePath);
                image = Image.Load<Rgba32>(new DecoderOptions { SkipMetadata = true }, source);
            }
            catch (Exception ex) when (ex is ImageFormatException or InvalidImageContentException or InvalidDataException)
            {
                return Fail($"Base-color image '{material.Maps.Basecolor}' for role '{role}' could not be decoded: {ex.Message}", out error);
            }

            using (image)
            {
                var width = image.Width;
                var height = image.Height;
                image.Mutate(context => context.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Crop,
                    Size = new Size(TextureSize, TextureSize),
                    Sampler = KnownResamplers.Lanczos3,
                }));
                var rgba = new byte[TextureSize * TextureSize * 4];
                image.CopyPixelDataTo(rgba);
                double red = 0;
                double green = 0;
                double blue = 0;

                for (var index = 0; index < rgba.Length; index += 4)
                {
                    red += SrgbTransfer.ToLinear(rgba[index] / 255f);
                    green += SrgbTransfer.ToLinear(rgba[index + 1] / 255f);
                    blue += SrgbTransfer.ToLinear(rgba[index + 2] / 255f);
                }

                var mean = new Vector3(
                    (float)(red / (TextureSize * TextureSize)),
                    (float)(green / (TextureSize * TextureSize)),
                    (float)(blue / (TextureSize * TextureSize)));
                var name = role + ".rgba8";
                files.Add(new BuildingTextureFile(
                    name,
                    MapPackageFormat.BuildingTexturePath(name),
                    MapPackageFormat.EncodingRgba8,
                    TextureSize,
                    TextureSize,
                    rgba));
                means.Add(role, mean);
                textureRecords.Add(new GeneratedBuildingTextureProvenanceTexture(
                    name,
                    role,
                    material.AssetId,
                    material.Url,
                    material.Maps.Basecolor,
                    Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant(),
                    width,
                    height,
                    material.TileSizeMeters,
                    Convert.ToHexString(SHA256.HashData(rgba)).ToLowerInvariant(),
                    mean.X,
                    mean.Y,
                    mean.Z));
            }
        }

        var bindings = new List<BuildingTextureBinding>(8);
        var provenanceBindings = new List<GeneratedBuildingTextureProvenanceBinding>(8);
        // Wall targets are palette colours so textured walls keep the palette's four tones on average; roof targets are lifted because the roof source maps average 0.2 sRGB and would render near-black under the generated daylight, and roofs take the whole ambient term because both slopes face the sky.
        var targets = new (string Role, Vector3 Target, double Ambient)[]
        {
            ("wall_plaster", GeneratedBuildingPalette.ColorFor(0), .4),
            ("wall_brick", GeneratedBuildingPalette.ColorFor(1), .4),
            ("wall_plaster", GeneratedBuildingPalette.ColorFor(2), .4),
            ("wall_brick", GeneratedBuildingPalette.ColorFor(3), .4),
            ("roof_slate", new(.46f, .48f, .53f), 1),
            ("roof_clay", new(.64f, .40f, .29f), 1),
            ("roof_slate", new(.50f, .46f, .41f), 1),
            ("roof_clay", new(.58f, .47f, .37f), 1),
        };

        for (var variant = 0; variant < targets.Length; variant++)
        {
            var item = targets[variant];
            var mean = means[item.Role];
            var tint = new Vector3(
                SrgbTransfer.ToSrgb(SrgbTransfer.ToLinear(item.Target.X) / mean.X),
                SrgbTransfer.ToSrgb(SrgbTransfer.ToLinear(item.Target.Y) / mean.Y),
                SrgbTransfer.ToSrgb(SrgbTransfer.ToLinear(item.Target.Z) / mean.Z));
            var textureName = item.Role + ".rgba8";
            bindings.Add(new BuildingTextureBinding(variant, textureName, tint.X, tint.Y, tint.Z, item.Ambient));
            provenanceBindings.Add(new GeneratedBuildingTextureProvenanceBinding(
                variant,
                textureName,
                item.Target.X,
                item.Target.Y,
                item.Target.Z,
                item.Ambient,
                tint.X,
                tint.Y,
                tint.Z));
        }

        var imageSharpAssembly = typeof(Image).Assembly;
        var libraryVersion = imageSharpAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? imageSharpAssembly.GetName().Version?.ToString()
            ?? "unknown";
        var document = new GeneratedBuildingTextureProvenance(
            1,
            catalog.License,
            licenseText,
            new GeneratedBuildingTextureConversion(
                "SixLabors.ImageSharp",
                libraryVersion,
                "centre square crop, Lanczos3 resample",
                "rgba8, row-major, top row first, opaque alpha",
                TextureSize),
            textureRecords,
            provenanceBindings);
        var json = JsonSerializer.Serialize(document, ProvenanceOptions).Replace("\r\n", "\n") + "\n";
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        files.Add(new BuildingTextureFile(
            "provenance.json",
            MapPackageFormat.BuildingTexturePath("provenance.json"),
            MapPackageFormat.EncodingJson,
            0,
            0,
            bytes));
        textures = new BuildingTextureSet(files, bindings);
        return true;
    }

    private static bool Fail(string message, out string? error)
    {
        error = message;
        return false;
    }
}
