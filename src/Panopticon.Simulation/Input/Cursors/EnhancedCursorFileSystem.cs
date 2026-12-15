#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.IO;

namespace Panopticon.Input.Cursors;

/// <summary>
/// Read-only file system over the 28 built-in <c>Enhanced</c> <c>.ani</c> cursors embedded in this assembly.
/// </summary>
internal sealed class EnhancedCursorFileSystem : FileSystem
{
    internal static readonly EnhancedCursorFileSystem Instance = new();

    private const string ResourcePrefix = "Panopticon.Content.Cursors.Enhanced.";

    // Generals MouseCursor image stems (without extension) mapped to the canonical Enhanced file.
    private static readonly Dictionary<string, string> LegacyImageAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sccpointer"] = "pointer.ani",
        ["sccselect"] = "select.ani",
        ["sccmove"] = "move.ani",
        ["sccnoaction"] = "no-action.ani",
        ["sccnobomb"] = "no-action.ani",
        ["sccnoknife"] = "no-action.ani",
        ["sccattack"] = "attack.ani",
        ["sccattmov"] = "attack-move.ani",
        ["sccenter"] = "enter.ani",
        ["sccexit"] = "enter.ani",
        ["sccrepair"] = "repair.ani",
        ["sccresumec"] = "repair.ani",
        ["scchostile2"] = "capture.ani",
        ["sccrallypnt"] = "rally.ani",
        ["sccwaypoint"] = "waypoint.ani",
        ["scchostile"] = "ability-valid.ani",
        ["scchostile3"] = "ability-valid.ani",
        ["sccsniper"] = "ability-valid.ani",
        ["scctntattack"] = "ability-valid.ani",
        ["sccknifeattack"] = "ability-valid.ani",
        ["scccashhack"] = "ability-valid.ani",
        ["sccremotechg"] = "ability-valid.ani",
        ["scctimedchg"] = "ability-valid.ani",
        ["sccplacebeacon"] = "ability-valid.ani",
        ["sccsdiuplink"] = "ability-valid.ani",
        ["sccfriendly"] = "ability-valid.ani",
        ["sccscroll0"] = "scroll0.ani",
        ["sccscroll1"] = "scroll1.ani",
        ["sccscroll2"] = "scroll2.ani",
        ["sccscroll3"] = "scroll3.ani",
        ["sccscroll4"] = "scroll4.ani",
        ["sccscroll5"] = "scroll5.ani",
        ["sccscroll6"] = "scroll6.ani",
        ["sccscroll7"] = "scroll7.ani",
    };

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
        if (_entries.TryGetValue(fileName, out var directEntry))
        {
            return directEntry;
        }

        if (fileName.EndsWith(".ani", StringComparison.OrdinalIgnoreCase))
        {
            var stem = fileName.Substring(0, fileName.Length - ".ani".Length);
            if (LegacyImageAliases.TryGetValue(stem, out var canonical)
                && _entries.TryGetValue(canonical, out var aliasedEntry))
            {
                return aliasedEntry;
            }
        }

        return null;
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
