using System;
using System.Collections.Generic;
using System.IO;

namespace Panopticon.Tests.Guards;

/// <summary>
/// Reads the committed allowlist. Format: one entry per line with four tab-separated fields (file, rule code, count,
/// reason). Blank lines and lines starting with <c>#</c> are ignored.
/// </summary>
public static class GeneralsAllowlist
{
    public static IReadOnlyList<GeneralsAllowlistEntry> Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var entries = new List<GeneralsAllowlistEntry>();
        var lines = File.ReadAllLines(path);
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var location = $"{path}:{index + 1}";
            var fields = line.Split('\t');
            if (fields.Length != 4)
            {
                throw new FormatException($"{location}: expected four tab-separated fields (file, rule, count, reason).");
            }

            if (!GeneralsRuleCatalog.TryParse(fields[1], out var rule))
            {
                throw new FormatException($"{location}: unknown rule code '{fields[1]}'.");
            }

            if (!int.TryParse(fields[2], out var count) || count <= 0)
            {
                throw new FormatException($"{location}: count must be a positive integer.");
            }

            if (string.IsNullOrWhiteSpace(fields[3]))
            {
                throw new FormatException($"{location}: reason is required.");
            }

            entries.Add(new GeneralsAllowlistEntry(fields[0], rule, count, fields[3].Trim()));
        }

        return entries;
    }
}
