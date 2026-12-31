#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Applies the EMPIRE faction tint to the soldier parts of one composed model. Owns the decisions (which diagnostic,
/// whether a part is tinted) and the per-composer caches (faction colours, gloss masks, baked textures). The bake itself
/// is <see cref="WarscapeFactionTintBaker"/>. One instance per composer.
/// </summary>
internal sealed class WarscapeFactionTint
{
    private readonly FileSystem _fileSystem;
    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly WarscapeFactionTintBaker _baker;
    private readonly Dictionary<string, EmpireFactionColour?> _factionColours = new(StringComparer.OrdinalIgnoreCase);

    public WarscapeFactionTint(FileSystem fileSystem, ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        _diagnostics = diagnostics;
        _baker = new WarscapeFactionTintBaker(fileSystem);
    }

    /// <summary>Bakes performed by this instance: one per distinct (diffuse, gloss, faction).</summary>
    internal int Bakes => _baker.Bakes;

    /// <summary>
    /// Rebinds the base colour of each soldier part in <paramref name="subObjects"/> (in place) to its faction-tinted TGA
    /// when <paramref name="faction"/> is set and the gloss map reads with weight. With no faction, records
    /// <c>faction_colour_unbound</c> once when the gloss map has weight and a part has a base colour. With a faction, an
    /// unknown faction or missing table records <c>faction_colours_missing</c>, and a gloss map that does not read records
    /// <c>faction_colour_mask_missing</c>; each leaves the model untinted. A gloss map with no weight leaves it untinted
    /// without a diagnostic. Parts with no file-path base colour are never changed.
    /// </summary>
    public void Apply(List<ImportedSubObject> subObjects, string modelName, string glossPath, string? faction)
    {
        ArgumentNullException.ThrowIfNull(subObjects);
        ArgumentNullException.ThrowIfNull(modelName);
        ArgumentNullException.ThrowIfNull(glossPath);

        if (faction is null)
        {
            var noFactionMask = _baker.Mask(glossPath);
            if (noFactionMask.HasWeight && subObjects.Any(sub => DiffuseOf(sub) is not null))
            {
                _diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, "faction_colour_unbound", modelName, slot: $"gloss '{glossPath}'");
            }

            return;
        }

        var colour = FactionColour(faction);
        if (colour is null)
        {
            _diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, "faction_colours_missing", modelName, slot: faction);
            return;
        }

        var mask = _baker.Mask(glossPath);
        if (mask.Reason is not null)
        {
            _diagnostics?.Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                "faction_colour_mask_missing",
                modelName,
                slot: $"gloss '{glossPath}' ({mask.Reason})");
            return;
        }

        if (!mask.HasWeight)
        {
            return;
        }

        for (var index = 0; index < subObjects.Count; index++)
        {
            var sub = subObjects[index];
            var diffuse = DiffuseOf(sub);
            if (diffuse is null)
            {
                continue;
            }

            var mesh = (ImportedMesh)sub.RenderObject;
            subObjects[index] = new ImportedSubObject(sub.FullName, sub.DisplayName, sub.ParentBoneIndex, TintedMesh(mesh, diffuse, mask, colour));
        }
    }

    /// <summary>The base colour binding of a single-material part, when it is a file path; otherwise null.</summary>
    internal static ImportedTextureBinding? DiffuseOf(ImportedSubObject sub)
    {
        if (sub.RenderObject is not ImportedMesh mesh || mesh.Materials.Count != 1)
        {
            return null;
        }

        var diffuse = mesh.Materials[0].PbrMetallicRoughness?.BaseColorTexture;
        return diffuse is not null && diffuse.ImageSource.Kind == ImportedImageSourceKind.VirtualPath ? diffuse : null;
    }

    /// <summary>The mesh with its single material's base colour replaced by the tinted TGA. Every other field is kept.</summary>
    private ImportedMesh TintedMesh(ImportedMesh mesh, ImportedTextureBinding diffuse, WarscapeFactionMask mask, EmpireFactionColour colour)
    {
        var diffusePath = diffuse.ImageSource.VirtualPath;
        var tga = _baker.Tga(diffusePath, mask, colour);
        var source = ImportedImageSource.CreateEmbeddedBytes(
            tga, WarscapeFactionTintBaker.TgaMime, $"{diffusePath} tinted {colour.Faction}");
        var tinted = new ImportedTextureBinding(source, diffuse.UvSet, diffuse.Sampler, diffuse.Role, diffuse.ChannelRemap);

        var old = mesh.Materials[0];
        var pbr = old.PbrMetallicRoughness!;
        var replaced = new ImportedPbrMetallicRoughness(
            baseColorFactor: pbr.BaseColorFactor,
            baseColorTexture: tinted,
            metallicFactor: pbr.MetallicFactor,
            roughnessFactor: pbr.RoughnessFactor,
            metallicRoughnessTexture: pbr.MetallicRoughnessTexture,
            normalTexture: pbr.NormalTexture,
            normalScale: pbr.NormalScale,
            occlusionTexture: pbr.OcclusionTexture,
            occlusionStrength: pbr.OcclusionStrength,
            emissiveFactor: pbr.EmissiveFactor,
            emissiveTexture: pbr.EmissiveTexture,
            alphaMode: pbr.AlphaMode,
            alphaCutoff: pbr.AlphaCutoff,
            doubleSided: pbr.DoubleSided);
        var material = ImportedMaterial.CreatePbrMetallicRoughness(replaced, old.Properties);

        return new ImportedMesh(
            mesh.Vertices,
            mesh.Indices,
            mesh.BoundingBox,
            mesh.BoundingSphere,
            mesh.Hidden,
            mesh.CameraOriented,
            mesh.HasHouseColor,
            mesh.IsSkinned,
            [material],
            mesh.MeshParts,
            mesh.PrimitiveId,
            mesh.MorphTargetSets);
    }

    private EmpireFactionColour? FactionColour(string faction)
    {
        if (!_factionColours.TryGetValue(faction, out var colour))
        {
            colour = EmpireFactionColours.Find(_fileSystem, faction);
            _factionColours[faction] = colour;
        }

        return colour;
    }
}
