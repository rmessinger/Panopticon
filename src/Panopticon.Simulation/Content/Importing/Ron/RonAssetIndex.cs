#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Case-insensitive index of every file in a Rise of Nations install, built from one recursive
/// enumeration. Lookup consults the indexed entries instead of <see cref="DiskFileSystem.GetFile"/>,
/// whose first-match fallback hides case collisions: here a case mismatch in any directory segment
/// or the filename resolves through the index, and a requested path that matches several files
/// returns every matching entry so the caller can fail the reference instead of picking one.
/// Collisions on paths no unit references stay inside the index, so unrelated install duplicates
/// never fail the catalog.
/// </summary>
internal sealed class RonAssetIndex
{
    private readonly Dictionary<string, List<FileSystemEntry>> _entriesByNormalizedPath;

    public RonAssetIndex(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _entriesByNormalizedPath = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in fileSystem.GetFilesInDirectory(string.Empty, "*", SearchOption.AllDirectories))
        {
            var normalizedPath = RonPathNormalizer.Normalize(entry.FilePath);
            if (!_entriesByNormalizedPath.TryGetValue(normalizedPath, out var entries))
            {
                entries = [];
                _entriesByNormalizedPath.Add(normalizedPath, entries);
            }

            entries.Add(entry);
        }
    }

    /// <summary>
    /// Returns every install entry matching the normalized path case-insensitively: empty when
    /// the path is missing, one entry on a unique match, and every colliding entry when the
    /// install holds more than one file under one normalized path.
    /// </summary>
    public IReadOnlyList<FileSystemEntry> Resolve(string normalizedPath)
    {
        return _entriesByNormalizedPath.TryGetValue(normalizedPath, out var entries) ? entries : [];
    }
}
