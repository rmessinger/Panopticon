#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>One composed part: its slot key, the part name picked, and how many parts the slot chose from.</summary>
internal sealed record EmpireSoldierPartPick(string Slot, string PartName, int ChoiceCount);

/// <summary>The primary weapon: the equipment item, the record picked from it, and the bone the record code names.</summary>
internal sealed record EmpireWeaponPick(string Item, string RecordName, uint Bone);

/// <summary>A composed soldier: the model, its part picks in slot order, the weapon pick or null, and the unit binding.</summary>
internal sealed record EmpireComposedSoldier(
    ImportedModel Model,
    IReadOnlyList<EmpireSoldierPartPick> Parts,
    EmpireWeaponPick? Weapon,
    WarscapeUnitBinding Binding,
    IReadOnlyList<WarscapeEquipmentPick> Equipment);

/// <summary>
/// Composes one animated EMPIRE soldier from its unit's LOD1 weighted mesh. Each slot (see <see cref="WarscapePartSlots"/>)
/// contributes one part, picked by <see cref="WarscapeVariantSelection"/> over the slot's parts in file order. The
/// primary weapon is the <c>rigid_equip_&lt;item&gt;NN</c> record of <c>unitmodels/euro_equipment.variant_weighted_mesh</c>
/// picked for the unit's primary weapon item, attached to the bone its record code names (inferred). The parts are
/// skinned to the human reference pose as the weighted importer places them.
/// </summary>
internal sealed class EmpireSoldierComposer
{
    private const string EquipmentPath = "unitmodels/euro_equipment.variant_weighted_mesh";
    private const string HumanFamily = "human";
    private const string PrimaryWeaponSlot = "primary_weapon";
    private const string RecordPrefix = "rigid_equip_";
    private const string GlossSuffix = "_gloss_map.dds";

    private readonly FileSystem _fileSystem;
    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly WarscapeUnitResolver _resolver;
    private readonly WarscapeWeightedModelImporter _importer;
    private readonly AssetImportContext _context;
    private readonly WarscapeTextureResolver _textures = new();
    private readonly WarscapeFactionTint _factionTint;
    private readonly Dictionary<string, ImportedModel> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WarscapeWeightedMeshFile> _files = new(StringComparer.OrdinalIgnoreCase);

    public EmpireSoldierComposer(FileSystem fileSystem, ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        _diagnostics = diagnostics;
        _resolver = new WarscapeUnitResolver(fileSystem, WarscapeTitle.Empire);
        _importer = new WarscapeWeightedModelImporter(diagnostics);
        _context = new AssetImportContext(fileSystem, language: null);
        _factionTint = new WarscapeFactionTint(fileSystem, diagnostics);
    }

    /// <summary>
    /// Composes one soldier in bind pose. <paramref name="includeWeapon"/> false omits the primary weapon. Throws
    /// <see cref="InvalidDataException"/> with the unit key when the unit does not bind, a part or record is missing,
    /// or the primary weapon item has no record.
    /// </summary>
    /// <param name="faction">
    /// EMPIRE faction key (a <c>factions</c> row). The soldier parts' base colour is tinted with that faction's uniform
    /// colour through their gloss map. Null composes the plain diffuse. An unknown faction, a missing table, or a gloss
    /// map that cannot be read is a diagnostic; the model still composes untinted. Rigid equipment is never tinted.
    /// </param>
    /// <param name="includeEquipment">
    /// True resolves the non-primary theme items (see <see cref="EmpireEquipmentResolver"/>), attaches the carried ones after
    /// the primary weapon, and appends <c>#equipped</c> to the model name. Every other output is the same as false.
    /// </param>
    public EmpireComposedSoldier Compose(string unitKey, int soldierIndex, int seed, bool includeWeapon = true, string? faction = null, bool includeEquipment = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitKey);
        ArgumentOutOfRangeException.ThrowIfNegative(soldierIndex);

        var outcome = _resolver.Resolve(unitKey);
        if (!outcome.IsBound)
        {
            throw new InvalidDataException($"unit '{unitKey}': {outcome.Reason}");
        }

