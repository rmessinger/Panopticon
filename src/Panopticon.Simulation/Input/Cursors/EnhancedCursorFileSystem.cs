#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.IO;

namespace Panopticon.Input.Cursors;

/// <summary>
/// Read-only file system over the 28 built-in <c>Enhanced</c> <c>.ani</c> cursors embedded in this assembly.
/// Only the canonical file names resolve; Generals image stems are not aliased.
/// </summary>
internal sealed class EnhancedCursorFileSystem : FileSystem
{
    internal static readonly EnhancedCursorFileSystem Instance = new();

    private const string ResourcePrefix = "Panopticon.Content.Cursors.Enhanced.";

    private readonly Dictionary<string, FileSystemEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private EnhancedCursorFileSystem()
    {
        var assembly = typeof(EnhancedCursorFileSystem).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var fileName = resourceName.Substring(ResourcePrefix.Length);
            using var stream = assembly.GetManifestResourceStream(resourceName)!;
            var length = checked((uint)stream.Length);
            _entries[fileName] = new FileSystemEntry(this, fileName, length, () => assembly.GetManifestResourceStream(resourceName)!);
        }
    }

    public override FileSystemEntry? GetFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var fileName = Path.GetFileName(NormalizeFilePath(filePath));
        return _entries.TryGetValue(fileName, out var entry) ? entry : null;
    }

    public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
        string directoryPath,
        string searchPattern = "*",
        SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        if (searchPattern != null && searchPattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var extension = searchPattern.Substring(1);
            foreach (var entry in _entries.Values)
            {
                if (entry.FilePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    yield return entry;
                }
            }

            yield break;
        }

        foreach (var entry in _entries.Values)
        {
            yield return entry;
        }
    }
}
