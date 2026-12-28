#nullable enable

using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// The DB tables one title's unit binding reads. Each table is the single file under <c>db\&lt;name&gt;\</c>; packs
/// are mounted in patch order, so the file is the effective one.
/// </summary>
internal sealed class WarscapeTables
{
    private const string DatabaseDirectory = "db";

    private WarscapeTables(
        DbTable units,
        DbTable unitStatsLand,
        DbTable warscapeAnimated,
        DbTable warscapeAnimatedLod,
        DbTable equipmentItems,
        DbTable equipmentThemes,
        DbTable animReferencePoses,
        DbTable? uniforms)
    {
        Units = units;
        UnitStatsLand = unitStatsLand;
        WarscapeAnimated = warscapeAnimated;
        WarscapeAnimatedLod = warscapeAnimatedLod;
        EquipmentItems = equipmentItems;
        EquipmentThemes = equipmentThemes;
        AnimReferencePoses = animReferencePoses;
        Uniforms = uniforms;
    }

    public DbTable Units { get; }

    public DbTable UnitStatsLand { get; }

    public DbTable WarscapeAnimated { get; }

    public DbTable WarscapeAnimatedLod { get; }

    public DbTable EquipmentItems { get; }

    public DbTable EquipmentThemes { get; }

    public DbTable AnimReferencePoses { get; }

    /// <summary>The uniforms table. Null for EMPIRE, which has no uniforms table.</summary>
    public DbTable? Uniforms { get; }

    /// <summary>Reads every table in <paramref name="schemas"/> from the packs. Throws when a table is missing or malformed.</summary>
    public static WarscapeTables Load(FileSystem fileSystem, WarscapeSchemas schemas)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(schemas);

        return new WarscapeTables(
            Read(fileSystem, schemas.Units),
            Read(fileSystem, schemas.UnitStatsLand),
            Read(fileSystem, schemas.WarscapeAnimated),
            Read(fileSystem, schemas.WarscapeAnimatedLod),
            Read(fileSystem, schemas.EquipmentItems),
            Read(fileSystem, schemas.EquipmentThemes),
            Read(fileSystem, schemas.AnimReferencePoses),
            schemas.Uniforms is null ? null : Read(fileSystem, schemas.Uniforms));
    }

    private static DbTable Read(FileSystem fileSystem, DbSchema schema)
    {
        var directory = DatabaseDirectory + @"\" + schema.TableName;
        var entries = fileSystem.GetFilesInDirectory(directory).ToList();
        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one table file in '{directory}', found {entries.Count}.");
        }

        var entry = entries[0];
        // Pack entry streams are not seekable; buffer the table so the reader can seek.
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entry.FilePath, schema);
    }
}
