#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Builds the PBR material of one legacy rigid mesh. The diffuse slot is bound as base colour, and the normal slot as a
/// tangent-space normal map when its DDS is a DXT5 layout with a real alpha channel (see
/// <see cref="BindNormalFile"/>). Metallic 0, roughness 1. The gloss slot is kept as a named property and reported, not
/// bound, because its stored layout has no existing channel remap.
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
        ExternalImportDiagnostics? diagnostics,
        string? textureDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(modelPath);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resolver);

        // Textures resolve from the directory when given (one model file can serve several texture sets); the
        // model path still names the file in diagnostics and decides alpha.
        string resolveFrom = textureDirectory is null
            ? modelPath
            : WarscapePaths.Combine(Normalize(textureDirectory).TrimEnd('/'), Path.GetFileName(Normalize(modelPath)));

        var properties = new List<ImportedMaterialProperty>();
        string diffuseName = Normalize(mesh.Diffuse.Name);
        ImportedTextureBinding? baseColour = ResolveDiffuse(
            diffuseName, resolveFrom, modelPath, meshIndex, context, resolver, diagnostics);
        if (diffuseName.Length > 0)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(DiffusePropertyName, diffuseName));
        }

        string normalName = Normalize(mesh.Normal.Name);
        ImportedTextureBinding? normal = null;
        if (normalName.Length > 0)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(NormalPropertyName, normalName));
            normal = ResolveNormal(normalName, resolveFrom, modelPath, meshIndex, context, resolver, diagnostics);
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
            normalTexture: normal,
            metallicFactor: 0.0f,
            roughnessFactor: 1.0f,
            alphaMode: alphaMasked ? ImportedAlphaMode.Mask : ImportedAlphaMode.Opaque,
            alphaCutoff: AlphaCutoff);
        return ImportedMaterial.CreatePbrMetallicRoughness(pbr, properties);
    }

    private static ImportedTextureBinding? ResolveDiffuse(
        string diffuseName,
        string resolveFrom,
        string modelPath,
        int meshIndex,
        AssetImportContext context,
        WarscapeTextureResolver resolver,
        ExternalImportDiagnostics? diagnostics)
    {
        string slot = $"mesh {meshIndex} diffuse '{diffuseName}'";
        string? path = diffuseName.Length == 0 ? null : resolver.Find(diffuseName, resolveFrom, context.FileSystem);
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

            default:
                Warn(diagnostics, "unsupported_dds", modelPath, $"{slot} resolved to '{path}'");
                return null;
        }
    }

    private static ImportedTextureBinding? ResolveNormal(
        string normalName,
        string resolveFrom,
        string modelPath,
        int meshIndex,
        AssetImportContext context,
        WarscapeTextureResolver resolver,
        ExternalImportDiagnostics? diagnostics)
    {
        string slot = $"mesh {meshIndex} normal '{normalName}'";
        string? path = resolver.Find(normalName, resolveFrom, context.FileSystem);
        if (path is null)
        {
            Warn(diagnostics, "missing_normal_map", modelPath, slot);
            return null;
        }

        return BindNormalFile(path, modelPath, $"{slot} resolved to '{path}'", resolver, context.FileSystem, diagnostics);
    }

    /// <summary>
    /// Binds the normal map at <paramref name="path"/> when its layout is X red, Y alpha, Z blue (DXT5 with non-constant
    /// alpha). Otherwise records one diagnostic (<c>normal_map_layout_unmapped</c>, or <c>unsupported_dds</c> when the file
    /// does not decode) and returns null. Shared by every importer that binds a normal map.
    /// </summary>
    internal static ImportedTextureBinding? BindNormalFile(
        string path,
        string modelPath,
        string slot,
        WarscapeTextureResolver resolver,
        FileSystem fileSystem,
        ExternalImportDiagnostics? diagnostics)
    {
        WarscapeNormalBinding result = resolver.BindNormal(path, fileSystem);
        if (result.Reason is not null)
        {
            Warn(diagnostics, result.Reason, modelPath, slot);
        }

        return result.Binding;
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
