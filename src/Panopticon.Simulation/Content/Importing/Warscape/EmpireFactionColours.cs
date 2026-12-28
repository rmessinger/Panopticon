#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// The uniform colour of one EMPIRE faction, as stored in <c>db\factions_tables</c>: the <c>uniform_colour_r/g/b</c>
/// columns of the faction's row, each 0 to 255. <see cref="Linear"/> is the colour the faction tint uses.
/// </summary>
internal sealed record EmpireFactionColour(string Faction, float R, float G, float B)
{
    /// <summary>
    /// Linear RGB of the colour, <c>pow(channel / 255, 2.2)</c> per channel. This is the <c>fc</c> term of the
    /// <c>weighted.fx</c> blend, which the baker applies to linear diffuse.
    /// </summary>
    public Vector3 Linear => new(Linear255(R), Linear255(G), Linear255(B));

    private static float Linear255(float value)
    {
        return MathF.Pow(value / 255f, 2.2f);
    }
}

/// <summary>
/// Reads the faction colour triples from the EMPIRE factions table.
/// </summary>
/// <remarks>
/// Inferred: the shader's <c>_faction_colour</c> input is fed by <c>uniform_colour_r/g/b</c> of the faction row. The
/// colour source is inferred from the column name and the shipped shader's use of one faction colour; it is not
/// confirmed against a rendered reference. The table is read as stored, with no sRGB decode.
/// </remarks>
internal static class EmpireFactionColours
{
    private const string Directory = @"db\factions_tables";

    /// <summary>
    /// The colour for <paramref name="faction"/>, or null when the table is absent or has no row with that key. Two
    /// rows, or one file with a different layout, are errors.
    /// </summary>
    public static EmpireFactionColour? Find(FileSystem fileSystem, string faction)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(faction);

        var table = ReadTable(fileSystem);
        var row = table?.Rows.FirstOrDefault(candidate =>
            string.Equals(candidate.Get<string>("key"), faction, StringComparison.OrdinalIgnoreCase));
        if (row is null)
        {
            return null;
        }

        return new EmpireFactionColour(
            faction,
            Channel(row, "uniform_colour_r"),
            Channel(row, "uniform_colour_g"),
            Channel(row, "uniform_colour_b"));
    }

    private static float Channel(DbRow row, string column)
    {
        var value = row.Get<float>(column);
        if (!(value >= 0f && value <= 255f))
        {
            throw new InvalidDataException($"Table '{Directory}' column '{column}' is {value}; expected 0 to 255.");
        }

        return value;
    }

    /// <summary>The single factions table file, or null when the directory holds none.</summary>
    private static DbTable? ReadTable(FileSystem fileSystem)
    {
        var entries = fileSystem.GetFilesInDirectory(Directory).ToList();
        if (entries.Count == 0)
        {
            return null;
        }

        if (entries.Count > 1)
        {
            throw new InvalidDataException($"Expected one table file in '{Directory}', found {entries.Count}.");
        }

        var entry = entries[0];
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entry.FilePath, EmpireDbSchema.Factions);
    }
}
