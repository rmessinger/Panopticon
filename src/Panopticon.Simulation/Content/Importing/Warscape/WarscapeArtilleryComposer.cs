#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Binds an artillery unit key to its piece and imports the pieces. The chain (measured on the installs):
/// <c>units.key</c> to <c>unit_stats_land.key</c>; <c>unit_stats_land.gun_type</c> to <c>gun_types</c>; the gun's
/// <c>model</c> to <c>warscape_animated</c> (texture directory) and <c>warscape_animated_lod</c> (LOD 1 first by filename);
/// <c>gun_animations_table</c> to animation_tables.txt; the <c>destruction_animation</c> key to its textures and its
/// <c>.rigid_model_animation</c> LOD. Every engine clip binds to the STAND clip's frame 0, not its own.
/// </summary>
/// <remarks>
/// The gun_types table is read here and not by <see cref="WarscapeTables"/>, so content without it still loads for the
/// other unit paths. A missing row or file gives a reason rather than a throw, as in <see cref="WarscapeUnitResolver"/>.
/// </remarks>
internal sealed class WarscapeArtilleryComposer
{
    public const string StandSlot = "STAND";

    private const string FireSlot = "FIRE";
    private const string ReturnSlot = "RETURN_TO_FIRING_POSITION";
    private const string StepSlot = "STEP_FORWARD";
    private const string GunTypesDirectory = "db";
    private const string DestructionExtension = ".rigid_model_animation";

    private static readonly string[] OptionalSlots = { FireSlot, ReturnSlot, StepSlot };

    private readonly FileSystem _fileSystem;
    private readonly WarscapeTables _tables;
    private readonly DbTable? _gunTypes;
    private readonly WarscapeAnimationBinder _animations;
    private readonly WarscapeAnimatableModelImporter _models;
    private readonly WarscapeRigidAnimationImporter _rigid;
    private readonly WarscapeAnimationImporter _clips;
    private readonly AssetImportContext _context;

    /// <summary>Reads the title's tables, the gun_types table when the packs hold one, and animation_tables.txt.</summary>
    public WarscapeArtilleryComposer(FileSystem fileSystem, WarscapeTitle title, ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        _tables = WarscapeTables.Load(fileSystem, WarscapeSchemas.For(title));
        _gunTypes = ReadGunTypes(fileSystem, WarscapeSchemas.GunTypesFor(title));
        _animations = new WarscapeAnimationBinder(fileSystem);
        _models = new WarscapeAnimatableModelImporter(diagnostics);
        _rigid = new WarscapeRigidAnimationImporter(diagnostics);
        _clips = new WarscapeAnimationImporter(diagnostics);
        _context = new AssetImportContext(fileSystem, language: null);
    }

    /// <summary>Binds the unit's piece, its LODs, textures, animation slots, and destruction pair. Missing data gives a reason.</summary>
    public BindingOutcome<WarscapeArtilleryBinding> Resolve(string unitKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitKey);

        if (SingleRow(_tables.Units, "key", unitKey) is null)
        {
            return Unbound<WarscapeArtilleryBinding>($"unit '{unitKey}' is not in units");
        }

        var stats = SingleRow(_tables.UnitStatsLand, "key", unitKey);
        if (stats is null)
        {
            return Unbound<WarscapeArtilleryBinding>($"unit '{unitKey}' has no unit_stats_land row");
        }

        var gunType = stats.Get<string?>("gun_type");
        if (string.IsNullOrEmpty(gunType))
        {
            return Unbound<WarscapeArtilleryBinding>($"unit '{unitKey}' has no gun_type");
        }

        if (_gunTypes is null)
        {
            return Unbound<WarscapeArtilleryBinding>("the packs hold no gun_types table");
        }

        var gun = SingleRow(_gunTypes, "gun_type", gunType);
        if (gun is null)
        {
            return Unbound<WarscapeArtilleryBinding>($"gun type '{gunType}' has no gun_types row");
        }

        var model = gun.Get<string>("model");
        var modelRow = SingleRow(_tables.WarscapeAnimated, "key", model);
        if (modelRow is null)
        {
            return Unbound<WarscapeArtilleryBinding>($"model '{model}' has no warscape_animated row");
        }

