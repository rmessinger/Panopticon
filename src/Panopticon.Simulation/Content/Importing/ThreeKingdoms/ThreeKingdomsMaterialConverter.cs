#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.ThreeKingdoms;

/// <summary>Maps THREE KINGDOMS material slots to imported PBR texture roles.</summary>
internal static class ThreeKingdomsMaterialConverter
{
    private const string BaseColourSlot = "s_xml_base_colour";
    private const string NormalSlot = "s_xml_normal";
    private const string SurfaceMapSlot = "s_xml_surface_map";
    private const string MaskSlot = "s_xml_mask";

    public static ImportedMaterial Convert(
        string materialName,
        string shaderName,
        IReadOnlyDictionary<string, string> texturePaths,
        FileSystem fileSystem,
        ExternalImportDiagnostics? diagnostics,
        string diagnosticPath)
    {
        ArgumentNullException.ThrowIfNull(materialName);
        ArgumentNullException.ThrowIfNull(shaderName);
        ArgumentNullException.ThrowIfNull(texturePaths);
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(diagnosticPath);

        var properties = new List<ImportedMaterialProperty>
        {
            ImportedMaterialProperty.FromTextureName("ThreeKingdomsShader", shaderName)
        };
        if (texturePaths.TryGetValue(MaskSlot, out string? maskPath) && !string.IsNullOrWhiteSpace(maskPath))
        {
            properties.Add(ImportedMaterialProperty.FromTextureName("ThreeKingdomsMask", Normalize(maskPath)));
        }

        var sampler = new ImportedSampler();
        var resolvedTextures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string slot, string path) in texturePaths)
        {
            if (slot is not (BaseColourSlot or NormalSlot or SurfaceMapSlot or MaskSlot))
            {
                continue;
            }

            string normalizedPath = Normalize(path);
            if (normalizedPath.Length == 0)
            {
                continue;
            }

            if (fileSystem.GetFile(normalizedPath) is null)
            {
                Warn(diagnostics, "missing_texture", normalizedPath, slot);
                continue;
            }

            resolvedTextures[slot] = normalizedPath;
        }

        ImportedTextureBinding? baseColour = Binding(
            resolvedTextures, BaseColourSlot, ImportedTextureRole.BaseColor, ImportedChannelRemap.None, sampler);
        ImportedTextureBinding? normal = Binding(
            resolvedTextures, NormalSlot, ImportedTextureRole.Normal, ImportedChannelRemap.NormalXInAlphaYInGreen, sampler);
        ImportedTextureBinding? surfaceMap = Binding(
            resolvedTextures, SurfaceMapSlot, ImportedTextureRole.MetallicRoughness, ImportedChannelRemap.MetallicFromRed, sampler);

        if (resolvedTextures.Count == 0)
        {
            Warn(diagnostics, "no_material_textures", diagnosticPath, null);
        }

        string shaderFileName = Path.GetFileName(Normalize(shaderName));
        bool alphaMasked = shaderFileName.Contains("_alpha", StringComparison.OrdinalIgnoreCase);
        var pbr = new ImportedPbrMetallicRoughness(
            baseColorTexture: baseColour,
            metallicFactor: surfaceMap is null ? 0.0f : 1.0f,
            metallicRoughnessTexture: surfaceMap,
            normalTexture: normal,
            alphaMode: alphaMasked ? ImportedAlphaMode.Mask : ImportedAlphaMode.Opaque,
            alphaCutoff: 0.5f);
        return ImportedMaterial.CreatePbrMetallicRoughness(pbr, properties);
    }

    public static Dictionary<string, string> EmbeddedTextures(ThreeKingdomsRmv2Mesh mesh)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((uint type, string texturePath) in mesh.Textures)
        {
            string? slot = type switch
            {
                27 => BaseColourSlot,
                1 => NormalSlot,
                29 => SurfaceMapSlot,
                3 => MaskSlot,
                _ => null
            };
            if (slot is null)
            {
                continue;
            }

            string normalizedPath = Normalize(texturePath);
            if (normalizedPath.Length == 0)
            {
                continue;
            }

            if (!normalizedPath.Contains('/')
                && mesh.TextureDirectory.Length > 0)
            {
                normalizedPath = Normalize(mesh.TextureDirectory).TrimEnd('/') + "/" + normalizedPath;
            }

            paths.TryAdd(slot, normalizedPath);
        }

        return paths;
    }

    private static ImportedTextureBinding? Binding(
        IReadOnlyDictionary<string, string> paths,
        string slot,
        ImportedTextureRole role,
        ImportedChannelRemap remap,
        ImportedSampler sampler)
    {
        if (!paths.TryGetValue(slot, out string? path))
        {
            return null;
        }

        return new ImportedTextureBinding(
            ImportedImageSource.CreateVirtualPath(path),
            uvSet: 0,
            sampler,
            role,
            remap);
    }

    private static void Warn(ExternalImportDiagnostics? diagnostics, string reason, string path, string? slot)
    {
        diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, reason, path, slot: slot);
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/').Trim();
    }
}
