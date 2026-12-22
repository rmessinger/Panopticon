#nullable enable

using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// The two faction colour tables, read whole. Lookup order: a <c>uniform_to_faction_colours</c> row for the uniform
/// and role (an exact faction match before a row with a null faction), then the <c>faction_uniform_colours</c> row
/// for the faction.
/// </summary>
internal sealed class Shogun2FactionColourTables
{
    private const string FactionDirectory = @"db\faction_uniform_colours_tables";
    private const string UniformDirectory = @"db\uniform_to_faction_colours_tables";

    private readonly DbTable _factions;
    private readonly DbTable _uniforms;

    private Shogun2FactionColourTables(DbTable factions, DbTable uniforms)
    {
        _factions = factions;
        _uniforms = uniforms;
    }

    public static Shogun2FactionColourTables Load(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        return new Shogun2FactionColourTables(
            ReadTable(fileSystem, FactionDirectory, Shogun2DbSchema.FactionUniformColours),
            ReadTable(fileSystem, UniformDirectory, Shogun2DbSchema.UniformToFactionColours));
    }

    /// <summary>Colours for the faction and unit role, or null when neither table has a row.</summary>
    public Shogun2FactionColours? Find(string factionKey, string uniformName, string role)
    {
        var candidates = _uniforms.Rows
            .Where(row => string.Equals(row.Get<string>("uniform_name"), uniformName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.Get<string>("role"), role, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var overrideRow = candidates.FirstOrDefault(row =>
                string.Equals(row.Get<string?>("faction"), factionKey, StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(row => row.Get<string?>("faction") is null);
        if (overrideRow is not null)
        {
            return FromRow(overrideRow, factionKey, "uniform_to_faction_colours");
        }

        var factionRow = _factions.Rows.FirstOrDefault(row =>
            string.Equals(row.Get<string>("faction"), factionKey, StringComparison.OrdinalIgnoreCase));
        return factionRow is null ? null : FromRow(factionRow, factionKey, "faction_uniform_colours");
    }

    private static Shogun2FactionColours FromRow(DbRow row, string factionKey, string table)
    {
        return new Shogun2FactionColours(
            factionKey,
            Triple(row, table, 0),
            Triple(row, table, 1),
            Triple(row, table, 2));
    }

    private static Shogun2ColourTriple Triple(DbRow row, string table, int slot)
    {
        return new Shogun2ColourTriple(
            Channel(row, table, slot, 'R'),
            Channel(row, table, slot, 'G'),
            Channel(row, table, slot, 'B'));
    }

    private static byte Channel(DbRow row, string table, int slot, char channel)
    {
        var value = row.Get<int>($"Colour{slot}{channel}");
        if (value < byte.MinValue || value > byte.MaxValue)
        {
            throw new InvalidDataException($"Table '{table}' colour {slot}{channel} is {value}; expected 0 to 255.");
        }

        return (byte)value;
    }

    private static DbTable ReadTable(FileSystem fileSystem, string directory, DbSchema schema)
    {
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
