using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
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
    public const int TextureSize = 1024;

    private static readonly string[] Roles = ["wall_brick", "wall_plaster", "roof_slate", "roof_clay"];
    private static readonly JsonSerializerOptions CatalogOptions = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly JsonSerializerOptions ProvenanceOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>Loads the material catalog, resamples its base-colour maps, and creates variant bindings.</summary>
    public static bool TryLoad(string directory, [NotNullWhen(true)] out BuildingTextureSet? textures, [NotNullWhen(false)] out string? error)
    {
        return TryLoadCore(directory, null, out textures, out error);
    }

    /// <summary>Loads base materials and kit cells, with placement counts included in provenance.</summary>
    public static bool TryLoadKit(string directory, GeneratedBuildingKitPlacementSummary placement, [NotNullWhen(true)] out BuildingTextureSet? textures, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return TryLoadCore(directory, placement, out textures, out error);
    }

    private static bool TryLoadCore(string directory, GeneratedBuildingKitPlacementSummary? placement, [NotNullWhen(true)] out BuildingTextureSet? textures, [NotNullWhen(false)] out string? error)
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
        var kitLicenseText = string.Empty;
        if (placement is not null)
        {
            if (catalog.Kit?.Files is null || catalog.Kit.CellsPx is null
                || !catalog.Kit.Files.ContainsKey("door") || !catalog.Kit.Files.ContainsKey("window") || !catalog.Kit.Files.ContainsKey("chimney")
                || !catalog.Kit.CellsPx.ContainsKey("door") || !catalog.Kit.CellsPx.ContainsKey("window") || !catalog.Kit.CellsPx.ContainsKey("chimney"))
            {
                return Fail("materials.json has no kit section with files and cells_px for door, window and chimney, which the building kit needs.", out error);
            }

            var kitLicensePath = Path.Combine(directory, "KIT-LICENSE.md");
            if (!File.Exists(kitLicensePath))
            {
                return Fail("The material directory is missing KIT-LICENSE.md, which the building kit needs.", out error);
            }

            kitLicenseText = File.ReadAllText(kitLicensePath);
        }

        var files = new List<BuildingTextureFile>(placement is null ? 5 : 8);
        var textureRecords = new List<GeneratedBuildingTextureProvenanceTexture>(4);
        var kitTextureRecords = new List<GeneratedBuildingTextureProvenanceKitTexture>(3);

        foreach (var role in Roles)
        {
            var matches = catalog.Materials.Where(material => material.Role == role).ToArray();

            if (matches.Length != 1)
            {
                return Fail($"materials.json must contain exactly one material for role '{role}'.", out error);
            }

            var material = matches[0];

            if (!HasMatchingMeshTileSize(role, material.TileSizeMeters, out var meshTileMeters))
            {
                return Fail(string.Create(
                    CultureInfo.InvariantCulture,
                    $"materials.json tile_size_meters {material.TileSizeMeters:R} for role '{role}' differs from the mesh texture tile {meshTileMeters:R} m that the building texture coordinates are generated with."), out error);
            }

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
                    Mode = ResizeMode.Stretch,
                    Size = new Size(TextureSize, TextureSize),
                    Sampler = KnownResamplers.Lanczos3,
                }));
                var rgba = new byte[TextureSize * TextureSize * 4];
                image.CopyPixelDataTo(rgba);
                var name = role + ".rgba8";
                files.Add(new BuildingTextureFile(
                    name,
                    MapPackageFormat.BuildingTexturePath(name),
                    MapPackageFormat.EncodingRgba8,
                    TextureSize,
                    TextureSize,
                    rgba));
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
                    Convert.ToHexString(SHA256.HashData(rgba)).ToLowerInvariant()));
            }
        }

        if (placement is not null)
        {
            foreach (var role in new[] { "door", "window", "chimney" })
            {
                var sourceFile = catalog!.Kit!.Files[role];
                var cell = catalog.Kit.CellsPx[role];
                if (Path.GetFileName(sourceFile) != sourceFile)
                {
                    return Fail($"Kit image for role '{role}' must be a bare file name.", out error);
                }

                var sourcePath = Path.Combine(directory, sourceFile);
                if (!File.Exists(sourcePath))
                {
                    return Fail($"Kit image '{sourceFile}' for role '{role}' does not exist.", out error);
                }

                var source = File.ReadAllBytes(sourcePath);
                Image<Rgba32> image;
                try
                {
                    image = Image.Load<Rgba32>(new DecoderOptions { SkipMetadata = true }, source);
                }
                catch (Exception ex) when (ex is ImageFormatException or InvalidImageContentException or InvalidDataException)
                {
                    return Fail($"Kit image '{sourceFile}' for role '{role}' could not be decoded: {ex.Message}", out error);
                }

                using (image)
                {
                    if (cell.Count != 4 || cell[0] < 0 || cell[1] < 0 || cell[0] >= cell[2] || cell[1] >= cell[3] || cell[2] > image.Width || cell[3] > image.Height)
                    {
                        return Fail($"Kit cell for role '{role}' ({string.Join(", ", cell)}) is outside image size {image.Width}x{image.Height}.", out error);
                    }

                    var width = cell[2] - cell[0];
                    var height = cell[3] - cell[1];
                    using var cropped = image.Clone(context => context.Crop(new Rectangle(cell[0], cell[1], width, height)));
                    var rgba = new byte[width * height * 4];
                    cropped.CopyPixelDataTo(rgba);
                    var name = "kit_" + role + ".rgba8";
                    files.Add(new BuildingTextureFile(name, MapPackageFormat.BuildingTexturePath(name), MapPackageFormat.EncodingRgba8, width, height, rgba));
                    kitTextureRecords.Add(new GeneratedBuildingTextureProvenanceKitTexture(name, "kit_" + role, sourceFile,
                        Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant(), cell, width, height,
                        Convert.ToHexString(SHA256.HashData(rgba)).ToLowerInvariant()));
                }
            }
        }

        var bindings = new List<BuildingTextureBinding>(placement is null ? 8 : 11);
        var provenanceBindings = new List<GeneratedBuildingTextureProvenanceBinding>(placement is null ? 8 : 11);
        for (var variant = 0; variant < GeneratedBuildingMaterialVariants.SurfaceVariantCount; variant++)
        {
            var textureName = GeneratedBuildingMaterialVariants.RoleOf(variant) + ".rgba8";
            var tileSizeMeters = GeneratedBuildingMaterialVariants.TextureTileMeters(variant);
            bindings.Add(new BuildingTextureBinding(variant, textureName, tileSizeMeters));
            provenanceBindings.Add(new GeneratedBuildingTextureProvenanceBinding(
                variant,
                textureName,
                tileSizeMeters));
        }

        if (placement is not null)
        {
            foreach (var variant in new[] { GeneratedBuildingMaterialVariants.KitDoorVariant, GeneratedBuildingMaterialVariants.KitWindowVariant, GeneratedBuildingMaterialVariants.KitChimneyVariant })
            {
                var textureName = GeneratedBuildingMaterialVariants.RoleOf(variant) + ".rgba8";
                var tileSizeMeters = GeneratedBuildingMaterialVariants.TextureTileMeters(variant);
                bindings.Add(new BuildingTextureBinding(variant, textureName, tileSizeMeters));
                provenanceBindings.Add(new GeneratedBuildingTextureProvenanceBinding(variant, textureName, tileSizeMeters));
            }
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
                "whole image resampled to a square tile, Lanczos3",
                "rgba8, row-major, top row first, opaque alpha",
                TextureSize),
            textureRecords,
            provenanceBindings,
            placement is null ? null : new GeneratedBuildingTextureProvenanceKit(catalog!.Kit!.Name, catalog.Kit.Slug, catalog.Kit.PageUrl,
                catalog.Kit.License, catalog.Kit.ZipSha256, kitLicenseText, catalog.Kit.SheetSizePx,
                "kit sheet cell cropped at native resolution", kitTextureRecords, placement));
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

    private static bool HasMatchingMeshTileSize(string role, double materialTileMeters, out double meshTileMeters)
    {
        var variant = Enumerable.Range(0, GeneratedBuildingMaterialVariants.SurfaceVariantCount)
            .First(candidate => GeneratedBuildingMaterialVariants.RoleOf(candidate) == role);
        meshTileMeters = GeneratedBuildingMaterialVariants.TextureTileMeters(variant);
        return double.IsFinite(materialTileMeters) && Math.Abs(materialTileMeters - meshTileMeters) <= 1e-9;
    }
}