        var lods = BindLods(model);
        if (!lods.IsBound)
        {
            return Unbound<WarscapeArtilleryBinding>(lods.Reason!);
        }

        var tableName = gun.Get<string>("gun_animations_table");
        var table = _animations.FindTable(tableName);
        if (table is null)
        {
            return Unbound<WarscapeArtilleryBinding>($"animation table '{tableName}' is not defined in animation_tables.txt");
        }

        var stand = _animations.BindSlot(table, StandSlot);
        if (!stand.IsBound)
        {
            return Unbound<WarscapeArtilleryBinding>(stand.Reason!);
        }

        var slots = new Dictionary<string, ClipSlotBinding> { [StandSlot] = stand.Value! };
        var unboundSlots = new Dictionary<string, string>();
        foreach (var slot in OptionalSlots)
        {
            var bound = _animations.BindSlot(table, slot);
            if (bound.IsBound)
            {
                slots[slot] = bound.Value!;
            }
            else
            {
                unboundSlots[slot] = bound.Reason!;
            }
        }

        var destructionKey = gun.Get<string>("destruction_animation");
        if (destructionKey.Length == 0)
        {
            return Unbound<WarscapeArtilleryBinding>($"gun type '{gunType}' has no destruction_animation");
        }

        var destroyed = SingleRow(_tables.WarscapeAnimated, "key", destructionKey);
        if (destroyed is null)
        {
            return Unbound<WarscapeArtilleryBinding>($"destruction '{destructionKey}' has no warscape_animated row");
        }

        var destructionLods = BindLods(destructionKey);
        if (!destructionLods.IsBound)
        {
            return Unbound<WarscapeArtilleryBinding>(destructionLods.Reason!);
        }

        var destructionAnimation = destructionLods.Value![0];
        if (!destructionAnimation.Path.EndsWith(DestructionExtension, StringComparison.OrdinalIgnoreCase))
        {
            return Unbound<WarscapeArtilleryBinding>($"destruction '{destructionKey}' first LOD '{destructionAnimation.Path}' is not a {DestructionExtension} file");
        }

