#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// A weapon prop imported for a unit: the theme it was matched from, the prop name, the source mesh and texture stem,
/// the LOD, the vertex count, and the bone-space model whose sub-objects bind to <see cref="Shogun2WeaponResolver.WeaponBoneIndex"/>.
/// </summary>
internal sealed record Shogun2WeaponAttachment(
    string UnitKey,
    string EquipmentTheme,
    string Prop,
    string MeshPath,
    string TextureStem,
    int Lod,
    int VertexCount,
    ImportedModel Model);

/// <summary>
/// Resolves a unit's hand weapon from <c>unit_stats_land.equipment_theme</c> (schema index 10) to a named prop in the
/// equipment variant meshes. The weapon is bound to bone 1 (<c>Weapon1</c>), so it follows the charge clip.
/// </summary>
/// <remarks>
/// Rule (INFERRED): the leading <c>shogun_</c> of the theme is stripped and the remainder is matched against the prop
/// name, case-insensitively. Support: <c>warscape_equipment_items</c> pairs <c>Long_yari</c> with <c>shogun_long_yari</c>.
/// No documentation states this rule. <c>mesh2</c> with texture stem <c>texture2</c> is tried when <c>mesh1</c> has no
/// prop; that pairing is INFERRED and unconfirmed. The theme <c>boshindlc</c> is skipped. No other weapon is ever
/// substituted: a theme without a matching prop imports nothing and warns.
/// The skeleton and bone check belong to <see cref="Shogun2UnitVariantComposer"/>.
/// </remarks>
internal static class Shogun2WeaponResolver
{
    /// <summary>Bone the weapon binds to; the composer checks the skeleton names this bone <see cref="WeaponBoneName"/>.</summary>
    public const int WeaponBoneIndex = 1;

    public const string WeaponBoneName = "Weapon1";

    public const string Mesh1Path = @"variantmodels\equipment\mesh1.variant_part_mesh";
    public const string Mesh1TextureStem = "variantmodels/equipment/texture1";
    public const string Mesh2Path = @"variantmodels\equipment\mesh2.variant_part_mesh";

    /// <summary>INFERRED: the texture pairing for <c>mesh2</c> is not confirmed by the game data.</summary>
    public const string Mesh2TextureStem = "variantmodels/equipment/texture2";

    /// <summary>Column name of <c>unit_stats_land.equipment_theme</c>; the schema index is 10.</summary>
    public const string EquipmentThemeColumn = "equipment_theme";

    private const string UnitStatsLandDirectory = @"db\unit_stats_land_tables";
    private const string UnitColumn = "key";
    private const string ShogunPrefix = "shogun_";
    private const string SkippedTheme = "boshindlc";
    private static readonly Regex LodSuffix = new(
        @"_lod(?<lod>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Reads <c>unit_stats_land</c> from the packs.</summary>
    public static DbTable LoadUnitStatsLand(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        var entries = fileSystem.GetFilesInDirectory(UnitStatsLandDirectory).ToList();
        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one table file in '{UnitStatsLandDirectory}', found {entries.Count}.");
        }

        var entry = entries[0];
        // Pack entry streams are not seekable; buffer the table so the reader can seek.
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entry.FilePath, Shogun2DbSchema.UnitStatsLand);
    }

    /// <summary>Resolves the unit's weapon. Warns and returns null when the unit has no single row or no prop matches.</summary>
    public static Shogun2WeaponAttachment? ResolveUnit(
        string unitKey,
        DbTable unitStatsLand,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentNullException.ThrowIfNull(unitStatsLand);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var rows = unitStatsLand.Rows
            .Where(row => string.Equals(row.Get<string>(UnitColumn), unitKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (rows.Count != 1)
        {
            diagnostics.Warn($"unit_stats_land has {rows.Count} rows for '{unitKey}'; no weapon imported.");
            return null;
        }

        var theme = rows[0].Get<string>(EquipmentThemeColumn);
        return ResolveTheme(unitKey, theme, context, diagnostics);
    }

    /// <summary>Resolves a weapon for an equipment theme. Warns and returns null when no prop matches.</summary>
    public static Shogun2WeaponAttachment? ResolveTheme(
        string unitKey,
        string equipmentTheme,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(unitKey);
        ArgumentNullException.ThrowIfNull(equipmentTheme);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var prop = PropOfTheme(equipmentTheme);
        if (prop is null)
        {
            diagnostics.Warn($"unit '{unitKey}': equipment_theme is empty; no weapon imported.");
            return null;
        }

        if (string.Equals(prop, SkippedTheme, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Info($"unit '{unitKey}': equipment_theme '{equipmentTheme}' is not imported as a weapon.");
            return null;
        }

        var scratch = new Shogun2ImportDiagnostics();
        var mesh = Mesh1Path;
        var stem = Mesh1TextureStem;
        var model = VmpfPartImporter.ImportNamedProp(Mesh1Path, prop, Mesh1TextureStem, context, scratch);
        if (model is null)
        {
            mesh = Mesh2Path;
            stem = Mesh2TextureStem;
            model = VmpfPartImporter.ImportNamedProp(Mesh2Path, prop, Mesh2TextureStem, context, scratch);
        }

        if (model is null)
        {
            diagnostics.Warn(
                $"unit '{unitKey}': equipment_theme '{equipmentTheme}' has no prop '{prop}' in " +
                $"'{Mesh1Path}' or '{Mesh2Path}'; no weapon imported.");
            return null;
        }

        var meshes = model.SubObjects.Select(s => s.RenderObject as ImportedMesh).OfType<ImportedMesh>().ToList();
        var vertices = meshes.Sum(m => m.Vertices.Count);
        var lod = LodOf(model.SubObjects[0].DisplayName);
        diagnostics.Info(
            $"unit '{unitKey}': equipment_theme '{equipmentTheme}' resolved to prop '{prop}' in '{mesh}' at LOD {lod}, " +
            $"{vertices} vertices.");
        return new Shogun2WeaponAttachment(unitKey, equipmentTheme, prop, mesh, stem, lod, vertices, model);
    }

    /// <summary>
    /// The prop name for a theme: the theme with a leading <c>shogun_</c> stripped (INFERRED rule, see the type remarks).
    /// Returns null for an empty theme.
    /// </summary>
    public static string? PropOfTheme(string equipmentTheme)
    {
        ArgumentNullException.ThrowIfNull(equipmentTheme);

        var prop = equipmentTheme.StartsWith(ShogunPrefix, StringComparison.OrdinalIgnoreCase)
            ? equipmentTheme.Substring(ShogunPrefix.Length)
            : equipmentTheme;
        return prop.Length == 0 ? null : prop;
    }

    private static int LodOf(string displayName)
    {
        var match = LodSuffix.Match(displayName);
        return match.Success && int.TryParse(match.Groups["lod"].Value, out var lod) ? lod : 0;
    }
}
