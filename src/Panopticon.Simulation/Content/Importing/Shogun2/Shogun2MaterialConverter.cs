#nullable enable

using System;
using System.Collections.Generic;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Builds the metallic-roughness material for a SHOGUN 2 mesh from its texture set. Complete Edition
/// sets are <c>&lt;stem&gt;_basecolor.dds</c>, <c>_mra.dds</c>, and <c>_normal.dds</c>; the legacy set is
/// <c>_diffuse.dds</c> only. Channel roles and remaps: deep dive section 4, "Channel findings" and
/// "Texture sets". Colour space is decided by the texture role at materialization, never by the DDS flag.
/// </summary>
internal static class Shogun2MaterialConverter
{
    public const string TextureStemPropertyName = "Shogun2TextureStem";

    private const string BaseColorSuffix = "_basecolor.dds";
    private const string MetallicRoughnessSuffix = "_mra.dds";
    private const string NormalSuffix = "_normal.dds";
    private const string LegacyDiffuseSuffix = "_diffuse.dds";
    private const string ColourMaskSuffix = "_colour_mask.dds";

    /// <summary>
    /// Alpha cutoff for VMPF variant parts, <c>variantmesh_alpha_ref = 128/255</c> (<c>fx\variantcommon.hlsl:26</c>).
    /// Likely the game's clip, not confirmed: the shadow and depth passes clip unconditionally
    /// (<c>variantweighted.hlsl:425</c>, <c>variantweightedvtf.hlsl:510</c>), and the main pass clips when
    /// <c>allow_clip</c> is set (<c>variantstandardfragments.hlsl:80-85</c>). Which technique sets
    /// <c>allow_clip</c> is not confirmed.
    /// </summary>
    public const float VariantAlphaCutoff = 128.0f / 255.0f;

    /// <summary>
    /// Stem for an RMV2 slot 0 path. The folder form <c>P/&lt;basename&gt;</c> is tried first, then the plain
    /// form <c>P</c>. Returns the plain form when neither has a texture file, so the caller warns once.
    /// </summary>
    public static string ResolveSlotStem(string slotPath, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(slotPath);
        ArgumentNullException.ThrowIfNull(context);

        var plain = slotPath.Replace('\\', '/').TrimEnd('/');
        if (plain.Length == 0)
        {
            return plain;
        }

        var basename = plain.Substring(plain.LastIndexOf('/') + 1);
        var folderForm = plain + "/" + basename;
        return HasAnyTexture(folderForm, context) ? folderForm : plain;
    }

    public static ImportedMaterial Convert(
        string textureStem,
        string meshName,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics,
        IReadOnlyList<ImportedMaterialProperty>? extraProperties = null,
        bool alphaClip = false)
    {
        ArgumentNullException.ThrowIfNull(textureStem);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var properties = new List<ImportedMaterialProperty>();
        if (textureStem.Length > 0)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(TextureStemPropertyName, textureStem));
        }

        if (extraProperties is not null)
        {
            properties.AddRange(extraProperties);
        }

        var baseColorPath = Probe(context, textureStem, BaseColorSuffix);
        var metallicRoughnessPath = Probe(context, textureStem, MetallicRoughnessSuffix);
        var normalPath = Probe(context, textureStem, NormalSuffix);
        var diffusePath = Probe(context, textureStem, LegacyDiffuseSuffix);

        if (Probe(context, textureStem, ColourMaskSuffix) is not null)
        {
            diagnostics.Info($"mesh '{meshName}': colour mask recorded, not applied.");
        }

        if (baseColorPath is null && metallicRoughnessPath is null && normalPath is null && diffusePath is null)
        {
            if (textureStem.Length > 0)
            {
                diagnostics.Warn($"mesh '{meshName}': no texture set at '{textureStem}'; default material used.");
            }

            return ImportedMaterial.CreatePbrMetallicRoughness(new ImportedPbrMetallicRoughness(), properties);
        }

        var sampler = new ImportedSampler();
        var payload = new ImportedPbrMetallicRoughness(
            baseColorTexture: Binding(baseColorPath ?? diffusePath, sampler, ImportedTextureRole.BaseColor, ImportedChannelRemap.None),
            metallicRoughnessTexture: Binding(metallicRoughnessPath, sampler, ImportedTextureRole.MetallicRoughness, ImportedChannelRemap.None),
            normalTexture: Binding(normalPath, sampler, ImportedTextureRole.Normal, ImportedChannelRemap.NormalXInAlphaYInGreen),
            occlusionTexture: Binding(metallicRoughnessPath, sampler, ImportedTextureRole.Occlusion, ImportedChannelRemap.OcclusionFromAlpha),
            alphaMode: alphaClip ? ImportedAlphaMode.Mask : ImportedAlphaMode.Opaque,
            alphaCutoff: alphaClip ? VariantAlphaCutoff : 0.5f);

        return ImportedMaterial.CreatePbrMetallicRoughness(payload, properties);
    }

    private static ImportedTextureBinding? Binding(
        string? virtualPath,
        ImportedSampler sampler,
        ImportedTextureRole role,
        ImportedChannelRemap remap)
    {
        if (virtualPath is null)
        {
            return null;
        }

        return new ImportedTextureBinding(
            ImportedImageSource.CreateVirtualPath(virtualPath),
            uvSet: 0,
            sampler,
            role,
            remap);
    }

    private static string? Probe(AssetImportContext context, string stem, string suffix)
    {
        if (stem.Length == 0)
        {
            return null;
        }

        var virtualPath = stem + suffix;
        return context.FileSystem.GetFile(virtualPath) is null ? null : virtualPath;
    }

    private static bool HasAnyTexture(string stem, AssetImportContext context)
    {
        return Probe(context, stem, BaseColorSuffix) is not null
            || Probe(context, stem, MetallicRoughnessSuffix) is not null
            || Probe(context, stem, NormalSuffix) is not null
            || Probe(context, stem, LegacyDiffuseSuffix) is not null;
    }
}
