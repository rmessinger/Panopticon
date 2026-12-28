#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Builds the PBR material of one legacy rigid mesh. Only the diffuse slot is bound: base colour, metallic 0, roughness 1.
/// The normal and gloss slots are kept as named properties and reported, not bound, because their stored layout has no
/// existing channel remap.
/// </summary>
internal static class WarscapeMaterialConverter
{
    internal const string DiffusePropertyName = "WarscapeDiffuse";
    internal const string NormalPropertyName = "WarscapeNormal";
    internal const string GlossPropertyName = "WarscapeGloss";

    private const string AlphaToken = "alpha";
    private const float AlphaCutoff = 0.5f;

    public static ImportedMaterial Convert(
        WarscapeRigidMesh mesh,
        string modelPath,
        int meshIndex,
        AssetImportContext context,
        WarscapeTextureResolver resolver,
        ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(modelPath);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resolver);

        var properties = new List<ImportedMaterialProperty>();
        string diffuseName = Normalize(mesh.Diffuse.Name);
        ImportedTextureBinding? baseColour = ResolveDiffuse(
            diffuseName, modelPath, meshIndex, context, resolver, diagnostics);
        if (diffuseName.Length > 0)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(DiffusePropertyName, diffuseName));
        }

        string normalName = Normalize(mesh.Normal.Name);
        if (normalName.Length > 0)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(NormalPropertyName, normalName));
            Warn(diagnostics, "normal_map_layout_unmapped", modelPath, $"mesh {meshIndex} normal '{normalName}'");
        }

        string glossName = Normalize(mesh.Gloss.Name);
        if (glossName.Length > 0)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(GlossPropertyName, glossName));
            Warn(diagnostics, "gloss_map_unmapped", modelPath, $"mesh {meshIndex} gloss '{glossName}'");
        }

        bool alphaMasked = ContainsAlpha(Path.GetFileName(Normalize(modelPath)))
            || ContainsAlpha(Path.GetFileName(diffuseName));
        var pbr = new ImportedPbrMetallicRoughness(
            baseColorTexture: baseColour,
            metallicFactor: 0.0f,
            roughnessFactor: 1.0f,
            alphaMode: alphaMasked ? ImportedAlphaMode.Mask : ImportedAlphaMode.Opaque,
            alphaCutoff: AlphaCutoff);
        return ImportedMaterial.CreatePbrMetallicRoughness(pbr, properties);
    }

    private static ImportedTextureBinding? ResolveDiffuse(
        string diffuseName,
        string modelPath,
        int meshIndex,
        AssetImportContext context,
        WarscapeTextureResolver resolver,
        ExternalImportDiagnostics? diagnostics)
    {
        string slot = $"mesh {meshIndex} diffuse '{diffuseName}'";
        string? path = diffuseName.Length == 0 ? null : resolver.Find(diffuseName, modelPath, context.FileSystem);
        if (path is null)
        {
            Warn(diagnostics, "missing_texture", modelPath, slot);
            return null;
        }

        switch (resolver.Probe(path, context.FileSystem))
        {
            case WarscapeDdsStatus.Supported:
                return new ImportedTextureBinding(
                    ImportedImageSource.CreateVirtualPath(path),
                    uvSet: 0,
                    new ImportedSampler(),
                    ImportedTextureRole.BaseColor,
                    ImportedChannelRemap.None);

            case WarscapeDdsStatus.UnsupportedBgra:
                Warn(diagnostics, "unsupported_dds_bgra", modelPath, $"{slot} resolved to '{path}'");
                return null;

            default:
                Warn(diagnostics, "unsupported_dds", modelPath, $"{slot} resolved to '{path}'");
                return null;
        }
    }

    private static bool ContainsAlpha(string fileName)
    {
        return fileName.Contains(AlphaToken, StringComparison.OrdinalIgnoreCase);
    }

    private static void Warn(ExternalImportDiagnostics? diagnostics, string reason, string modelPath, string slot)
    {
        diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, reason, modelPath, slot: slot);
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/').Trim();
    }
}
