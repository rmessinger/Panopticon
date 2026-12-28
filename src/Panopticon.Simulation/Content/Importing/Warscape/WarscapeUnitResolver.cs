#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Binds a unit key to the pack files that draw it in EMPIRE or NAPOLEON: TOTAL WAR.
/// </summary>
/// <remarks>
/// Data links: <c>units.key</c> to <c>unit_stats_land.key</c>; <c>soldier_model</c> to <c>warscape_animated.key</c>;
/// <c>warscape_animated_lod.animated</c> to that key; <c>equipment_theme</c> to <c>warscape_equipment_themes.theme</c>;
/// <c>man_animations_table</c> to animation_tables.txt. Inferred links: the texture suffixes, the uniform variant path
/// template, the <c>man</c> skeleton to the <c>human</c> reference pose, and the idle and march slot names by training level.
/// Every bound file is checked against the packs; a missing row or file gives a reason rather than a throw.
/// </remarks>
internal sealed class WarscapeUnitResolver
{
    private const string UntrainedLevel = "untrained";
    private const string UntrainedIdleSlot = "STAND_IDLE_1";
    private const string TrainedIdleSlot = "STAND_TRAINED_IDLE_1";
    private const string UntrainedMarchSlot = "WALK_1";
    private const string TrainedMarchSlot = "WALK_TRAINED_1";
    private const string ManSkeleton = "man";
    private const string HumanPoseKey = "human";
    private const string UniformVariantDirectory = "variantmodels/units/";
    private const string UniformVariantSuffix = ".soldier.unit_variant";
    private const string DiffuseSuffix = "_diffuse.dds";
    private const string NormalSuffix = "_normal.dds";
    private const string GlossSuffix = "_gloss_map.dds";

    private static readonly string[] ThemeSlots = { "primary_weapon", "secondary_weapon", "defensive", "ambient", "personal" };

    private readonly FileSystem _fileSystem;
    private readonly WarscapeTitle _title;
    private readonly WarscapeTables _tables;
    private readonly WarscapeAnimationBinder _animations;