        return BindingOutcome<WarscapeArtilleryBinding>.Bound(new WarscapeArtilleryBinding(
            unitKey,
            gunType,
            model,
            modelRow.Get<string>("texture_filename_base"),
            lods.Value!,
            tableName,
            slots,
            unboundSlots,
            destructionKey,
            destroyed.Get<string>("texture_filename_base"),
            destructionAnimation));
    }

    /// <summary>The intact piece: LOD 1 with the STAND clip's frame 0 as its skeleton and the model's texture directory.</summary>
    public BindingOutcome<ImportedModel> Compose(string unitKey)
    {
        var bound = Resolve(unitKey);
        if (!bound.IsBound)
        {
            return Unbound<ImportedModel>(bound.Reason!);
        }

        var binding = bound.Value!;
        ImportedSkeleton skeleton = StandSkeleton(binding);
        var lod1 = binding.Lods[0];
        ImportedModel? model = _models.Import(lod1.Path, _context, skeleton, binding.TextureDirectory);
        return model is null
            ? Unbound<ImportedModel>(WarscapePaths.MissingReason(lod1.Path))
            : BindingOutcome<ImportedModel>.Bound(model);
    }

    /// <summary>One bound slot's clip (its first variant), imported against the STAND clip's frame 0.</summary>
    public BindingOutcome<ImportedAnimation> ImportSlot(string unitKey, string slot)
    {
        ArgumentException.ThrowIfNullOrEmpty(slot);

        var bound = Resolve(unitKey);
        if (!bound.IsBound)
        {
            return Unbound<ImportedAnimation>(bound.Reason!);
        }

        var binding = bound.Value!;
        if (!binding.Slots.TryGetValue(slot, out var clipSlot))
        {
            return Unbound<ImportedAnimation>(binding.UnboundSlots.TryGetValue(slot, out var reason)
                ? reason
                : $"slot '{slot}' is not bound for unit '{unitKey}'");
        }

        if (clipSlot.Variants.Count == 0)
        {
            return Unbound<ImportedAnimation>($"slot '{slot}' has no clip variants");
        }

        var clipPath = clipSlot.Variants[0].File.Path;
        ImportedAnimation? animation = _clips.ImportAnimationAgainst(clipPath, _context, StandSkeleton(binding));
        return animation is null
            ? Unbound<ImportedAnimation>(WarscapePaths.MissingReason(clipPath))
            : BindingOutcome<ImportedAnimation>.Bound(animation);
    }

    /// <summary>The destroyed piece and its embedded clip. Textures come from the destruction row.</summary>
    public BindingOutcome<WarscapeDestructionPiece> ComposeDestruction(string unitKey)
    {
        var bound = Resolve(unitKey);
        if (!bound.IsBound)
        {
            return Unbound<WarscapeDestructionPiece>(bound.Reason!);
        }

        var binding = bound.Value!;
        var path = binding.DestructionAnimation.Path;
        ImportedModel? model = _rigid.Import(path, _context, binding.DestructionTextureDirectory);
        ImportedAnimation? animation = _rigid.ImportAnimation(path, _context);
        if (model is null || animation is null)
        {
            return Unbound<WarscapeDestructionPiece>(WarscapePaths.MissingReason(path));
        }

        return BindingOutcome<WarscapeDestructionPiece>.Bound(new WarscapeDestructionPiece(model, animation));
    }

    /// <summary>The engine skeleton: the STAND clip's frame 0 pose, in the clip's bone table.</summary>
    private ImportedSkeleton StandSkeleton(WarscapeArtilleryBinding binding)
    {
        var clipPath = binding.Slots[StandSlot].Variants[0].File.Path;
        using Stream stream = _fileSystem.GetFile(clipPath)!.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        AnimFile clip = WarscapeAnimationImporter.ParseClip(memory.ToArray(), clipPath);
        return Shogun2SkeletonImporter.CreateSkeleton(clipPath, clip);
    }

    private BindingOutcome<IReadOnlyList<BoundFile>> BindLods(string key)
    {
        var rows = _tables.WarscapeAnimatedLod.Rows
            .Where(row => string.Equals(row.Get<string>("animated"), key, StringComparison.OrdinalIgnoreCase))
            .OrderBy(row => row.Get<string>("filename"), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (rows.Count == 0)
        {
            return BindingOutcome<IReadOnlyList<BoundFile>>.Missing($"model '{key}' has no warscape_animated_lod rows");
        }

        var files = new List<BoundFile>(rows.Count);
        foreach (var row in rows)
        {
            var path = WarscapePaths.Normalize(row.Get<string>("filename"));
            if (!WarscapePaths.Exists(_fileSystem, path))
            {
                return BindingOutcome<IReadOnlyList<BoundFile>>.Missing(WarscapePaths.MissingReason(path));
            }

            files.Add(new BoundFile(path, WarscapeBindingSource.Data));
        }

        return BindingOutcome<IReadOnlyList<BoundFile>>.Bound(files);
    }

    /// <summary>Reads the gun_types table. Null when the packs hold none; throws when more than one file is present.</summary>
    private static DbTable? ReadGunTypes(FileSystem fileSystem, DbSchema schema)
    {
        var directory = GunTypesDirectory + @"\" + schema.TableName;
        var entries = fileSystem.GetFilesInDirectory(directory).ToList();
        if (entries.Count == 0)
        {
            return null;
        }

        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one table file in '{directory}', found {entries.Count}.");
        }

        var entry = entries[0];
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entry.FilePath, schema);
    }

    private static DbRow? SingleRow(DbTable table, string column, string value)
    {
        var rows = table.Rows
            .Where(row => string.Equals(row.Get<string>(column), value, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (rows.Count > 1)
        {
            throw new InvalidDataException($"{table.Path} has {rows.Count} rows with {column} '{value}'.");
        }

        return rows.Count == 0 ? null : rows[0];
    }

    private static BindingOutcome<T> Unbound<T>(string reason)
        where T : class
    {
        return BindingOutcome<T>.Missing(reason);
    }
}
