#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Builds the metallic-roughness material for a SHOGUN 2 mesh from its texture set. Complete Edition
/// sets are <c>&lt;stem&gt;_basecolor.dds</c>, <c>_mra.dds</c>, and <c>_normal.dds</c>; the legacy set is
/// <c>_diffuse.dds</c> only. Channel roles and remaps: deep dive section 4, "Channel findings" and
/// "Texture sets". Colour space is decided by the texture role at materialization, never by the DDS flag.
/// </summary>
/// <remarks>
/// With faction colours, a stem that has both a base colour and a <c>_colour_mask.dds</c> and a non-zero blend
/// bakes the tint into the base colour (<see cref="Shogun2TintBaker"/>); the baked image is an embedded uncompressed TGA.
/// Without faction colours the mask is recorded only. The tint properties are added only on the faction path.
/// </remarks>
internal static class Shogun2MaterialConverter
{
    public const string TextureStemPropertyName = "Shogun2TextureStem";
    public const string TintFactionPropertyName = "Shogun2TintFaction";
    public const string ColourMaskPropertyName = "Shogun2ColourMask";
    public const string TintBlendPropertyName = "Shogun2TintBlend";
    public const string TintAppliedPropertyName = "Shogun2TintApplied";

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

    /// <param name="factionColours">Null for no tint (the existing behaviour).</param>
    /// <param name="blend">Per-slot tint weights. Ignored when <paramref name="factionColours"/> is null.</param>
    /// <param name="bakeCache">Shared bake cache; a new cache is used when null.</param>
    public static ImportedMaterial Convert(
        string textureStem,
        string meshName,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics,
        IReadOnlyList<ImportedMaterialProperty>? extraProperties = null,
        bool alphaClip = false,
        Shogun2FactionColours? factionColours = null,
        Vector3 blend = default,
        Shogun2TintBakeCache? bakeCache = null)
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
        var maskPath = Probe(context, textureStem, ColourMaskSuffix);

        ImportedImageSource? tintedBaseColor = null;
        if (factionColours is null)
        {
            if (maskPath is not null)
            {
                diagnostics.Info($"mesh '{meshName}': colour mask recorded, not applied.");
            }
        }
        else
        {
            tintedBaseColor = BakeTint(
                textureStem, meshName, baseColorPath, maskPath, factionColours, blend, context, diagnostics, bakeCache, properties);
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
            baseColorTexture: tintedBaseColor is not null
                ? BindingOf(tintedBaseColor, sampler, ImportedTextureRole.BaseColor, ImportedChannelRemap.None)
                : Binding(baseColorPath ?? diffusePath, sampler, ImportedTextureRole.BaseColor, ImportedChannelRemap.None),
            metallicRoughnessTexture: Binding(metallicRoughnessPath, sampler, ImportedTextureRole.MetallicRoughness, ImportedChannelRemap.None),
            normalTexture: Binding(normalPath, sampler, ImportedTextureRole.Normal, ImportedChannelRemap.NormalXInAlphaYInGreen),
            occlusionTexture: Binding(metallicRoughnessPath, sampler, ImportedTextureRole.Occlusion, ImportedChannelRemap.OcclusionFromAlpha),
            alphaMode: alphaClip ? ImportedAlphaMode.Mask : ImportedAlphaMode.Opaque,
            alphaCutoff: alphaClip ? VariantAlphaCutoff : 0.5f);

        return ImportedMaterial.CreatePbrMetallicRoughness(payload, properties);
    }

    /// <summary>
    /// Bakes the base colour when the stem has a base colour, a mask, and a non-zero blend. Adds the tint properties
    /// to <paramref name="properties"/> and returns the baked image, or null when the tint is not applied.
    /// </summary>
    private static ImportedImageSource? BakeTint(
        string textureStem,
        string meshName,
        string? baseColorPath,
        string? maskPath,
        Shogun2FactionColours factionColours,
        Vector3 blend,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics,
        Shogun2TintBakeCache? bakeCache,
        List<ImportedMaterialProperty> properties)
    {
        properties.Add(ImportedMaterialProperty.FromTextureName(TintFactionPropertyName, factionColours.FactionKey));
        properties.Add(ImportedMaterialProperty.FromBool(ColourMaskPropertyName, maskPath is not null));
        properties.Add(ImportedMaterialProperty.FromVector3(TintBlendPropertyName, blend));

        string? skipReason = null;
        if (maskPath is null)
        {
            skipReason = "no colour mask";
        }
        else if (baseColorPath is null)
        {
            skipReason = "no base colour";
        }
        else if (blend == Vector3.Zero)
        {
            skipReason = "blend is zero";
        }

        if (skipReason is not null)
        {
            properties.Add(ImportedMaterialProperty.FromBool(TintAppliedPropertyName, false));
            diagnostics.Info($"mesh '{meshName}' stem '{textureStem}': tint not applied ({skipReason}).");
            return null;
        }

        var result = (bakeCache ?? new Shogun2TintBakeCache()).GetOrBake(
            baseColorPath!, maskPath!, factionColours, blend, context);
        properties.Add(ImportedMaterialProperty.FromBool(TintAppliedPropertyName, true));
        if (result.MaskResampled)
        {
            diagnostics.Info($"mesh '{meshName}' stem '{textureStem}': colour mask resampled to the base colour size.");
        }

        diagnostics.Info($"mesh '{meshName}' stem '{textureStem}': tint {factionColours.FactionKey} applied.");
        // Uncompressed TGA: the decoder reads it without a PNG encode at bake time.
        return ImportedImageSource.CreateEmbeddedBytes(
            result.ImageBytes,
            "image/x-tga",
            $"{baseColorPath} tinted {factionColours.FactionKey}");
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

        return BindingOf(ImportedImageSource.CreateVirtualPath(virtualPath), sampler, role, remap);
    }

    private static ImportedTextureBinding BindingOf(
        ImportedImageSource source,
        ImportedSampler sampler,
        ImportedTextureRole role,
        ImportedChannelRemap remap)
    {
        return new ImportedTextureBinding(source, uvSet: 0, sampler, role, remap);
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
