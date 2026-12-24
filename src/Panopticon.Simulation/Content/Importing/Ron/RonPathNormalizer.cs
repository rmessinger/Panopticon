#nullable enable

using System;
using System.IO;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Normalizes Rise of Nations XML asset paths into install-relative forward-slash paths. Pure
/// string handling with no I/O: backslashes become forward slashes, one leading <c>./</c> (as
/// shipped by the XML as <c>.\art\...</c>) is stripped, and casing plus every other character are
/// preserved. Paths that are empty, rooted, drive-qualified, or that still contain empty,
/// <c>.</c> or <c>..</c> segments after that are rejected with a contextual
/// <see cref="InvalidDataException"/> instead of being resolved.
/// </summary>
internal static class RonPathNormalizer
{
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidDataException($"A Rise of Nations asset path must not be empty (got '{path}').");
        }

        var normalized = path.Replace('\\', '/');

        if (normalized.StartsWith('/'))
        {
            throw new InvalidDataException($"Rise of Nations asset path '{path}' must not be rooted.");
        }

        if (IsDriveQualified(normalized))
        {
            throw new InvalidDataException($"Rise of Nations asset path '{path}' must not be drive-qualified.");
        }

        if (normalized.StartsWith("./"))
        {
            normalized = normalized[2..];
            if (normalized.Length == 0)
            {
                throw new InvalidDataException($"Rise of Nations asset path '{path}' names no file.");
            }
        }

        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0)
            {
                throw new InvalidDataException($"Rise of Nations asset path '{path}' has an empty path segment.");
            }

            if (segment is "." or "..")
            {
                throw new InvalidDataException($"Rise of Nations asset path '{path}' must not contain '.' or '..' segments.");
            }
        }

        return normalized;
    }

    private static bool IsDriveQualified(string path)
    {
        return path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]);
    }
}
