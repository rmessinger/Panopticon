using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Panopticon.Tests.Guards;

/// <summary>Locates the repository and enumerates the shared <c>src/</c> sources the guard scans.</summary>
public static class GeneralsSourceFiles
{
    /// <summary>Per-title projects and vendored code, excluded by their top-level directory under <c>src/</c>.</summary>
    private static readonly string[] ExcludedTopLevelDirectories =
    [
        "Panopticon.Mods.Generals",
        "Panopticon.Mods.Bfme",
        "Panopticon.Mods.Bfme2",
        "Veldrid",
        "Veldrid.ImGui",
        "Veldrid.ImageSharp",
    ];

    public static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Packages.props")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root (Directory.Packages.props) not found above the test binaries.");
    }

    /// <summary>Returns repository-relative, forward-slash paths of every shared <c>.cs</c> file under <c>src/</c>, sorted ordinally.</summary>
    public static IReadOnlyList<string> EnumerateSharedSources(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var result = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var segments = relative.Split('/');
            if (segments.Any(segment => segment is "bin" or "obj"))
            {
                continue;
            }

            if (segments.Length > 2 && ExcludedTopLevelDirectories.Contains(segments[1]))
            {
                continue;
            }

            result.Add(relative);
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }
}
