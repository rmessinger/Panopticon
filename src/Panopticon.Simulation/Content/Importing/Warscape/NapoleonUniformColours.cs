#nullable enable

using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Faction colour triples for a NAPOLEON uniform. A <c>uniform_to_faction_colours</c> row for (uniform, faction) wins over
/// the <c>faction_uniform_colours</c> row for the faction. Either table may be absent from the packs; an absent table has
/// no rows.
/// </summary>
internal static class NapoleonUniformColours
{
    private const string FactionDirectory = @"db\faction_uniform_colours_tables";
    private const string UniformDirectory = @"db\uniform_to_faction_colours_tables";

    /// <summary>
    /// The colours for the uniform and faction, or null with a diagnostic when neither table has a row. The triples
    /// are taken as stored; the blend is applied by the caller.
    /// </summary>
    public static Shogun2FactionColours? Find(
        FileSystem fileSystem,
        string faction,
        string uniformName,
        ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(faction);
        ArgumentNullException.ThrowIfNull(uniformName);

        var uniformRow = ReadTable(fileSystem, UniformDirectory, NapoleonDbSchema.UniformToFactionColours)?.Rows
            .FirstOrDefault(row => string.Equals(row.Get<string>("uniform_name"), uniformName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.Get<string>("faction"), faction, StringComparison.OrdinalIgnoreCase));
        if (uniformRow is not null)
        {
            return FromRow(uniformRow, faction, UniformDirectory);
        }

        var factionRow = ReadTable(fileSystem, FactionDirectory, NapoleonDbSchema.FactionUniformColours)?.Rows
            .FirstOrDefault(row => string.Equals(row.Get<string>("faction"), faction, StringComparison.OrdinalIgnoreCase));
        if (factionRow is not null)
        {
            return FromRow(factionRow, faction, FactionDirectory);
        }

        diagnostics?.Add(
            ExternalImportStatus.ImportedWithDiagnostics,
            "faction_colours_missing",
            uniformName,
            slot: faction);
        return null;
    }

    private static Shogun2FactionColours FromRow(DbRow row, string faction, string directory)
    {
        return new Shogun2FactionColours(
            faction,
            Triple(row, directory, 0),
            Triple(row, directory, 1),
            Triple(row, directory, 2));
    }

    private static Shogun2ColourTriple Triple(DbRow row, string directory, int slot)
    {
        return new Shogun2ColourTriple(
            Channel(row, directory, slot, 'R'),
            Channel(row, directory, slot, 'G'),
            Channel(row, directory, slot, 'B'));
    }

    private static byte Channel(DbRow row, string directory, int slot, char channel)
    {
        var value = row.Get<int>($"Colour{slot}{channel}");
        if (value < byte.MinValue || value > byte.MaxValue)
        {
            throw new InvalidDataException($"Table '{directory}' colour {slot}{channel} is {value}; expected 0 to 255.");
        }

        return (byte)value;
    }

    /// <summary>The single table file under <paramref name="directory"/>, or null when the directory has none.</summary>
    private static DbTable? ReadTable(FileSystem fileSystem, string directory, DbSchema schema)
    {
        var entries = fileSystem.GetFilesInDirectory(directory).ToList();
        if (entries.Count == 0)
        {
            return null;
        }

        if (entries.Count > 1)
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
}