        var binding = outcome.Value!;
        var path = binding.Lods[0].File.Path;
        var source = LoadModel(unitKey, path);
        var file = LoadFile(unitKey, path);
        var human = HumanReference();
        if (!ReferenceEquals(source.Skeleton, human.Skeleton))
        {
            throw new InvalidDataException($"unit '{unitKey}': soldier model '{path}' is not fitted to the '{HumanFamily}' reference skeleton.");
        }

        var drawable = Enumerable.Range(0, file.Parts.Count)
            .Where(index => file.Parts[index].Vertices.Count > 0 && file.Parts[index].Indices.Count > 0)
            .ToList();
        var names = drawable.Select(index => file.Parts[index].Name).ToList();

        var subObjects = new List<ImportedSubObject>();
        var parts = new List<EmpireSoldierPartPick>();
        foreach (var (slot, members) in WarscapePartSlots.Group(names))
        {
            var partIndex = drawable[members[WarscapeVariantSelection.Pick(seed, unitKey, soldierIndex, slot, members.Count)]];
            var part = file.Parts[partIndex];
            subObjects.Add(FindPart(unitKey, source, partIndex, part));
            parts.Add(new EmpireSoldierPartPick(slot, part.Name, members.Count));
        }

        var modelName = $"{unitKey}#{soldierIndex}#{seed}#{(includeWeapon ? "armed" : "unarmed")}{(includeEquipment ? "#equipped" : string.Empty)}";
        var baseName = WarscapeWeightedTextureIndex.For(_fileSystem).BaseFor(path);
        _factionTint.Apply(subObjects, modelName, baseName + GlossSuffix, faction);
        var model = new ImportedModel(modelName, human.Skeleton, subObjects, source.SkeletonOrigin, source.EnabledFeatureGates);

        EmpireWeaponPick? weapon = null;
        var items = PrimaryWeaponItems(binding);
        if (includeWeapon && items.Count > 0)
        {
            var pool = WeaponRecords(unitKey, LoadFile(unitKey, EquipmentPath), items);
            var chosen = pool[WarscapeVariantSelection.Pick(seed, unitKey, soldierIndex, "equipment:" + PrimaryWeaponSlot, pool.Count)];
            var item = ToItem(unitKey, chosen.Record, chosen.Index);
            weapon = new EmpireWeaponPick(chosen.Item, chosen.Record.Name, chosen.Record.Code);
            model = WarscapeEquipmentAttachment.Attach(model, item, human.SourceWorlds);
        }

        var equipment = new List<WarscapeEquipmentPick>();
        if (includeEquipment)
        {
            var records = LoadFile(unitKey, EquipmentPath).Equipment;
            foreach (var resolution in EmpireEquipmentResolver.Resolve(binding, records, seed, soldierIndex))
            {
                var pick = resolution.Pick;
                equipment.Add(pick);
                if (!pick.Attached)
                {
                    _diagnostics?.Add(
                        ExternalImportStatus.ImportedWithDiagnostics,
                        pick.Reason!,
                        modelName,
                        unitKey: unitKey,
                        slot: DescribeEquipment(pick));
                    continue;
                }

                var record = records[resolution.RecordIndex];
                model = WarscapeEquipmentAttachment.Attach(model, ToItem(unitKey, record, resolution.RecordIndex), human.SourceWorlds);
            }
        }