    /// <summary>Reads the title's tables and the animation table file. Throws when any of them is missing or malformed.</summary>
    public WarscapeUnitResolver(FileSystem fileSystem, WarscapeTitle title)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        _title = title;
        _tables = WarscapeTables.Load(fileSystem, WarscapeSchemas.For(title));
        _animations = new WarscapeAnimationBinder(fileSystem);
    }

    /// <summary>
    /// Binds one unit. <paramref name="faction"/> selects the NAPOLEON uniform and is required for that title; EMPIRE
    /// ignores it. Unknown units and missing rows or files give a reason.
    /// </summary>
    public BindingOutcome<WarscapeUnitBinding> Resolve(string unitKey, string? faction = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitKey);

        var uniformFaction = _title == WarscapeTitle.Napoleon ? RequireFaction(faction) : null;

        var unit = SingleRow(_tables.Units, "key", unitKey);
        if (unit is null)
        {
            return Unbound($"unit '{unitKey}' is not in units");
        }

        var stats = SingleRow(_tables.UnitStatsLand, "key", unitKey);
        if (stats is null)
        {
            return Unbound($"unit '{unitKey}' has no unit_stats_land row");
        }

        var soldierModel = stats.Get<string>("soldier_model");
        var animated = SingleRow(_tables.WarscapeAnimated, "key", soldierModel);
        if (animated is null)
        {
            return Unbound($"soldier model '{soldierModel}' has no warscape_animated row");
        }

        var lods = BindLods(soldierModel);
        if (!lods.IsBound)
        {
            return Unbound(lods.Reason!);
        }

        var textures = BindTextures(animated.Get<string>("texture_filename_base"));
        if (!textures.IsBound)
        {
            return Unbound(textures.Reason!);
        }

        var equipmentTheme = stats.Get<string>("equipment_theme");
        var equipment = BindEquipment(equipmentTheme);
        if (!equipment.IsBound)
        {
            return Unbound(equipment.Reason!);
        }

        BindingOutcome<UnitVariantBinding>? variant = null;
        if (uniformFaction is not null)
        {
            variant = BindUniform(unitKey, uniformFaction);
            if (!variant.IsBound)
            {
                return Unbound(variant.Reason!);
            }
        }

        var manTable = stats.Get<string>("man_animations_table");
        var table = _animations.FindTable(manTable);
        if (table is null)
        {
            return Unbound($"animation table '{manTable}' is not defined in animation_tables.txt");
        }

        var trained = !string.Equals(stats.Get<string>("unit_training_level"), UntrainedLevel, StringComparison.OrdinalIgnoreCase);
        var idle = trained
            ? _animations.BindSlot(table, TrainedIdleSlot, UntrainedIdleSlot)
            : _animations.BindSlot(table, UntrainedIdleSlot);
        if (!idle.IsBound)
        {
            return Unbound(idle.Reason!);
        }

        var march = trained
            ? _animations.BindSlot(table, TrainedMarchSlot, UntrainedMarchSlot)
            : _animations.BindSlot(table, UntrainedMarchSlot);
        if (!march.IsBound)
        {
            return Unbound(march.Reason!);
        }

        WarscapeReferencePose? pose = null;
        string? poseDiagnostic = null;
        if (!string.Equals(table.SkeletonType, ManSkeleton, StringComparison.OrdinalIgnoreCase))
        {
            poseDiagnostic = $"skeleton type '{table.SkeletonType}' has no reference pose mapping";
        }
        else
        {
            var poseRow = SingleRow(_tables.AnimReferencePoses, "key", HumanPoseKey);
            if (poseRow is null)
            {
                return Unbound($"skeleton '{table.SkeletonType}' has no anim_reference_poses row '{HumanPoseKey}'");
            }

            var posePath = WarscapePaths.Normalize(poseRow.Get<string>("path"));
            if (!WarscapePaths.Exists(_fileSystem, posePath))
            {
                return Unbound(WarscapePaths.MissingReason(posePath));
            }

            pose = new WarscapeReferencePose(
                new BoundFile(posePath, WarscapeBindingSource.Inferred),
                poseRow.Get<string>("root_node"));
        }

        var fragments = table.Fragments.Select(fragment => fragment.Name).ToList();
        return BindingOutcome<WarscapeUnitBinding>.Bound(new WarscapeUnitBinding(
            _title,
            unit.Get<string>("key"),
            unit.Get<string>("class"),
            uniformFaction,
            soldierModel,
            stats.Get<string>("man_entity"),
            equipmentTheme,
            stats.Get<string>("unit_training_level"),
            lods.Value!,
            textures.Value!,
            equipment.Value!,
            variant?.Value,
            pose,
            manTable,
            table.SkeletonType,
            fragments,
            idle.Value!,
            march.Value!,
            poseDiagnostic));
    }

    private static string RequireFaction(string? faction)
    {
        ArgumentException.ThrowIfNullOrEmpty(faction);
        return faction;
    }

    private static BindingOutcome<WarscapeUnitBinding> Unbound(string reason)
    {
        return BindingOutcome<WarscapeUnitBinding>.Missing(reason);
    }

    private BindingOutcome<IReadOnlyList<BoundLod>> BindLods(string soldierModel)
    {
        var rows = _tables.WarscapeAnimatedLod.Rows
            .Where(row => string.Equals(row.Get<string>("animated"), soldierModel, StringComparison.OrdinalIgnoreCase))
            .OrderBy(row => row.Get<string>("filename"), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (rows.Count == 0)
        {
            return BindingOutcome<IReadOnlyList<BoundLod>>.Missing($"soldier model '{soldierModel}' has no warscape_animated_lod rows");
        }

        var lods = new List<BoundLod>(rows.Count);
        foreach (var row in rows)
        {
            var path = WarscapePaths.Normalize(row.Get<string>("filename"));
            if (!WarscapePaths.Exists(_fileSystem, path))
            {
                return BindingOutcome<IReadOnlyList<BoundLod>>.Missing(WarscapePaths.MissingReason(path));
            }

            lods.Add(new BoundLod(new BoundFile(path, WarscapeBindingSource.Data), row.Get<float>("range")));
        }

        return BindingOutcome<IReadOnlyList<BoundLod>>.Bound(lods);
    }

    /// <summary>The diffuse texture is required; normal and gloss maps are bound when the packs hold them.</summary>
    private BindingOutcome<IReadOnlyList<BoundFile>> BindTextures(string textureBase)
    {
        var stem = WarscapePaths.Normalize(textureBase);
        var diffuse = stem + DiffuseSuffix;
        if (!WarscapePaths.Exists(_fileSystem, diffuse))
        {
            return BindingOutcome<IReadOnlyList<BoundFile>>.Missing(WarscapePaths.MissingReason(diffuse));
        }

        var files = new List<BoundFile> { new(diffuse, WarscapeBindingSource.Inferred) };
        foreach (var suffix in new[] { NormalSuffix, GlossSuffix })
        {
            var path = stem + suffix;
            if (WarscapePaths.Exists(_fileSystem, path))
            {
                files.Add(new BoundFile(path, WarscapeBindingSource.Inferred));
            }
        }

        return BindingOutcome<IReadOnlyList<BoundFile>>.Bound(files);
    }

    private BindingOutcome<IReadOnlyList<EquipmentBinding>> BindEquipment(string theme)
    {
        var row = SingleRow(_tables.EquipmentThemes, "theme", theme);
        if (row is null)
        {
            return BindingOutcome<IReadOnlyList<EquipmentBinding>>.Missing($"equipment theme '{theme}' has no warscape_equipment_themes row");
        }

        var equipment = new List<EquipmentBinding>();
        foreach (var slot in ThemeSlots)
        {
            var key = row.Get<string?>(slot);
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            var items = _tables.EquipmentItems.Rows
                .Where(item => string.Equals(item.Get<string>("equipment_key"), key, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Get<string>("equipment_item"))
                .ToList();
            if (items.Count == 0)
            {
                return BindingOutcome<IReadOnlyList<EquipmentBinding>>.Missing($"equipment key '{key}' has no warscape_equipment_items row");
            }

            equipment.Add(new EquipmentBinding(slot, key, items));
        }

        return BindingOutcome<IReadOnlyList<EquipmentBinding>>.Bound(equipment);
    }

    private BindingOutcome<UnitVariantBinding> BindUniform(string unitKey, string faction)
    {
        var uniforms = _tables.Uniforms ?? throw new InvalidOperationException("The NAPOLEON uniforms table is not loaded.");
        var rows = uniforms.Rows
            .Where(row => string.Equals(row.Get<string>("unit"), unitKey, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.Get<string>("faction"), faction, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (rows.Count == 0)
        {
            return BindingOutcome<UnitVariantBinding>.Missing($"unit '{unitKey}' has no uniforms row for faction '{faction}'");
        }

        if (rows.Count > 1)
        {
            throw new InvalidDataException($"{uniforms.Path} has {rows.Count} uniforms rows for unit '{unitKey}' and faction '{faction}'.");
        }

        var path = UniformVariantDirectory + rows[0].Get<string>("filename") + UniformVariantSuffix;
        return WarscapeVariantBinder.Bind(_fileSystem, path, rows[0].Get<string>("uniform_name"));
    }

    /// <summary>The row whose <paramref name="column"/> equals <paramref name="value"/>, ignoring case; null when none. Throws on duplicates.</summary>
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
}
