using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.Tests.Content.Importing.Shogun2;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Builds the pack entries of a synthetic EMPIRE or NAPOLEON install: DB rows per table (encoded with
/// <see cref="SyntheticDbTableBuilder"/>), raw table overrides, and text or binary files. Install-free.
/// </summary>
internal sealed class WarscapeSyntheticContent
{
    internal const string EmpireUnitKey = "euro_line_infantry";
    internal const string EmpireTheme = "x_euro_musket";
    internal const string NapoleonUnitKey = "Inf_Line_French_Fusiliers";
    internal const string NapoleonTheme = "france_musket";
    internal const string NapoleonFaction = "france";
    internal const string NapoleonUniformFile = "france_inf_line_french_fusiliers";
    internal const string NapoleonVariantPath = "variantmodels/units/france_inf_line_french_fusiliers.soldier.unit_variant";

    private const string TablesText = "animations/animation_tables/animation_tables.txt";
    private const string TableSuffix = "_tables";

    private readonly Dictionary<string, (DbSchema Schema, List<object?[]> Rows)> _rows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _rawTables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

    public WarscapeSyntheticContent(WarscapeTitle title)
    {
        Title = title;
        Schemas = WarscapeSchemas.For(title);
    }

    public WarscapeTitle Title { get; }

    public WarscapeSchemas Schemas { get; }

    /// <summary>Content with one unit, its animated model, LODs, textures, equipment, pose, animation table, and clips.
    /// NAPOLEON also gets a uniform row and a variant file with a part, an indexed texture stem, and an equipment choice.</summary>
    public static WarscapeSyntheticContent Standard(WarscapeTitle title)
    {
        var content = new WarscapeSyntheticContent(title);
        var s = content.Schemas;
        var unit = title == WarscapeTitle.Empire ? EmpireUnitKey : NapoleonUnitKey;
        var theme = title == WarscapeTitle.Empire ? EmpireTheme : NapoleonTheme;

        content.AddRow(s.Units, ("key", unit), ("class", "infantry_line"));
        content.AddStatsRow(unit, "trained", "euroline", theme);
        content.AddRow(s.WarscapeAnimated, ("key", "euroline"), ("texture_filename_base", "UnitModels/Textures/Euro_line_Infantry"), ("category", "infantry"));
        for (var lod = 1; lod <= 4; lod++)
        {
            content.AddRow(s.WarscapeAnimatedLod,
                ("key", "euroline"),
                ("filename", $"unitmodels/euro_line_infantry_lod{lod}.variant_weighted_mesh"),
                ("range", lod == 4 ? 0f : lod * 5f),
                ("animated", "euroline"));
        }

        content.AddRow(s.EquipmentThemes, ("theme", theme), ("primary_weapon", theme + "_primary"));
        content.AddRow(s.EquipmentItems, ("equipment_item", theme + "_rifle"), ("equipment_key", theme + "_primary"));
        content.AddRow(s.AnimReferencePoses, ("key", "human"), ("path", "animations/reference/tpose.anim"), ("root_node", "Hips"));

        content.AddText(TablesText, Crlf(
            "version 1",
            "animation_table man_musket",
            "{",
            "\tskeleton_type\tman",
            "\tfragment\tman_common_fragment",
            "\tfragment\tmusket_fragment",
            "}"));
        content.AddText("animations/battleconfiguration/man_common_fragment.txt", Crlf(
            "version 1",
            "STAND_IDLE_1 filename = \"animations/men/common/stand_idle_1.anim\"",
            "WALK_1 filename = \"animations/men/common/walk_1.anim\""));
        content.AddText("animations/battleconfiguration/musket_fragment.txt", Crlf(
            "version 1",
            "STAND_TRAINED_IDLE_1 filename = \"animations/men/musket/mus_stand_trained/mus_t_idle_1.anim\" blend_in_time = 0.5",
            "WALK_TRAINED_1 filename = \"animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim\" blend_in_time = 0.25"));

        content.AddBinary("animations/men/common/stand_idle_1.anim");
        content.AddBinary("animations/men/common/walk_1.anim");
        content.AddBinary("animations/men/musket/mus_stand_trained/mus_t_idle_1.anim");
        content.AddBinary("animations/men/musket/mus_trained_locomotion/mus_t_walk_100.anim");
        content.AddBinary("animations/reference/tpose.anim");
        for (var lod = 1; lod <= 4; lod++)
        {
            content.AddBinary($"unitmodels/euro_line_infantry_lod{lod}.variant_weighted_mesh");
        }

        content.AddBinary("UnitModels/Textures/Euro_line_Infantry_diffuse.dds");
        content.AddBinary("UnitModels/Textures/Euro_line_Infantry_normal.dds");
        content.AddBinary("UnitModels/Textures/Euro_line_Infantry_gloss_map.dds");

        if (title == WarscapeTitle.Napoleon)
        {
            content.AddRow(s.Uniforms!, ("uniform_name", "french_fusiliers"), ("faction", NapoleonFaction), ("filename", NapoleonUniformFile), ("unit", unit));
            content.AddVariant(NapoleonVariantPath);
        }

        return content;
    }

    /// <summary>Appends one row, with every other column at its default: 0, false, "", or null.</summary>
    public void AddRow(DbSchema schema, params (string Column, object? Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (!_rows.TryGetValue(schema.TableName, out var table))
        {
            table = (schema, new List<object?[]>());
            _rows.Add(schema.TableName, table);
        }

        table.Rows.Add(Row(schema, values));
    }

    /// <summary>Adds a <c>unit_stats_land</c> row with the columns the binding reads set; other columns stay default.</summary>
    public void AddStatsRow(string unitKey, string trainingLevel, string soldierModel, string theme)
    {
        AddRow(Schemas.UnitStatsLand,
            ("key", unitKey),
            ("soldier_model", soldierModel),
            ("man_entity", "infantry_euro_medium"),
            ("man_animations_table", "man_musket"),
            ("equipment_theme", theme),
            ("unit_training_level", trainingLevel));
    }

    /// <summary>Replaces a table with raw bytes, for malformed-table tests.</summary>
    public void AddRawTable(DbSchema schema, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(schema);
        _rawTables[schema.TableName] = bytes;
    }

    public void AddText(string path, string text)
    {
        _files[path] = Encoding.UTF8.GetBytes(text);
    }

    public void AddBinary(string path)
    {
        _files[path] = Encoding.ASCII.GetBytes("clip:" + path);
    }

    /// <summary>Adds or replaces a file with exact bytes, for real VMPF, VRNT, ANIM, and DDS content.</summary>
    public void AddBytes(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        _files[path] = bytes;
    }

    public void RemoveFile(string path)
    {
        _files.Remove(path);
    }

    /// <summary>Adds a NAPOLEON variant file. Two parts (a hat and an indexed head), and one equipment choice.</summary>
    public void AddVariant(string path)
    {
        var categories = new[]
        {
            new SyntheticVrntCategory("Heads", new[] { new SyntheticVrntChoice("unitmodels/parts/head_b", "unitmodels/parts/textures/head_b") }),
            new SyntheticVrntCategory("Hats", new[] { new SyntheticVrntChoice("unitmodels/parts/hat_a", "unitmodels/parts/textures/hat_a") }),
            new SyntheticVrntCategory("Muskets", new[] { new SyntheticVrntChoice("musket_01", string.Empty) }),
        };
        _files[path] = SyntheticVrntBuilder.Build(0, categories);
        AddBinary("unitmodels/parts/head_b.variant_part_mesh");
        AddBinary("unitmodels/parts/hat_a.variant_part_mesh");
        AddText("unitmodels/parts/textures/head_b[01]_diffuse.dds", "diffuse");
        AddText("unitmodels/parts/textures/head_b[01]_normal.dds", "normal");
        AddText("unitmodels/parts/textures/hat_a_diffuse.dds", "diffuse");
    }

    /// <summary>The pack entries: DB tables, raw tables, and files, sorted by path.</summary>
    public IReadOnlyList<Pfh0PackBuilder.PackedFile> Entries()
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, table) in _rows)
        {
            entries[TablePath(table.Schema)] = SyntheticDbTableBuilder.Build(table.Schema, table.Rows);
        }

        foreach (var (name, bytes) in _rawTables)
        {
            entries[@"db\" + name + @"\" + TableFileName(name)] = bytes;
        }

        foreach (var (path, bytes) in _files)
        {
            entries[path] = bytes;
        }

        return entries
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => Pfh0PackBuilder.File(entry.Key, entry.Value))
            .ToList();
    }

    public byte[] ToPack(uint typeWord)
    {
        return Pfh0PackBuilder.Build(typeWord, Array.Empty<string>(), Entries());
    }

    internal static object?[] Row(DbSchema schema, params (string Column, object? Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var row = schema.Columns.Select(DefaultFor).ToArray();
        foreach (var (column, value) in values)
        {
            row[schema.ColumnIndex(column)] = value;
        }

        return row;
    }

    internal static string Crlf(params string[] lines)
    {
        return string.Join("\r\n", lines) + "\r\n";
    }

    private static object? DefaultFor(DbColumn column)
    {
        return column.Type switch
        {
            DbColumnType.Boolean => false,
            DbColumnType.Int32 => 0,
            DbColumnType.Single => 0f,
            DbColumnType.StringU8 or DbColumnType.StringU16 => string.Empty,
            DbColumnType.OptionalStringU8 or DbColumnType.OptionalStringU16 => null,
            _ => throw new ArgumentException($"Column '{column.Name}' has unsupported type {column.Type}."),
        };
    }

    private static string TablePath(DbSchema schema)
    {
        return @"db\" + schema.TableName + @"\" + TableFileName(schema.TableName);
    }

    private static string TableFileName(string tableName)
    {
        return tableName.EndsWith(TableSuffix, StringComparison.Ordinal)
            ? tableName[..^TableSuffix.Length]
            : tableName;
    }
}
