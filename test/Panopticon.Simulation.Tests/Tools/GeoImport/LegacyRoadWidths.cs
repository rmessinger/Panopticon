using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Panopticon.Data;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Road template RoadWidth values in legacy Generals units, as the installed Roads.ini states them.</summary>
internal static class LegacyRoadWidths
{
    private const string RoadsIniPath = "Data/INI/Roads.ini";

    /// <summary>RoadWidth per road template name, in Generals units. Pinned against the installed Roads.ini by <see cref="LegacyRoadWidthsTests"/>.</summary>
    public static IReadOnlyDictionary<string, float> Units { get; } = new Dictionary<string, float>(StringComparer.Ordinal)
    {
        ["TwoLaneDarkDotted"] = 35f,
        ["DirtPath1"] = 10f,
        ["Sidewalk"] = 8f,
        ["Sidewalk2"] = 16f,
        ["Sidewalk3"] = 22f,
        ["Sidewalk4"] = 28f,
    };

    /// <summary>Reads every `Road <name>` block's `RoadWidth = <number>` line from Roads.ini text; blocks without RoadWidth are omitted.</summary>
    public static IReadOnlyDictionary<string, float> ReadRoadWidths(string roadsIniText)
    {
        ArgumentNullException.ThrowIfNull(roadsIniText);

        var widths = new Dictionary<string, float>(StringComparer.Ordinal);
        string? currentRoad = null;
        foreach (var rawLine in roadsIniText.Split('\n'))
        {
            var commentStart = rawLine.IndexOf(';', StringComparison.Ordinal);
            var line = (commentStart >= 0 ? rawLine[..commentStart] : rawLine).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 2 && string.Equals(tokens[0], "Road", StringComparison.OrdinalIgnoreCase))
            {
                currentRoad = tokens[1];
                continue;
            }

            if (string.Equals(line, "End", StringComparison.OrdinalIgnoreCase))
            {
                currentRoad = null;
                continue;
            }

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (currentRoad is null || separator < 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            if (!string.Equals(key, "RoadWidth", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = line[(separator + 1)..].Trim();
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var width))
            {
                throw new InvalidDataException($"RoadWidth of road '{currentRoad}' is not a number: '{value}'.");
            }

            if (widths.ContainsKey(currentRoad))
            {
                throw new InvalidDataException($"Road '{currentRoad}' defines RoadWidth more than once.");
            }

            widths[currentRoad] = width;
        }

        return widths;
    }

    /// <summary>Reads Data/INI/Roads.ini from the installed game as raw text (through the installation's file system, which reads INI.big) and returns <see cref="ReadRoadWidths"/> of it.</summary>
    public static IReadOnlyDictionary<string, float> ReadInstalledRoadWidths(GameInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);

        using var fileSystem = installation.CreateFileSystem();
        var entry = fileSystem.GetFile(RoadsIniPath) ?? throw new FileNotFoundException($"'{RoadsIniPath}' was not found in the installed game.");
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return ReadRoadWidths(reader.ReadToEnd());
    }
}
