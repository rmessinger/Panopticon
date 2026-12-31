#nullable enable

using System;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Textures of one weighted LOD file. <see cref="Diffuse"/> is null when the diffuse file is absent or not decodable;
/// the part then imports untextured. <see cref="Normal"/> is bound only under the rigid normal-map rule and is null
/// otherwise. The gloss map is named, not bound.
/// </summary>
internal sealed record WarscapeWeightedTextureBinding(
    string BaseName,
    ImportedTextureBinding? Diffuse,
    string? DiffusePath,
    ImportedTextureBinding? Normal,
    string? NormalPath,
    string? GlossPath);

internal static class WarscapeWeightedTextures
{
    private const string DiffuseSuffix = "_diffuse.dds";
    private const string NormalSuffix = "_normal.dds";
    private const string GlossSuffix = "_gloss_map.dds";

    /// <summary>Binds the textures of <paramref name="lodPath"/>. Each problem records one diagnostic and never throws.</summary>
    public static WarscapeWeightedTextureBinding Bind(
        FileSystem fileSystem,
        WarscapeTextureResolver resolver,
        string lodPath,
        ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(lodPath);

        string baseName = WarscapeWeightedTextureIndex.For(fileSystem).BaseFor(lodPath);
        string diffusePath = baseName + DiffuseSuffix;
        ImportedTextureBinding? diffuse = null;
        string? diffuseResolved = null;
        if (fileSystem.GetFile(diffusePath) is null)
        {
            Warn(diagnostics, "missing_texture", lodPath, $"diffuse '{diffusePath}'");
        }
        else
        {
            switch (resolver.Probe(diffusePath, fileSystem))
            {
                case WarscapeDdsStatus.Supported:
                    diffuseResolved = diffusePath;
                    diffuse = new ImportedTextureBinding(
                        ImportedImageSource.CreateVirtualPath(diffusePath),
                        uvSet: 0,
                        new ImportedSampler(),
                        ImportedTextureRole.BaseColor,
                        ImportedChannelRemap.None);
                    break;

                default:
                    Warn(diagnostics, "unsupported_dds", lodPath, $"diffuse '{diffusePath}'");
                    break;
            }
        }

        string normalPath = baseName + NormalSuffix;
        string? normal = null;
        ImportedTextureBinding? normalBinding = null;
        if (fileSystem.GetFile(normalPath) is null)
        {
            Warn(diagnostics, "missing_normal_map", lodPath, $"normal '{normalPath}'");
        }
        else
        {
            normal = normalPath;
            normalBinding = WarscapeMaterialConverter.BindNormalFile(
                normalPath, lodPath, $"normal '{normalPath}'", resolver, fileSystem, diagnostics);
        }

        string glossPath = baseName + GlossSuffix;
        string? gloss = fileSystem.GetFile(glossPath) is null ? null : glossPath;
        if (gloss is null)
        {
            Warn(diagnostics, "missing_gloss_map", lodPath, $"gloss '{glossPath}'");
        }
        else
        {
            Warn(diagnostics, "gloss_map_unmapped", lodPath, $"gloss '{glossPath}'");
        }

        return new WarscapeWeightedTextureBinding(baseName, diffuse, diffuseResolved, normalBinding, normal, gloss);
    }

    private static void Warn(ExternalImportDiagnostics? diagnostics, string reason, string modelPath, string slot)
    {
        diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, reason, modelPath, slot: slot);
    }
}
