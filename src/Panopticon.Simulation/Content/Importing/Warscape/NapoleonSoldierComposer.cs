#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>One composed part: its slot, the index of the choice in the slot's full choice list, mesh path, diffuse path, and tint flag.</summary>
internal sealed record NapoleonPartPick(string Slot, int ChoiceIndex, string MeshPath, string DiffusePath, bool Tinted);

/// <summary>The equipment names of one slot. Names only: nothing is attached.</summary>
internal sealed record NapoleonEquipmentRecord(string Slot, IReadOnlyList<string> Names);

/// <summary>The attached primary weapon: the choice name picked, its library part name, and the bone the part names.</summary>
internal sealed record NapoleonWeaponPick(string Name, string PartName, uint Bone);

/// <summary>
/// A composed soldier: the model, its picks in slot order, zero-choice slot names, equipment names, the unit binding,
/// the attached primary weapon or null, and the equipment picks (empty unless equipment was attached).
/// </summary>
internal sealed record NapoleonComposedSoldier(
    ImportedModel Model,
    IReadOnlyList<NapoleonPartPick> Picks,
    IReadOnlyList<string> EmptySlots,
    IReadOnlyList<NapoleonEquipmentRecord> Equipment,
    WarscapeUnitBinding Binding,
    NapoleonWeaponPick? Weapon,
    IReadOnlyList<WarscapeEquipmentPick> EquipmentPicks);

/// <summary>
/// Builds one NAPOLEON soldier in bind pose from a unit variant (VRNT) and its part meshes (VMPF version 0). Each slot with
/// part choices contributes one part, picked by <see cref="WarscapeVariantSelection"/>. Skinned parts bind by joint index to
/// the human reference pose (<c>animations/reference/tpose.anim</c>); rigid parts (plumes) are placed through the matching
/// attachment of another picked part. Tint is baked per texture through <see cref="Shogun2TintBakeCache"/>.
/// </summary>
/// <remarks>
/// Diffuse textures are probed like <see cref="WarscapeMaterialConverter"/>. Normal maps bind under the same rule as the
/// rigid path, with the tangent frame the part stores. The gloss map is kept as a named property and reported once per
/// model with <c>gloss_map_unmapped</c>; it is not bound (OP #1323). The equipment library weapon stores no tangent, so
/// its normal is not bound and is reported as <c>normal_map_tangent_missing</c>.
/// </remarks>
internal sealed class NapoleonSoldierComposer
{
    private const string ReferenceFamily = "human";
    private const string DiffuseSuffix = "_diffuse.dds";
    private const string ColourMaskSuffix = "_colour_mask.dds";
    private const string NormalSuffix = "_normal.dds";
    private const string GlossSuffix = "_gloss_map.dds";
    private const string TgaMime = "image/x-tga";
    private const float AlphaCutoff = 0.5f;
    private const string MeshFolderMarker = "/mesh/";
    private const string EquipmentLibraryPath = "variantmodels/equipment/mesh.variant_part_mesh";
    private const string EquipmentDiffusePath = "variantmodels/equipment/texture_diffuse.dds";
    private const string EquipmentNormalPath = "variantmodels/equipment/texture_normal.dds";
    private const string EquipmentGlossPath = "variantmodels/equipment/texture_gloss_map.dds";
    private const string GlossUnmappedReason = "gloss_map_unmapped";
    private const string TangentMissingReason = "normal_map_tangent_missing";

    /// <summary>
    /// Whether the rigid plume parts' stored tangent frame is usable for their normal maps. Measured by
    /// <c>NapoleonNormalMapInstalledTests.PlumeTangentFrameAgreesWithTheUvGradient</c> (99.6% tangent, 100% binormal over 40
    /// plume units). False would leave plume normals unbound with <c>normal_map_tangent_missing</c>.
    /// </summary>
    private const bool PlumeTangentsFit = true;
    private const string PrimaryWeaponSlot = "equipment_primary_weapon";
    private const string WeaponPickKey = "equipment:primary_weapon";
    private const string WeaponPartSuffix = "_lod1";
    private const string WeaponModelSuffix = "#weapon";
    private const string EquipmentModelSuffix = "#equipment";

