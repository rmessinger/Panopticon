#nullable enable

using System;
using System.Globalization;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>One sRGB colour, 0 to 255 per channel, as stored in the faction colour tables.</summary>
internal readonly record struct Shogun2ColourTriple(byte R, byte G, byte B)
{
    public override string ToString()
    {
        return string.Create(CultureInfo.InvariantCulture, $"{R},{G},{B}");
    }
}

/// <summary>
/// Faction colours applied to a unit: three sRGB triples in slot order 0, 1, 2 and the faction key they belong to.
/// <see cref="Key"/> identifies the triples for caching. The slot order and the primary, secondary, tertiary naming
/// are inferred (see <see cref="Shogun2DbSchema.FactionUniformColours"/>).
/// </summary>
internal sealed record Shogun2FactionColours(
    string FactionKey,
    Shogun2ColourTriple Colour0,
    Shogun2ColourTriple Colour1,
    Shogun2ColourTriple Colour2)
{
    /// <summary>Faction key and the three triples, for example <c>takeda|195,0,0|120,0,0|25,25,25</c>.</summary>
    public string Key => FactionKey + "|" + Colour0 + "|" + Colour1 + "|" + Colour2;

    /// <summary>
    /// Colours for a unit role. A <c>uniform_to_faction_colours</c> row for (<paramref name="uniformName"/>,
    /// <paramref name="role"/>) overrides the <c>faction_uniform_colours</c> row for <paramref name="factionKey"/>.
    /// Returns null, with a warning in <paramref name="diagnostics"/>, when neither table has a row.
    /// </summary>
    public static Shogun2FactionColours? Resolve(
        FileSystem fileSystem,
        string factionKey,
        string uniformName,
        string role,
        Shogun2ImportDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(factionKey);
        ArgumentNullException.ThrowIfNull(uniformName);
        ArgumentNullException.ThrowIfNull(role);

        var colours = Shogun2FactionColourTables.Load(fileSystem).Find(factionKey, uniformName, role);
        if (colours is null)
        {
            diagnostics?.Warn(
                $"faction colours: no row for faction '{factionKey}' or uniform '{uniformName}' role '{role}'; parts are not tinted.");
        }

        return colours;
    }
}
