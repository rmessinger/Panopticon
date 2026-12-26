#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Panopticon.Data;

/// <summary>
/// Checks for files under an installation directory. Names may be relative paths separated by
/// <c>/</c> or <c>\</c>. Exact paths win; otherwise every segment is matched case-insensitively,
/// so archives shipped with different casing on case-sensitive file systems still probe.
/// </summary>
public static class InstallationFileProbe
{
    public static bool Exists(string directory, string fileName)
    {
        return FindFile(directory, fileName) != null;
    }

    public static IReadOnlyList<string> GetMissingFiles(string directory, IEnumerable<string> fileNames)
    {
        return fileNames.Where(fileName => FindFile(directory, fileName) == null).ToList();
    }

    private static string? FindFile(string directory, string relativePath)
    {
        var segments = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || !Directory.Exists(directory))
        {
            return null;
        }

        var exactPath = directory;
        foreach (var segment in segments)
        {
            exactPath = Path.Combine(exactPath, segment);
        }

        if (File.Exists(exactPath))
        {
            return exactPath;
        }

        try
        {
            var current = directory;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var next = FindEntry(Directory.EnumerateDirectories(current), segments[i]);
                if (next == null)
                {
                    return null;
                }

                current = next;
            }

            return FindEntry(Directory.EnumerateFiles(current), segments[^1]);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindEntry(IEnumerable<string> entries, string name)
    {
        return entries.FirstOrDefault(entry => string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase));
    }
}