        return new EmpireComposedSoldier(model, parts, weapon, binding, equipment);
    }

    private static string DescribeEquipment(WarscapeEquipmentPick pick)
    {
        return $"slot '{pick.Slot}' item '{pick.Item}' record '{pick.Name ?? "none"}' bone {pick.Bone?.ToString() ?? "none"}";
    }

    private static List<string> PrimaryWeaponItems(WarscapeUnitBinding binding)
    {
        return binding.Equipment
            .Where(slot => string.Equals(slot.Slot, PrimaryWeaponSlot, StringComparison.Ordinal))
            .SelectMany(slot => slot.ItemNames)
            .ToList();
    }

    /// <summary>
    /// Every record named <c>rigid_equip_&lt;item&gt;</c> followed by digits, for each item in order, in file order.
    /// An item with no record is an error.
    /// </summary>
    private static List<(string Item, int Index, WarscapeWeightedEquipment Record)> WeaponRecords(
        string unitKey,
        WarscapeWeightedMeshFile file,
        IReadOnlyList<string> items)
    {
        var pool = new List<(string Item, int Index, WarscapeWeightedEquipment Record)>();
        foreach (var item in items)
        {
            var pattern = EmpireEquipmentResolver.RecordPattern(item);
            var matches = file.Equipment
                .Select((record, index) => (Record: record, Index: index))
                .Where(entry => pattern.IsMatch(entry.Record.Name))
                .ToList();
            if (matches.Count == 0)
            {
                throw new InvalidDataException(
                    $"unit '{unitKey}': primary weapon item '{item}' has no record '{RecordPrefix}{item}NN' in '{EquipmentPath}'.");
            }

            pool.AddRange(matches.Select(entry => (item, entry.Index, entry.Record)));
        }

        return pool;
    }

    private ImportedSubObject FindPart(string unitKey, ImportedModel model, int partIndex, WarscapeWeightedPart part)
    {
        var fullName = $"{model.Name}.{partIndex}.{part.Name}";
        return model.SubObjects.FirstOrDefault(sub => string.Equals(sub.FullName, fullName, StringComparison.Ordinal))
            ?? throw new InvalidDataException($"unit '{unitKey}': soldier model '{model.Name}' has no sub-object for part {partIndex} '{part.Name}'.");
    }

    private WarscapeEquipmentItem ToItem(string unitKey, WarscapeWeightedEquipment record, int recordIndex)
    {
        var mesh = record.Mesh;
        if (mesh.Vertices.Count == 0 || mesh.Indices.Count == 0)
        {
            throw new InvalidDataException($"unit '{unitKey}': equipment record '{record.Name}' in '{EquipmentPath}' has no geometry.");
        }

        var material = WarscapeMaterialConverter.Convert(mesh, EquipmentPath, recordIndex, _context, _textures, _diagnostics);
        return new WarscapeEquipmentItem(
            record.Name,
            record.Code,
            mesh.Vertices.Select(vertex => vertex.Position).ToArray(),
            mesh.Vertices.Select(vertex => vertex.Normal).ToArray(),
            mesh.Vertices.Select(vertex => vertex.TextureCoordinates).ToArray(),
            mesh.Indices.ToArray(),
            material,
            mesh.Vertices.Select(vertex => vertex.Tangent).ToArray(),
            mesh.Vertices.Select(vertex => vertex.Binormal).ToArray());
    }

    private WarscapeWeightedReference HumanReference()
    {
        return WarscapeWeightedReferences.For(_fileSystem).FirstOrDefault(reference => reference.Family == HumanFamily)
            ?? throw new InvalidDataException($"the '{HumanFamily}' reference pose is not in the packs.");
    }

    private ImportedModel LoadModel(string unitKey, string path)
    {
        if (_models.TryGetValue(path, out var cached))
        {
            return cached;
        }

        ImportedModel? model;
        try
        {
            model = _importer.ImportModel(path, _context);
        }
        catch (NotSupportedException exception)
        {
            throw new NotSupportedException($"unit '{unitKey}': soldier model file '{path}': {exception.Message}", exception);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"unit '{unitKey}': soldier model file '{path}': {exception.Message}", exception);
        }

        if (model is null)
        {
            throw new InvalidDataException($"unit '{unitKey}': {WarscapePaths.MissingReason(path)}");
        }

        _models[path] = model;
        return model;
    }

    private WarscapeWeightedMeshFile LoadFile(string unitKey, string path)
    {
        if (_files.TryGetValue(path, out var cached))
        {
            return cached;
        }

        var entry = _fileSystem.GetFile(path) ?? throw new InvalidDataException($"unit '{unitKey}': {WarscapePaths.MissingReason(path)}");
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var file = WarscapeWeightedMeshFile.Read(memory.ToArray(), path);
        _files[path] = file;
        return file;
    }
}