    private static readonly Regex BracketIndex = new(@"\[\d+\]$", RegexOptions.CultureInvariant);

    private readonly FileSystem _fileSystem;
    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly WarscapeUnitResolver _resolver;
    private readonly NapoleonVariantPartLoader _loader;
    private readonly WarscapeTextureResolver _textures = new();
    private readonly Shogun2TintBakeCache _bakes = new();
    private readonly AssetImportContext _context;
    private readonly Dictionary<string, ReferencePose> _references = new(StringComparer.OrdinalIgnoreCase);
    private WarscapeEquipmentLibraryFile? _library;
    private List<NapoleonLibraryPart>? _equipmentParts;

    public NapoleonSoldierComposer(FileSystem fileSystem, ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        _fileSystem = fileSystem;
        _diagnostics = diagnostics;
        _resolver = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Napoleon);
        _loader = new NapoleonVariantPartLoader(fileSystem);
        _context = new AssetImportContext(fileSystem, language: null);
    }

    /// <summary>
    /// Composes one soldier. Throws <see cref="InvalidDataException"/> when the unit does not bind, has no man reference
    /// pose, or a part fails to load; the message names the unit, slot, and mesh path. Equipment-only slots are recorded by name.
    /// When <paramref name="attachWeapon"/> is true, the primary weapon (one of the unmeshed <c>equipment_primary_weapon</c>
    /// choices, picked by seed) is attached to its library bone and the model name gets a weapon suffix. Only the
    /// primary weapon is attached; the other equipment stays names only.
    /// </summary>
    /// <param name="attachEquipment">
    /// When true, the equipment the theme draws is attached after the primary weapon, and the model name gets an
    /// <c>#equipment</c> suffix. See <see cref="NapoleonEquipmentResolver"/>. False leaves the output unchanged.
    /// </param>
    public NapoleonComposedSoldier Compose(
        string unitKey,
        string faction,
        int soldierIndex,
        int seed,
        bool attachWeapon = false,
        bool attachEquipment = false)
    {
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentNullException.ThrowIfNull(faction);
        ArgumentOutOfRangeException.ThrowIfNegative(soldierIndex);

        var bound = _resolver.Resolve(unitKey, faction);
        if (!bound.IsBound)
        {
            throw new InvalidDataException($"unit '{unitKey}' is not bound for faction '{faction}': {bound.Reason}");
        }

        var binding = bound.Value!;
        if (binding.ReferencePose is null)
        {
            throw new InvalidDataException($"unit '{unitKey}' has no reference pose: {binding.ReferencePoseDiagnostic ?? "none"}.");
        }

        if (binding.Variant is null)
        {
            throw new InvalidDataException($"unit '{unitKey}' has no uniform variant for faction '{faction}'.");
        }

        var variant = binding.Variant;
        var reference = LoadReference(binding.ReferencePose.File.Path);
        var tint = NapoleonUniformColours.Find(_fileSystem, faction, variant.UniformName, _diagnostics);
        var weaponName = attachWeapon ? PrimaryWeaponName(unitKey, variant, soldierIndex, seed) : null;
        var modelName = $"{variant.File.Path}#{soldierIndex}#{seed}"
            + (weaponName is null ? string.Empty : WeaponModelSuffix)
            + (attachEquipment ? EquipmentModelSuffix : string.Empty);

        var equipment = new List<NapoleonEquipmentRecord>();
        var selected = new List<PartChoice>();
        foreach (var slot in variant.Slots)
        {
            var names = slot.Choices.Where(c => c.Mesh is null).Select(c => c.Name).ToList();
            if (names.Count > 0)
            {
                equipment.Add(new NapoleonEquipmentRecord(slot.Name, names));
            }

            var parts = slot.Choices
                .Select((choice, index) => (Choice: choice, Index: index))
                .Where(entry => entry.Choice.Mesh is not null)
                .ToList();
            if (parts.Count == 0)
            {
                continue;
            }

            var pick = parts[WarscapeVariantSelection.Pick(seed, unitKey, soldierIndex, slot.Name, parts.Count)];
            selected.Add(new PartChoice(
                slot.Name,
                pick.Index,
                pick.Choice.Mesh!,
                ChooseTextures(unitKey, soldierIndex, seed, slot.Name, pick.Choice)));
        }

        var loaded = new List<LoadedPart>(selected.Count);
        foreach (var choice in selected)
        {
            try
            {
                loaded.Add(LoadPart(choice, reference, tint, modelName));
            }
            catch (NotSupportedException exception)
            {
                throw new NotSupportedException(FailureMessage(unitKey, choice) + ": " + exception.Message, exception);
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException(FailureMessage(unitKey, choice) + ": " + exception.Message, exception);
            }
        }

        var subObjects = new ImportedSubObject[loaded.Count];
        for (var i = 0; i < loaded.Count; i++)
        {
            subObjects[i] = loaded[i].Rigid
                ? PlaceRigid(unitKey, loaded[i], loaded, reference)
                : loaded[i].SubObject!;
        }

        if (loaded.Any(p => p.GlossUnbound))
        {
            _diagnostics?.Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                GlossUnmappedReason,
                modelName,
                slot: "gloss maps are named properties, not bound");
        }

        var model = new ImportedModel(
            modelName,
            reference.Skeleton,
            subObjects,
            ImportedSkeletonOrigin.Referenced,
            _context.EnabledFeatureGates);

        NapoleonWeaponPick? weapon = null;
        if (weaponName is not null)
        {
            var part = WeaponPart(unitKey, weaponName);
            var (material, _, _) = BuildMaterial(
                new PartTextures(new BoundFile(EquipmentDiffusePath, WarscapeBindingSource.Inferred), null, null, null),
                tint: null,
                modelName,
                tangentsStored: false);
            WeaponTextureDiagnostics(modelName);
            var item = new WarscapeEquipmentItem(
                weaponName,
                (uint)part.BoneIndex,
                part.Vertices.Select(v => v.Position).ToArray(),
                part.Vertices.Select(v => v.Normal).ToArray(),
                part.Vertices.Select(v => v.TextureCoordinates).ToArray(),
                part.Indices.Select(i => (uint)i).ToArray(),
                material);
            model = WarscapeEquipmentAttachment.Attach(model, item, reference.SourceWorlds);
            weapon = new NapoleonWeaponPick(weaponName, part.Name, (uint)part.BoneIndex);
        }

        var equipmentPicks = new List<WarscapeEquipmentPick>();
        if (attachEquipment)
        {
            var reported = new HashSet<string>(StringComparer.Ordinal);
            if (weaponName is not null)
            {
                // The primary weapon's diagnostics already cover the mesh texture set.
                reported.Add(NapoleonEquipmentResolver.LibraryMesh);
            }

            var materials = new Dictionary<string, ImportedMaterial>(StringComparer.Ordinal);
            foreach (var resolution in NapoleonEquipmentResolver.Resolve(binding, EquipmentParts(unitKey), seed, soldierIndex))
            {
                equipmentPicks.Add(resolution.Pick);
                if (!resolution.Pick.Attached)
                {
                    _diagnostics?.Add(
                        ExternalImportStatus.ImportedWithDiagnostics,
                        resolution.Pick.Reason!,
                        modelName,
                        unitKey: unitKey,
                        slot: resolution.Detail);
                    continue;
                }

                var part = resolution.Part!;
                if (!materials.TryGetValue(part.Library, out var material))
                {
                    var textures = new PartTextures(
                        new BoundFile(NapoleonEquipmentResolver.DiffuseFor(part.Library), WarscapeBindingSource.Inferred),
                        null,
                        null,
                        null);
                    (material, _, _) = BuildMaterial(textures, tint: null, modelName, tangentsStored: false);
                    materials[part.Library] = material;
                    TextureSetDiagnostics(modelName, part.Library, reported);
                }

                var vertices = part.Part.Vertices;
                var item = new WarscapeEquipmentItem(
                    resolution.Pick.Name!,
                    (uint)part.Part.BoneIndex,
                    vertices.Select(v => v.Position).ToArray(),
                    vertices.Select(v => v.Normal).ToArray(),
                    vertices.Select(v => v.TextureCoordinates).ToArray(),
                    part.Part.Indices.Select(i => (uint)i).ToArray(),
                    material);
                model = WarscapeEquipmentAttachment.Attach(model, item, reference.SourceWorlds);
            }
        }

        var picks = loaded.Select(p => new NapoleonPartPick(p.Slot, p.ChoiceIndex, p.MeshPath, p.DiffusePath, p.Tinted)).ToList();
        return new NapoleonComposedSoldier(model, picks, variant.EmptySlotNames, equipment, binding, weapon, equipmentPicks);
    }

    /// <summary>
    /// Normal and gloss files of a library's texture set, each reported once per model. Normals and gloss maps are not
    /// bound: a normal reports <c>normal_map_tangent_missing</c> and a gloss map <c>gloss_map_unmapped</c>.
    /// </summary>
    private void TextureSetDiagnostics(string modelName, string library, ISet<string> reported)
    {
        if (!reported.Add(library))
        {
            return;
        }

        var stem = "variantmodels/equipment/" + NapoleonEquipmentResolver.TextureStem(library);
        var normal = stem + NormalSuffix;
        var gloss = stem + GlossSuffix;
        if (_fileSystem.GetFile(normal) is not null)
        {
            _diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, TangentMissingReason, modelName, slot: $"equipment normal '{normal}'");
        }

        if (_fileSystem.GetFile(gloss) is not null)
        {
            _diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, GlossUnmappedReason, modelName, slot: $"equipment gloss '{gloss}'");
        }
    }

    /// <summary>
    /// Parts of both equipment libraries, mesh first. A missing library file contributes no parts, so its items are
    /// unresolved. A file that fails to parse throws, naming the unit.
    /// </summary>
    private List<NapoleonLibraryPart> EquipmentParts(string unitKey)
    {
        if (_equipmentParts is not null)
        {
            return _equipmentParts;
        }

        var parts = new List<NapoleonLibraryPart>();
        foreach (var path in new[] { NapoleonEquipmentResolver.LibraryMesh, NapoleonEquipmentResolver.LibraryMesh2 })
        {
            var entry = _fileSystem.GetFile(path);
            if (entry is null)
            {
                continue;
            }

            byte[] data;
            using (var stream = entry.Open())
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                data = buffer.ToArray();
            }

            WarscapeEquipmentLibraryFile file;
            try
            {
                file = WarscapeEquipmentLibraryFile.Read(data, path);
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException($"unit '{unitKey}': {exception.Message}", exception);
            }

            parts.AddRange(file.Parts.Select(p => new NapoleonLibraryPart(path, p)));
        }

        _equipmentParts = parts;
        return parts;
    }

    /// <summary>
    /// The primary weapon's choice name for this soldier: one of the unmeshed choices of the <c>equipment_primary_weapon</c>
    /// slot, picked by seed. Null when the variant has no such slot or it has no unmeshed choice.
    /// </summary>
    private static string? PrimaryWeaponName(string unitKey, UnitVariantBinding variant, int soldierIndex, int seed)
    {
        var names = variant.Slots
            .Where(slot => string.Equals(slot.Name, PrimaryWeaponSlot, StringComparison.OrdinalIgnoreCase))
            .SelectMany(slot => slot.Choices)
            .Where(choice => choice.Mesh is null)
            .Select(choice => choice.Name)
            .ToList();
        if (names.Count == 0)
        {
            return null;
        }

        return names[WarscapeVariantSelection.Pick(seed, unitKey, soldierIndex, WeaponPickKey, names.Count)];
    }

    /// <summary>
    /// The library reader decodes no tangent, so the weapon's normal map is not bound. Each of its normal and gloss files
    /// that exists records one diagnostic against the model.
    /// </summary>
    private void WeaponTextureDiagnostics(string modelName)
    {
        if (_fileSystem.GetFile(EquipmentNormalPath) is not null)
        {
            _diagnostics?.Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                TangentMissingReason,
                modelName,
                slot: $"weapon normal '{EquipmentNormalPath}'");
        }

        if (_fileSystem.GetFile(EquipmentGlossPath) is not null)
        {
            _diagnostics?.Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                GlossUnmappedReason,
                modelName,
                slot: $"weapon gloss '{EquipmentGlossPath}'");
        }
    }

    /// <summary>The library part of a weapon choice. Throws when the part is missing or has no bone.</summary>
    private WarscapeEquipmentLibraryPart WeaponPart(string unitKey, string weaponName)
    {
        var library = LoadLibrary(unitKey);
        var partName = weaponName + WeaponPartSuffix;
        var part = library.Parts.FirstOrDefault(p => string.Equals(p.Name, partName, StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                $"unit '{unitKey}': primary weapon '{weaponName}' has no part '{partName}' in '{EquipmentLibraryPath}'.");
        if (part.BoneIndex < 0)
        {
            throw new InvalidDataException(
                $"unit '{unitKey}': primary weapon part '{partName}' in '{EquipmentLibraryPath}' has bone {part.BoneIndex}; a weapon needs a bone.");
        }

        return part;
    }

    /// <summary>The equipment library, parsed once per composer.</summary>
    private WarscapeEquipmentLibraryFile LoadLibrary(string unitKey)
    {
        if (_library is not null)
        {
            return _library;
        }

        var entry = _fileSystem.GetFile(EquipmentLibraryPath)
            ?? throw new InvalidDataException($"unit '{unitKey}': {WarscapePaths.MissingReason(EquipmentLibraryPath)}");
        byte[] data;
        using (var stream = entry.Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            data = buffer.ToArray();
        }

        try
        {
            _library = WarscapeEquipmentLibraryFile.Read(data, EquipmentLibraryPath);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"unit '{unitKey}': {exception.Message}", exception);
        }

        return _library;
    }

    private LoadedPart LoadPart(PartChoice choice, ReferencePose reference, Shogun2FactionColours? tint, string modelName)
    {
        var path = choice.Mesh.Path;
        var file = _loader.Read(path);
        var part = file.Parts[0];
        var folder = FolderName(path);
        var subName = $"{choice.Slot}.{choice.ChoiceIndex}.{folder}";

        var tangentsStored = part.VertexFormat == 1 || (part.VertexFormat == 0 && PlumeTangentsFit);
        var (material, tinted, glossUnbound) = BuildMaterial(choice.Textures, tint, modelName, tangentsStored);
        var diffuse = choice.Textures.Diffuse.Path;
        if (part.VertexFormat == 1)
        {
            var influences = NapoleonVariantPartLoader.SkinnedInfluences(path, part, reference.SourceWorlds);
            var mesh = SkinnedMesh(part, influences, material);
            return new LoadedPart(choice.Slot, choice.ChoiceIndex, path, subName, folder, diffuse, tinted, glossUnbound, false, file, part, material,
                new ImportedSubObject(subName, folder, 0, mesh));
        }

        if (part.VertexFormat == 0)
        {
            return new LoadedPart(choice.Slot, choice.ChoiceIndex, path, subName, folder, diffuse, tinted, glossUnbound, true, file, part, material, null);
        }

        throw new NotSupportedException($"VMPF '{path}' has vertex format {part.VertexFormat}; only formats 0 and 1 are composed.");
    }

    /// <summary>Places a rigid part through the attachment named after its slot on another picked part.</summary>
    private static ImportedSubObject PlaceRigid(
        string unitKey,
        LoadedPart rigid,
        IReadOnlyList<LoadedPart> all,
        ReferencePose reference)
    {
        var attachment = all
            .Where(p => !ReferenceEquals(p, rigid) && p.File.Attachment is not null)
            .Select(p => p.File.Attachment!)
            .FirstOrDefault(a => string.Equals(a.Name, rigid.Slot, StringComparison.OrdinalIgnoreCase));
        if (attachment is null)
        {
            throw new InvalidDataException(
                $"unit '{unitKey}' slot '{rigid.Slot}' part '{rigid.MeshPath}': rigid part has no attachment named '{rigid.Slot}' among the picked parts.");
        }

        if (attachment.Bone >= reference.SourceWorlds.Count)
        {
            throw new InvalidDataException(
                $"unit '{unitKey}' slot '{rigid.Slot}' part '{rigid.MeshPath}': attachment '{attachment.Name}' uses bone {attachment.Bone}; " +
                $"the human reference has {reference.SourceWorlds.Count} bones.");
        }

        var bone = (uint)attachment.Bone;
        var mesh = RigidMesh(rigid.Part, Matrix4x4.Transpose(attachment.Matrix), reference.SourceWorlds[(int)bone], bone, rigid.Material);
        return new ImportedSubObject(rigid.SubName, rigid.Folder, 0, mesh);
    }

    private string FailureMessage(string unitKey, PartChoice choice)
    {
        return $"unit '{unitKey}' slot '{choice.Slot}' part '{choice.Mesh.Path}'";
    }

    private ReferencePose LoadReference(string path)
    {
        if (_references.TryGetValue(path, out var cached))
        {
            return cached;
        }

        var entry = _fileSystem.GetFile(path) ?? throw new InvalidDataException(WarscapePaths.MissingReason(path));
        AnimFile clip;
        using (var stream = entry.Open())
        {
            clip = AnimFile.Read(stream, path);
        }

        var pose = new ReferencePose(
            Shogun2SkeletonImporter.CreateSkeleton(ReferenceFamily, clip),
            WarscapeWeightedReferences.SourceWorlds(clip));
        _references[path] = pose;
        return pose;
    }

    /// <summary>The diffuse file for the choice, with the mask, normal, and gloss files of the same <c>[NN]</c> when present.</summary>
    private static PartTextures ChooseTextures(string unitKey, int soldierIndex, int seed, string slot, VariantChoiceBinding choice)
    {
        var files = choice.Textures;
        var diffuses = files.Where(f => f.Path.EndsWith(DiffuseSuffix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (diffuses.Count == 0)
        {
            throw new InvalidDataException($"slot '{slot}' choice '{choice.Name}' has no diffuse texture.");
        }

        var plain = diffuses.FirstOrDefault(f => !f.Path.Contains('['));
        BoundFile diffuse;
        if (plain is not null)
        {
            diffuse = plain;
        }
        else
        {
            var stemKey = BracketIndex.Replace(diffuses[0].Path[..^DiffuseSuffix.Length], string.Empty).ToLowerInvariant();
            diffuse = diffuses[WarscapeVariantSelection.Pick(seed, unitKey, soldierIndex, "texture:" + stemKey, diffuses.Count)];
        }

        var prefix = diffuse.Path[..^DiffuseSuffix.Length];
        var stem = BracketIndex.Replace(prefix, string.Empty);
        return new PartTextures(
            diffuse,
            FindTexture(files, prefix, stem, ColourMaskSuffix),
            FindTexture(files, prefix, stem, NormalSuffix),
            FindTexture(files, prefix, stem, GlossSuffix));
    }

    private static BoundFile? FindTexture(IReadOnlyList<BoundFile> files, string prefix, string stem, string suffix)
    {
        return files.FirstOrDefault(f => string.Equals(f.Path, prefix + suffix, StringComparison.OrdinalIgnoreCase))
            ?? files.FirstOrDefault(f => string.Equals(f.Path, stem + suffix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// PBR material: base colour (tinted when a mask and colours exist), normal map when it binds, metallic 0, roughness 1,
    /// alpha mask. <paramref name="tangentsStored"/> false means the part stores no tangent frame, so its normal map is
    /// not bound and is reported as <c>normal_map_tangent_missing</c>.
    /// </summary>
    private (ImportedMaterial Material, bool Tinted, bool GlossUnbound) BuildMaterial(
        PartTextures textures,
        Shogun2FactionColours? tint,
        string modelName,
        bool tangentsStored)
    {
        var diffuse = textures.Diffuse.Path;
        var properties = new List<ImportedMaterialProperty>
        {
            ImportedMaterialProperty.FromTextureName(WarscapeMaterialConverter.DiffusePropertyName, diffuse),
        };
        ImportedTextureBinding? normal = null;
        if (textures.Normal is not null)
        {
            var normalPath = textures.Normal.Path;
            properties.Add(ImportedMaterialProperty.FromTextureName(WarscapeMaterialConverter.NormalPropertyName, normalPath));
            if (tangentsStored)
            {
                normal = WarscapeMaterialConverter.BindNormalFile(
                    normalPath, modelName, $"normal '{normalPath}'", _textures, _fileSystem, _diagnostics);
            }
            else
            {
                _diagnostics?.Add(
                    ExternalImportStatus.ImportedWithDiagnostics,
                    TangentMissingReason,
                    modelName,
                    slot: $"normal '{normalPath}'");
            }
        }

        var glossUnbound = false;
        if (textures.Gloss is not null)
        {
            properties.Add(ImportedMaterialProperty.FromTextureName(WarscapeMaterialConverter.GlossPropertyName, textures.Gloss.Path));
            glossUnbound = true;
        }

        ImportedTextureBinding? baseColour = null;
        var tinted = false;
        var status = _textures.Probe(diffuse, _fileSystem);
        if (status == WarscapeDdsStatus.Supported)
        {
            var source = ImportedImageSource.CreateVirtualPath(diffuse);
            if (tint is not null && textures.Mask is not null)
            {
                var baked = _bakes.GetOrBake(diffuse, textures.Mask.Path, tint, Vector3.One, _context);
                source = ImportedImageSource.CreateEmbeddedBytes(baked.ImageBytes, TgaMime, $"{diffuse} tinted {tint.FactionKey}");
                tinted = true;
            }

            baseColour = new ImportedTextureBinding(source, uvSet: 0, new ImportedSampler(), ImportedTextureRole.BaseColor, ImportedChannelRemap.None);
        }
        else
        {
            _diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, "unsupported_dds", modelName, slot: $"diffuse '{diffuse}'");
        }

        var pbr = new ImportedPbrMetallicRoughness(
            baseColorTexture: baseColour,
            normalTexture: normal,
            metallicFactor: 0.0f,
            roughnessFactor: 1.0f,
            alphaMode: ImportedAlphaMode.Mask,
            alphaCutoff: AlphaCutoff);
        return (ImportedMaterial.CreatePbrMetallicRoughness(pbr, properties), tinted, glossUnbound);
    }

    /// <summary>Skinned mesh in engine space at bind. Single-influence vertices carry weight 1 on bone 0.</summary>
    private static ImportedMesh SkinnedMesh(VmpfPart part, IReadOnlyList<VmpfInfluenceVertex> influences, ImportedMaterial material)
    {
        var count = part.VertexCount;
        var vertices = new ImportedVertex[count];
        var uvs = new Vector2[count];
        var bind = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var v = influences[i];
            var position0 = Shogun2AxisSystem.ToEnginePosition(v.Position0);
            var normal0 = Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(v.Normal0));
            var tangent = Shogun2AxisSystem.ToEngineDirection(v.Tangent);
            var binormal = Shogun2AxisSystem.ToEngineDirection(v.Binormal);
            if (v.SingleInfluence)
            {
                vertices[i] = new ImportedVertex(
                    position0, normal0, tangent: tangent, binormal: binormal, boneIndex0: v.BoneIndex0, boneWeight0: 1.0f);
                bind[i] = position0;
            }
            else
            {
                var position1 = Shogun2AxisSystem.ToEnginePosition(v.Position1);
                var normal1 = Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(v.Normal1));
                var w0 = v.Weight0;
                var w1 = 1.0f - w0;
                vertices[i] = new ImportedVertex(
                    position0,
                    normal0,
                    secondaryPosition: position1,
                    secondaryNormal: normal1,
                    tangent: tangent,
                    binormal: binormal,
                    boneIndex0: v.BoneIndex0,
                    boneIndex1: v.BoneIndex1,
                    boneWeight0: w0,
                    boneWeight1: w1);
                bind[i] = Vector3.Lerp(position0, position1, w1);
            }

            uvs[i] = Rmv2ModelImporter.ToEngineUv(part.Vertices[i].Uv);
        }

        return CreateMesh(part, vertices, uvs, bind, isSkinned: true, material);
    }

    /// <summary>Rigid part in model space through its attachment and bone, weight 1 to that bone.</summary>
    private static ImportedMesh RigidMesh(VmpfPart part, Matrix4x4 attachment, Matrix4x4 bone, uint boneIndex, ImportedMaterial material)
    {
        var count = part.VertexCount;
        var vertices = new ImportedVertex[count];
        var uvs = new Vector2[count];
        var bind = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var v = part.Vertices[i];
            var position = Vector3.Transform(Vector3.Transform(v.Position0, attachment), bone);
            var normal = Vector3.TransformNormal(Vector3.TransformNormal(v.Normal0, attachment), bone);
            var tangent = Vector3.TransformNormal(Vector3.TransformNormal(v.Tangent0, attachment), bone);
            var binormal = Vector3.TransformNormal(Vector3.TransformNormal(v.Binormal0, attachment), bone);
            var enginePosition = Shogun2AxisSystem.ToEnginePosition(position);
            vertices[i] = new ImportedVertex(
                enginePosition,
                Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(normal)),
                tangent: UnitOrZero(Shogun2AxisSystem.ToEngineDirection(tangent)),
                binormal: UnitOrZero(Shogun2AxisSystem.ToEngineDirection(binormal)),
                boneIndex0: boneIndex,
                boneWeight0: 1.0f);
            bind[i] = enginePosition;
            uvs[i] = Rmv2ModelImporter.ToEngineUv(v.Uv);
        }

        return CreateMesh(part, vertices, uvs, bind, isSkinned: true, material);
    }

    /// <summary>Normalized when non-zero; a zero vector stays zero (the shader passes it through).</summary>
    private static Vector3 UnitOrZero(Vector3 direction)
    {
        var length = direction.Length();
        return length > 0.0f ? direction / length : Vector3.Zero;
    }

    private static ImportedMesh CreateMesh(
        VmpfPart part,
        ImportedVertex[] vertices,
        Vector2[] uvs,
        Vector3[] boundedPositions,
        bool isSkinned,
        ImportedMaterial material)
    {
        var indices = Rmv2ModelImporter.ConvertIndices(part.Indices.ToArray());
        var box = AxisAlignedBoundingBox.CreateFromPoints(boundedPositions);
        var center = (box.Min + box.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, box.Max));
        var meshPart = new ImportedMeshPart(
            uvs,
            null,
            startIndex: 0,
            indexCount: (uint)indices.Length,
            blendEnabled: false,
            materialIndex: 0);
        return new ImportedMesh(
            vertices,
            indices,
            box,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: isSkinned,
            materials: [material],
            meshParts: [meshPart]);
    }

    /// <summary>The mesh folder name: the path segment before <c>/mesh/</c>, or the file name without extension.</summary>
    private static string FolderName(string meshPath)
    {
        var normalized = meshPath.Replace('\\', '/');
        var marker = normalized.IndexOf(MeshFolderMarker, StringComparison.OrdinalIgnoreCase);
        if (marker > 0)
        {
            var head = normalized[..marker];
            return head[(head.LastIndexOf('/') + 1)..];
        }

        return Path.GetFileNameWithoutExtension(normalized);
    }

    private sealed record ReferencePose(ImportedSkeleton Skeleton, IReadOnlyList<Matrix4x4> SourceWorlds);

    private sealed record PartTextures(BoundFile Diffuse, BoundFile? Mask, BoundFile? Normal, BoundFile? Gloss);

    private sealed record PartChoice(string Slot, int ChoiceIndex, BoundFile Mesh, PartTextures Textures);

    /// <summary>A picked part after loading. Rigid parts have no sub-object until they are placed.</summary>
    private sealed record LoadedPart(
        string Slot,
        int ChoiceIndex,
        string MeshPath,
        string SubName,
        string Folder,
        string DiffusePath,
        bool Tinted,
        bool GlossUnbound,
        bool Rigid,
        VmpfFile File,
        VmpfPart Part,
        ImportedMaterial Material,
        ImportedSubObject? SubObject);
}
